namespace TabForge.Services.Import;

/// <summary>Coding style of a tile-component (COD/COC): levels, code-block size exponents and style, filter, precinct exponents per resolution.</summary>
internal sealed record JpxCompStyle(int Levels, int BlockWidth, int BlockHeight, int BlockStyle, bool Reversible, byte[] Precincts);

/// <summary>A COD segment: progression order, layers, colour transform, packet markers and the component style it sets.</summary>
internal sealed record JpxCod(int Progression, int Layers, bool Mct, bool Sop, bool Eph, JpxCompStyle Style);

/// <summary>One tile as its packets are read: its area on the reference grid, its coding styles and its joined packet data.</summary>
internal sealed record JpxTile(int X0, int Y0, int X1, int Y1, JpxCod Cod, JpxCompStyle[] Styles, JpxQuant[] Quants,
    (int Depth, bool Signed, int Dx, int Dy)[] Comps, byte[] Data);

/// <summary>A QCD/QCC segment: style (0 none, 1 derived, 2 expounded), guard bits, and (exponent &lt;&lt; 11 | mantissa) per subband.</summary>
internal sealed record JpxQuant(int Style, int Guard, int[] Steps);

// Owns: JPEG 2000 pictures (a JP2/JPX file or the raw codestream a PDF's JPXDecode stream carries) decoded to 8-bit grey: the box wrapper,
//   main and tile-part headers, tiles, reduced-resolution decoding and the colour-to-luma step. Packets and progression: JpxPackets;
//   code-blocks (MQ and EBCOT): JpxBlockDecoder; inverse wavelets: JpxWavelet.
// Does not own: finding pictures in a PDF, scaling or turning them (PdfImageSource).
// Tests: JpxDecoderTests.
/// <summary>A JPEG 2000 decoder for untrusted input: every read is bounds-checked, sizes are refused before anything is allocated, and
/// damaged data gives an <see cref="InvalidDataException"/>. Regions of interest and HTJ2K are refused.</summary>
internal sealed class JpxDecoder
{
    public const string Damaged = "This JPEG 2000 picture is damaged or truncated.";
    internal const int MaxLevels = 32, MaxLayers = 1024, MaxComponents = 16, MaxDepth = 16, MaxTiles = 65_535;
    internal const int MaxPrecinctsPerTile = 1 << 20, MaxBlocksPerTile = 1 << 20;

    private readonly byte[] _cs;
    private readonly int _colourSpace;
    private readonly Action? _check;
    private int _x0, _y0, _x1, _y1, _tileX0, _tileY0, _tileW, _tileH, _tilesX, _tilesY;
    private (int Depth, bool Signed, int Dx, int Dy)[] _comps = [];
    private JpxCod? _cod;
    private JpxQuant? _qcd;
    private JpxCompStyle?[] _coc = [];
    private JpxQuant?[] _qcc = [];
    private TileHeader?[] _tiles = [];
    private int _firstTilePart;

    /// <summary>What the tile-part headers of one tile said, and where its packet data lies.</summary>
    private sealed class TileHeader(int components)
    {
        public readonly List<(int Start, int Length)> Parts = new();
        public JpxCod? Cod;
        public JpxQuant? Qcd;
        public readonly JpxCompStyle?[] Coc = new JpxCompStyle?[components];
        public readonly JpxQuant?[] Qcc = new JpxQuant?[components];
    }

    private JpxDecoder(byte[] codestream, int colourSpace, Action? check)
    {
        _cs = codestream;
        _colourSpace = colourSpace;
        _check = check;
    }

    internal static InvalidDataException Bad() => new(Damaged);

    /// <summary>Working memory of one tile: its float sum and one component plane at the chosen reduction (area x 4 bytes each).</summary>
    internal const long MaxWorkingBytes = 1L << 30;

    internal static InvalidDataException TooLarge() => Unsupported("tiles too large to decode in memory");

    private static InvalidDataException Unsupported(string what) => new($"This JPEG 2000 picture uses {what}, which TabForge cannot read.");

    /// <summary>
    /// The picture in <paramref name="data"/> (a JP2/JPX file or a raw codestream) as grey, decoded at a reduced resolution (top wavelet
    /// levels skipped) while its long side stays at least <paramref name="maxLongSide"/> (0: full size). Refuses a picture over
    /// <paramref name="maxPixels"/> before decoding; calls <paramref name="check"/> (which may throw to cancel) at least once per code-block.
    /// </summary>
    /// <exception cref="InvalidDataException">The data is damaged, too large or uses a feature that is not supported.</exception>
    internal static GreyImage Decode(ReadOnlySpan<byte> data, long maxPixels, int maxLongSide, Action? check)
    {
        try
        {
            var (start, length, colourSpace) = Codestream(data);
            var decoder = new JpxDecoder(data.Slice(start, length).ToArray(), colourSpace, check);
            decoder.ReadMainHeader(maxPixels);
            decoder.ReadTileParts();
            return decoder.Render(maxLongSide);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException(Damaged, e);   // a missed bound check still reads as damaged input, never as a crash
        }
    }

    /// <summary>Where the codestream lies: the whole input when it starts with SOC/SIZ, else the jp2c box of a JP2 file (and its enumerated colour space).</summary>
    private static (int Start, int Length, int ColourSpace) Codestream(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0x4F) return (0, data.Length, 0);
        if (data.Length < 12 || U32(data, 0) != 12 || U32(data, 4) != 0x6A502020 || U32(data, 8) != 0x0D0A870A) throw Bad();
        var colourSpace = 0;
        for (var pos = 0; pos + 8 <= data.Length;)
        {
            var (type, header, length) = Box(data, pos, data.Length);
            if (type == 0x6A703268)   // jp2h: look for an enumerated colr box
            {
                for (var sub = pos + header; sub + 8 <= pos + length;)
                {
                    var (subType, subHeader, subLength) = Box(data, sub, pos + length);
                    if (subType == 0x636F6C72 && subLength >= subHeader + 7 && data[sub + subHeader] == 1) colourSpace = (int)U32(data, sub + subHeader + 3);
                    sub += subLength;
                }
            }
            if (type == 0x6A703263) return (pos + header, length - header, colourSpace);   // jp2c
            pos += length;
        }
        throw Bad();
    }

    /// <summary>A box at <paramref name="pos"/>: its type, header size and whole length, which must end by <paramref name="end"/>.</summary>
    private static (uint Type, int Header, int Length) Box(ReadOnlySpan<byte> data, int pos, int end)
    {
        long length = U32(data, pos);
        var header = 8;
        if (length == 1)
        {
            if (pos + 16 > end) throw Bad();
            length = (long)U32(data, pos + 8) << 32 | U32(data, pos + 12);
            header = 16;
        }
        else if (length == 0) length = end - pos;
        if (length < header || length > end - pos) throw Bad();
        return (U32(data, pos + 4), header, (int)length);
    }

    private static uint U32(ReadOnlySpan<byte> d, int at) =>
        at < 0 || at + 4 > d.Length ? throw Bad() : (uint)(d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]);

    private int U8(int at, int end) => at < end ? _cs[at] : throw Bad();

    private int U16(int at, int end) => at + 2 <= end ? _cs[at] << 8 | _cs[at + 1] : throw Bad();

    private long U32(int at, int end) => at + 4 <= end ? U32(_cs, at) : throw Bad();

    private void ReadMainHeader(long maxPixels)
    {
        var end = _cs.Length;
        if (U16(0, end) != 0xFF4F || U16(2, end) != 0xFF51) throw Bad();
        _firstTilePart = ReadMarkers(2 + 2 + ReadSiz(4, end, maxPixels), null);
        if (_cod is null || (_qcd is null && Array.Exists(_qcc, q => q is null))) throw Bad();
    }

    /// <summary>Reads SIZ (the length field at <paramref name="at"/>); returns its length. Refuses an oversized picture before any allocation.</summary>
    private int ReadSiz(int at, int end, long maxPixels)
    {
        var length = U16(at, end);
        var segEnd = at + length;
        if (segEnd > end || length < 41) throw Bad();
        var rsiz = U16(at + 2, segEnd);
        if ((rsiz & 0x4000) != 0) throw Unsupported("high-throughput coding (HTJ2K)");
        Span<long> v = stackalloc long[8];
        for (var i = 0; i < 8; i++) v[i] = U32(at + 4 + 4 * i, segEnd);
        var count = U16(at + 36, segEnd);
        if (count < 1 || length != 38 + 3 * count) throw Bad();
        if (count > MaxComponents) throw Unsupported($"{count} colour components");
        if (v[0] > int.MaxValue || v[1] > int.MaxValue || v[0] <= v[2] || v[1] <= v[3] || v[4] < 1 || v[5] < 1) throw Bad();
        if (v[6] > v[2] || v[7] > v[3] || v[6] + v[4] <= v[2] || v[7] + v[5] <= v[3]) throw Bad();
        if ((v[0] - v[2]) * (v[1] - v[3]) > maxPixels) throw new InvalidDataException(PdfScoreImport.TooManyPixels);
        (_x1, _y1, _x0, _y0) = ((int)v[0], (int)v[1], (int)v[2], (int)v[3]);
        _tileW = (int)Math.Min(v[4], int.MaxValue);
        _tileH = (int)Math.Min(v[5], int.MaxValue);
        (_tileX0, _tileY0) = ((int)v[6], (int)v[7]);
        long tilesX = (v[0] - v[6] + v[4] - 1) / v[4], tilesY = (v[1] - v[7] + v[5] - 1) / v[5];
        if (tilesX * tilesY > MaxTiles) throw Bad();
        (_tilesX, _tilesY) = ((int)tilesX, (int)tilesY);
        _comps = new (int, bool, int, int)[count];
        for (var c = 0; c < count; c++)
        {
            int s = U8(at + 38 + 3 * c, segEnd), dx = U8(at + 39 + 3 * c, segEnd), dy = U8(at + 40 + 3 * c, segEnd);
            if (dx < 1 || dy < 1) throw Bad();
            if ((s & 0x7F) + 1 > MaxDepth) throw Unsupported($"{(s & 0x7F) + 1}-bit samples");
            _comps[c] = ((s & 0x7F) + 1, (s & 0x80) != 0, dx, dy);
        }
        _coc = new JpxCompStyle?[count];
        _qcc = new JpxQuant?[count];
        _tiles = new TileHeader?[_tilesX * _tilesY];
        return length;
    }

    /// <summary>Marker segments from <paramref name="pos"/> up to SOT (main header) or SOD (a tile-part header); returns the position of that marker.</summary>
    private int ReadMarkers(int pos, TileHeader? tile)
    {
        var end = _cs.Length;
        while (true)
        {
            var marker = U16(pos, end);
            if (marker == (tile is null ? 0xFF90 : 0xFF93)) return pos;
            if (marker >> 8 != 0xFF || marker < 0xFF30) throw Bad();
            var length = U16(pos + 2, end);
            var segEnd = pos + 2 + length;
            if (length < 2 || segEnd > end) throw Bad();
            var at = pos + 4;
            switch (marker)
            {
                case 0xFF52:
                    var cod = ReadCod(at, segEnd);
                    if (tile is null) _cod = cod;
                    else tile.Cod = cod;
                    break;
                case 0xFF53:
                    var c = ComponentIndex(ref at, segEnd);
                    var custom = (U8(at++, segEnd) & 1) != 0;
                    (tile is null ? _coc : tile.Coc)[c] = ReadStyle(ref at, segEnd, custom);
                    break;
                case 0xFF5C:
                    var qcd = ReadQuant(at, segEnd);
                    if (tile is null) _qcd = qcd;
                    else tile.Qcd = qcd;
                    break;
                case 0xFF5D:
                    var qc = ComponentIndex(ref at, segEnd);
                    (tile is null ? _qcc : tile.Qcc)[qc] = ReadQuant(at, segEnd);
                    break;
                case 0xFF5E: throw Unsupported("a region of interest (RGN)");
                case 0xFF5F: throw Unsupported("a progression order change (POC)");
                case 0xFF60 or 0xFF61: throw Unsupported("packed packet headers (PPM/PPT)");
                case 0xFF50: throw Unsupported("high-throughput coding (HTJ2K)");
            }
            pos = segEnd;
        }
    }

    /// <summary>A COC/QCC component index: one byte, as there are fewer than 257 components.</summary>
    private int ComponentIndex(ref int at, int end)
    {
        var c = U8(at++, end);
        return c < _comps.Length ? c : throw Bad();
    }

    private JpxCod ReadCod(int at, int end)
    {
        int scod = U8(at, end), progression = U8(at + 1, end), layers = U16(at + 2, end), mct = U8(at + 4, end);
        if (progression > 4 || layers < 1 || mct > 1) throw Bad();
        if (layers > MaxLayers) throw Unsupported($"{layers} quality layers");
        at += 5;
        return new JpxCod(progression, layers, mct == 1, (scod & 2) != 0, (scod & 4) != 0, ReadStyle(ref at, end, (scod & 1) != 0));
    }

    private JpxCompStyle ReadStyle(ref int at, int end, bool customPrecincts)
    {
        int levels = U8(at, end), width = U8(at + 1, end) + 2, height = U8(at + 2, end) + 2, style = U8(at + 3, end), filter = U8(at + 4, end);
        at += 5;
        if (levels > MaxLevels) throw Bad();
        if (width > 10 || height > 10 || width + height > 12) throw Bad();
        if ((style & 0x40) != 0) throw Unsupported("high-throughput coding (HTJ2K)");
        if (filter > 1) throw Unsupported("a custom wavelet filter");
        var precincts = new byte[levels + 1];
        for (var r = 0; r <= levels; r++)
        {
            precincts[r] = customPrecincts ? (byte)U8(at++, end) : (byte)0xFF;
            if (r > 0 && ((precincts[r] & 0x0F) == 0 || precincts[r] >> 4 == 0)) throw Bad();
        }
        return new JpxCompStyle(levels, width, height, style, filter == 1, precincts);
    }

    private JpxQuant ReadQuant(int at, int end)
    {
        var s = U8(at++, end);
        int style = s & 0x1F, count = style switch { 0 => end - at, 1 => 1, 2 => (end - at) / 2, _ => throw Bad() };
        if (count < 1) throw Bad();
        var steps = new int[count];
        for (var i = 0; i < count; i++) steps[i] = style == 0 ? (U8(at + i, end) >> 3) << 11 : U16(at + 2 * i, end);
        return new JpxQuant(style, s >> 5, steps);
    }

    /// <summary>Reads every tile-part header and records where its packet data lies, up to EOC or the end of the data.</summary>
    private void ReadTileParts()
    {
        var end = _cs.Length;
        var pos = _firstTilePart;
        var any = false;
        while (pos + 2 <= end)
        {
            var marker = U16(pos, end);
            if (marker == 0xFFD9) break;
            if (marker != 0xFF90 || U16(pos + 2, end) != 10) throw Bad();
            int index = U16(pos + 4, end);
            var psot = U32(pos + 6, end);
            if (index >= _tiles.Length || (psot != 0 && psot < 14)) throw Bad();
            var partEnd = psot == 0 ? end : pos + psot;
            if (partEnd > end) throw Bad();   // truncated
            var tile = _tiles[index] ??= new TileHeader(_comps.Length);
            var sod = ReadMarkers(pos + 12, tile);
            if (sod + 2 > partEnd) throw Bad();
            var dataEnd = (int)partEnd;
            if (psot == 0 && dataEnd - 2 >= sod + 2 && _cs[dataEnd - 2] == 0xFF && _cs[dataEnd - 1] == 0xD9) dataEnd -= 2;
            tile.Parts.Add((sod + 2, dataEnd - sod - 2));
            any = true;
            pos = (int)partEnd;
        }
        if (!any) throw Bad();
    }

    private JpxCod CodOf(TileHeader? tile) => tile?.Cod ?? _cod!;

    private JpxCompStyle StyleOf(TileHeader? tile, int c) => tile?.Coc[c] ?? tile?.Cod?.Style ?? _coc[c] ?? _cod!.Style;

    private JpxQuant QuantOf(TileHeader? tile, int c) => tile?.Qcc[c] ?? tile?.Qcd ?? _qcc[c] ?? _qcd!;

    /// <summary>Components the grey picture is made from, with the weight of each sample and a constant, for one tile (its own colour transform).</summary>
    private (int Component, float Weight)[] Weights(TileHeader? tile, out float constant)
    {
        var scale = 255f / ((1 << _comps[0].Depth) - 1);
        var shift = 1 << (_comps[0].Depth - 1);
        constant = scale * shift;
        if (!Colour) return [(0, scale)];
        if (CodOf(tile).Mct)
        {
            if (!SameGrid(1) || !SameGrid(2)) throw Bad();
            if (!StyleOf(tile, 0).Reversible) return [(0, scale)];   // ICT: component 0 is luma
            // RCT: luma = G + 0.299 V + 0.114 U with G = Y - floor((U + V) / 4); the floor averages 0.375 below its argument.
            constant += 0.375f * scale;
            return [(0, scale), (1, -0.136f * scale), (2, 0.049f * scale)];
        }
        constant = 0;
        (int, float)[] weights = [(0, 0.299f), (1, 0.587f), (2, 0.114f)];
        for (var i = 0; i < 3; i++)
        {
            var depth = _comps[i].Depth;
            var s = 255f / ((1 << depth) - 1);
            constant += weights[i].Item2 * s * (1 << (depth - 1));
            weights[i].Item2 *= s;
        }
        return weights;
    }

    /// <summary>Whether components 0-2 are red, green and blue (JP2 colour space 17 is greyscale, 18 sYCC: luma is component 0).</summary>
    private bool Colour => _comps.Length >= 3 && _colourSpace is not (17 or 18);

    private bool SameGrid(int c) => _comps[c].Depth == _comps[0].Depth && _comps[c].Dx == _comps[0].Dx && _comps[c].Dy == _comps[0].Dy;

    /// <summary>Decodes every tile at the chosen reduction and composes the grey picture.</summary>
    private GreyImage Render(int maxLongSide)
    {
        var used = Colour ? 3 : 1;
        var minLevels = MaxLevels;
        for (var t = 0; t < _tiles.Length; t++)
            for (var c = 0; c < used; c++) minLevels = Math.Min(minLevels, StyleOf(_tiles[t], c).Levels);
        var longSide = Math.Max(_x1 - _x0, _y1 - _y0);
        var reduce = 0;
        while (maxLongSide > 0 && reduce < minLevels && (longSide + (2 << reduce) - 1) >> (reduce + 1) >= maxLongSide) reduce++;
        int ox0 = CeilShift(_x0, reduce), oy0 = CeilShift(_y0, reduce), width = CeilShift(_x1, reduce) - ox0, height = CeilShift(_y1, reduce) - oy0;
        var pixels = new byte[(long)width * height];
        var blocks = new JpxBlockDecoder();
        for (var t = 0; t < _tiles.Length; t++)
        {
            _check?.Invoke();
            int p = t % _tilesX, q = t / _tilesX;
            int tx0 = (int)Math.Max(_tileX0 + (long)p * _tileW, _x0), tx1 = (int)Math.Min(_tileX0 + (p + 1L) * _tileW, _x1);
            int ty0 = (int)Math.Max(_tileY0 + (long)q * _tileH, _y0), ty1 = (int)Math.Min(_tileY0 + (q + 1L) * _tileH, _y1);
            var tile = _tiles[t];
            var weights = Weights(tile, out var constant);
            int rx0 = CeilShift(tx0, reduce), rx1 = CeilShift(tx1, reduce), ry0 = CeilShift(ty0, reduce), ry1 = CeilShift(ty1, reduce);
            if (rx1 <= rx0 || ry1 <= ry0) continue;
            // The sum and one component plane at a time, before either is allocated (a single huge tile cannot be decoded in parts).
            if ((long)(rx1 - rx0) * (ry1 - ry0) * sizeof(float) * (used + 1) > MaxWorkingBytes) throw TooLarge();
            var sum = new float[(rx1 - rx0) * (ry1 - ry0)];
            if (tile is not null)
            {
                var styles = new JpxCompStyle[_comps.Length];
                var quants = new JpxQuant[_comps.Length];
                for (var c = 0; c < _comps.Length; c++) (styles[c], quants[c]) = (StyleOf(tile, c), QuantOf(tile, c));
                var packets = new JpxPackets(new JpxTile(tx0, ty0, tx1, ty1, CodOf(tile), styles, quants, _comps, TileData(tile)), _check);
                packets.ReadAll();
                foreach (var (c, weight) in weights)
                {
                    var (plane, cx0, cy0, cw, ch) = packets.Reconstruct(c, reduce, blocks);
                    if (cw == 0 || ch == 0) continue;
                    var columns = new int[rx1 - rx0];
                    for (var x = rx0; x < rx1; x++) columns[x - rx0] = Math.Clamp(x / _comps[c].Dx - cx0, 0, cw - 1);
                    for (var y = ry0; y < ry1; y++)
                    {
                        var row = Math.Clamp(y / _comps[c].Dy - cy0, 0, ch - 1) * cw;
                        var at = (y - ry0) * (rx1 - rx0);
                        for (var x = 0; x < columns.Length; x++) sum[at + x] += weight * plane[row + columns[x]];
                    }
                }
            }
            for (var y = ry0; y < ry1; y++)
            {
                var source = (y - ry0) * (rx1 - rx0);
                var target = (long)(y - oy0) * width + (rx0 - ox0);
                for (var x = 0; x < rx1 - rx0; x++) pixels[target + x] = (byte)Math.Clamp((int)MathF.Round(sum[source + x] + constant), 0, 255);
            }
        }
        return new GreyImage(width, height, pixels);
    }

    internal static int CeilShift(int value, int shift) => (int)(((long)value + (1L << shift) - 1) >> shift);

    internal static int CeilDiv(long value, long divisor) => (int)((value + divisor - 1) / divisor);

    /// <summary>The tile's packet data: its tile-part bodies joined in order.</summary>
    private byte[] TileData(TileHeader tile)
    {
        var parts = tile.Parts;
        var total = 0;
        foreach (var (_, length) in parts) total += length;
        var data = new byte[total];
        var at = 0;
        foreach (var (start, length) in parts)
        {
            Array.Copy(_cs, start, data, at, length);
            at += length;
        }
        return data;
    }
}
