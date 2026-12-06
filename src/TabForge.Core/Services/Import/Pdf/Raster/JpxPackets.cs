namespace TabForge.Services.Import;

/// <summary>A code-block: its area in subband coordinates, what the packet headers said about it and where its bytes lie in the tile data.</summary>
internal sealed class JpxBlock(int x0, int y0, int x1, int y1)
{
    public readonly int X0 = x0, Y0 = y0, X1 = x1, Y1 = y1;
    public bool Included;
    public int ZeroPlanes, Passes, LengthBits = 3;
    /// <summary>(start, length) pairs in the tile data; made with the block's first bytes.</summary>
    public List<int>? Chunks;
    /// <summary>Codeword segments in order: first pass, passes, and the end of its chunks in <see cref="Chunks"/> (as a pair count).</summary>
    public List<JpxSegment>? Segments;
}

internal sealed class JpxSegment(int firstPass)
{
    public readonly int FirstPass = firstPass;
    public int Passes, ChunkEnd;
}

// Owns: one tile's tier-2 structure: resolutions, subbands, precincts and code-blocks; the five progression orders; packet headers
//   (tag trees, pass counts, lengths and codeword segments); and the reconstruction of one component (code-blocks, then JpxWavelet).
// Does not own: the codestream headers (JpxDecoder) or code-block decoding (JpxBlockDecoder).
// Tests: JpxDecoderTests.
/// <summary>The packets of one tile, read into per-code-block segments, and the reconstruction of a component from them.</summary>
internal sealed class JpxPackets
{
    private sealed class Band(int kind, int x0, int y0, int x1, int y1)
    {
        public readonly int Kind = kind, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1;   // kind: 0 LL, 1 HL, 2 LH, 3 HH
        public int Planes;
        public float Step;
    }

    private sealed class Resolution
    {
        public int X0, Y0, X1, Y1, PrecinctWidth, PrecinctHeight, BlockWidth, BlockHeight, PrecinctsWide, PrecinctsHigh;
        public Band[] Bands = [];
        public PrecinctBand[]?[] Precincts = [];
    }

    private sealed class PrecinctBand(int blocksWide, int blocksHigh, JpxBlock[] blocks)
    {
        public readonly int BlocksWide = blocksWide;
        public readonly JpxBlock[] Blocks = blocks;
        public readonly JpxTagTree Inclusion = new(blocksWide, blocksHigh), Zero = new(blocksWide, blocksHigh);
    }

    private sealed class Component
    {
        public int X0, Y0, X1, Y1, Levels;
        public Resolution[] Resolutions = [];
    }

    private readonly JpxTile _tile;
    private readonly Action? _check;
    private readonly Component[] _comps;
    private readonly JpxBits _bits;
    private readonly List<(JpxBlock Block, JpxSegment Segment, int Length, int Passes)> _pending = new();
    private int _pos, _blocks, _packets;

    public JpxPackets(JpxTile tile, Action? check)
    {
        _tile = tile;
        _check = check;
        _bits = new JpxBits(tile.Data);
        _comps = new Component[tile.Comps.Length];
        long precincts = 0;
        for (var c = 0; c < _comps.Length; c++)
        {
            var (depth, _, dx, dy) = tile.Comps[c];
            var style = tile.Styles[c];
            var comp = _comps[c] = new Component
            {
                X0 = JpxDecoder.CeilDiv(tile.X0, dx), Y0 = JpxDecoder.CeilDiv(tile.Y0, dy), X1 = JpxDecoder.CeilDiv(tile.X1, dx),
                Y1 = JpxDecoder.CeilDiv(tile.Y1, dy), Levels = style.Levels, Resolutions = new Resolution[style.Levels + 1],
            };
            for (var r = 0; r <= style.Levels; r++)
            {
                var res = comp.Resolutions[r] = MakeResolution(comp, style, tile.Quants[c], depth, r);
                precincts += (long)res.PrecinctsWide * res.PrecinctsHigh;
                if (precincts > JpxDecoder.MaxPrecinctsPerTile) throw JpxDecoder.Bad();
                res.Precincts = new PrecinctBand[]?[res.PrecinctsWide * res.PrecinctsHigh];
            }
        }
    }

    private static Resolution MakeResolution(Component comp, JpxCompStyle style, JpxQuant quant, int depth, int r)
    {
        var level = comp.Levels - r;
        var res = new Resolution
        {
            X0 = JpxDecoder.CeilShift(comp.X0, level), Y0 = JpxDecoder.CeilShift(comp.Y0, level),
            X1 = JpxDecoder.CeilShift(comp.X1, level), Y1 = JpxDecoder.CeilShift(comp.Y1, level),
            PrecinctWidth = style.Precincts[r] & 0x0F, PrecinctHeight = style.Precincts[r] >> 4,
        };
        res.BlockWidth = Math.Min(style.BlockWidth, r == 0 ? res.PrecinctWidth : res.PrecinctWidth - 1);
        res.BlockHeight = Math.Min(style.BlockHeight, r == 0 ? res.PrecinctHeight : res.PrecinctHeight - 1);
        if (res.X1 > res.X0 && res.Y1 > res.Y0)
        {
            res.PrecinctsWide = (int)((res.X1 - 1L >> res.PrecinctWidth) - (res.X0 >> res.PrecinctWidth) + 1);
            res.PrecinctsHigh = (int)((res.Y1 - 1L >> res.PrecinctHeight) - (res.Y0 >> res.PrecinctHeight) + 1);
        }
        if (r == 0) res.Bands = [new Band(0, res.X0, res.Y0, res.X1, res.Y1)];
        else
        {
            int lx0 = (res.X0 + 1) >> 1, lx1 = (res.X1 + 1) >> 1, ly0 = (res.Y0 + 1) >> 1, ly1 = (res.Y1 + 1) >> 1;
            int hx0 = res.X0 >> 1, hx1 = res.X1 >> 1, hy0 = res.Y0 >> 1, hy1 = res.Y1 >> 1;
            res.Bands = [new Band(1, hx0, ly0, hx1, ly1), new Band(2, lx0, hy0, lx1, hy1), new Band(3, hx0, hy0, hx1, hy1)];
        }
        foreach (var band in res.Bands) Quantise(band, quant, depth, r);
        return res;
    }

    /// <summary>The band's magnitude bit-planes and its dequantisation step (E.1).</summary>
    private static void Quantise(Band band, JpxQuant quant, int depth, int r)
    {
        var index = r == 0 ? 0 : 3 * (r - 1) + band.Kind;
        int exponent, mantissa;
        if (quant.Style == 1)
        {
            exponent = Math.Max(0, (quant.Steps[0] >> 11) - (r == 0 ? 0 : r - 1));
            mantissa = quant.Steps[0] & 0x7FF;
        }
        else
        {
            if (index >= quant.Steps.Length) throw JpxDecoder.Bad();
            (exponent, mantissa) = (quant.Steps[index] >> 11, quant.Steps[index] & 0x7FF);
        }
        band.Planes = quant.Guard + exponent - 1;
        if (band.Planes > 30) throw JpxDecoder.Bad();   // magnitudes in half units must fit an int
        var gain = band.Kind == 0 ? 0 : band.Kind == 3 ? 2 : 1;
        band.Step = quant.Style == 0 ? 1f : MathF.ScaleB(1f + mantissa / 2048f, depth + gain - exponent);
    }

    /// <summary>Reads the tile's packets in its progression order until they or the data run out.</summary>
    public void ReadAll()
    {
        var cod = _tile.Cod;
        var maxRes = 0;
        foreach (var comp in _comps) maxRes = Math.Max(maxRes, comp.Levels + 1);
        int layers = cod.Layers, count = _comps.Length;
        switch (cod.Progression)
        {
            case 0:   // LRCP
                for (var l = 0; l < layers; l++)
                    for (var r = 0; r < maxRes; r++)
                        for (var c = 0; c < count; c++)
                            if (!Precincts(l, r, c)) return;
                break;
            case 1:   // RLCP
                for (var r = 0; r < maxRes; r++)
                    for (var l = 0; l < layers; l++)
                        for (var c = 0; c < count; c++)
                            if (!Precincts(l, r, c)) return;
                break;
            default:
                Positional(cod.Progression, maxRes, layers);
                break;
        }
    }

    private bool Precincts(int l, int r, int c)
    {
        if (r > _comps[c].Levels) return true;
        var res = _comps[c].Resolutions[r];
        for (var k = 0; k < res.Precincts.Length; k++)
            if (!Packet(c, r, k, l)) return false;
        return true;
    }

    /// <summary>RPCL (2), PCRL (3) and CPRL (4): precincts in the order of their position on the reference grid (B.12.1.3-5).</summary>
    private void Positional(int order, int maxRes, int layers)
    {
        if (order == 4)
        {
            for (var c = 0; c < _comps.Length; c++)
                if (!Positions(c, c + 1, 0, maxRes, order, layers)) return;
            return;
        }
        if (order == 3)
        {
            Positions(0, _comps.Length, 0, maxRes, order, layers);
            return;
        }
        for (var r = 0; r < maxRes; r++)
            if (!Positions(0, _comps.Length, r, r + 1, order, layers)) return;
    }

    /// <summary>Walks the tile's positions for components [c0, c1) and resolutions [r0, r1); false when the data ran out.</summary>
    private bool Positions(int c0, int c1, int r0, int r1, int order, int layers)
    {
        long stepX = long.MaxValue, stepY = long.MaxValue;
        for (var c = c0; c < c1; c++)
            for (var r = r0; r < Math.Min(r1, _comps[c].Levels + 1); r++)
            {
                var res = _comps[c].Resolutions[r];
                if (res.Precincts.Length == 0) continue;
                var level = _comps[c].Levels - r;
                stepX = Math.Min(stepX, (long)_tile.Comps[c].Dx << (res.PrecinctWidth + level));
                stepY = Math.Min(stepY, (long)_tile.Comps[c].Dy << (res.PrecinctHeight + level));
            }
        if (stepX == long.MaxValue) return true;
        if (((_tile.X1 - _tile.X0) / stepX + 1) * ((_tile.Y1 - _tile.Y0) / stepY + 1) > 4L * JpxDecoder.MaxPrecinctsPerTile) throw JpxDecoder.Bad();
        for (long y = _tile.Y0; y < _tile.Y1; y += stepY - y % stepY)
        {
            _check?.Invoke();
            for (long x = _tile.X0; x < _tile.X1; x += stepX - x % stepX)
            {
                if (order == 2)
                {
                    for (var c = c0; c < c1; c++)
                        if (!At(c, r0, x, y, layers)) return false;
                }
                else
                {
                    for (var c = c0; c < c1; c++)
                        for (var r = r0; r < r1; r++)
                            if (!At(c, r, x, y, layers)) return false;
                }
            }
        }
        return true;
    }

    /// <summary>The packets of every layer of the precinct of component <paramref name="c"/>, resolution <paramref name="r"/> that starts at (x, y), if one does.</summary>
    private bool At(int c, int r, long x, long y, int layers)
    {
        var comp = _comps[c];
        if (r > comp.Levels) return true;
        var res = comp.Resolutions[r];
        if (res.PrecinctsWide == 0 || res.PrecinctsHigh == 0) return true;
        var level = comp.Levels - r;
        long dx = (long)_tile.Comps[c].Dx << level, dy = (long)_tile.Comps[c].Dy << level;
        var startsX = x % (dx << res.PrecinctWidth) == 0 || (x == _tile.X0 && ((long)res.X0 << level) % (1L << (res.PrecinctWidth + level)) != 0);
        var startsY = y % (dy << res.PrecinctHeight) == 0 || (y == _tile.Y0 && ((long)res.Y0 << level) % (1L << (res.PrecinctHeight + level)) != 0);
        if (!startsX || !startsY) return true;
        var px = (JpxDecoder.CeilDiv(x, dx) >> res.PrecinctWidth) - (res.X0 >> res.PrecinctWidth);
        var py = (JpxDecoder.CeilDiv(y, dy) >> res.PrecinctHeight) - (res.Y0 >> res.PrecinctHeight);
        if (px < 0 || py < 0 || px >= res.PrecinctsWide || py >= res.PrecinctsHigh) return true;
        for (var l = 0; l < layers; l++)
            if (!Packet(c, r, px + py * res.PrecinctsWide, l)) return false;
        return true;
    }

    /// <summary>One packet: its header (B.10) and then its code-block bytes. False when the tile data ran out (the rest of the tile stays as read).</summary>
    private bool Packet(int c, int r, int k, int layer)
    {
        if ((++_packets & 15) == 0) _check?.Invoke();
        var data = _tile.Data;
        if (_tile.Cod.Sop && _pos + 6 <= data.Length && data[_pos] == 0xFF && data[_pos + 1] == 0x91) _pos += 6;
        if (_pos >= data.Length) return false;
        var res = _comps[c].Resolutions[r];
        var precinct = res.Precincts[k] ??= MakePrecinct(res, k);
        _bits.Start(_pos);
        _pending.Clear();
        if (_bits.Bit() == 1)
        {
            var style = _tile.Styles[c].BlockStyle;
            foreach (var band in precinct)
                for (var i = 0; i < band.Blocks.Length; i++)
                {
                    var block = band.Blocks[i];
                    int bx = i % band.BlocksWide, by = i / band.BlocksWide;
                    var included = block.Included ? _bits.Bit() == 1 : band.Inclusion.Decode(_bits, bx, by, layer + 1);
                    if (!included) continue;
                    if (!block.Included)
                    {
                        var zero = 0;
                        while (!band.Zero.Decode(_bits, bx, by, zero + 1) && !_bits.Overrun)
                            if (++zero > 64) throw JpxDecoder.Bad();
                        block.ZeroPlanes = zero;
                        block.Included = true;
                    }
                    Contribution(block, Passes(), style);
                }
        }
        _bits.Align();
        if (_bits.Overrun)
        {
            for (var j = _pending.Count - 1; j >= 0; j--) Undo(_pending[j]);
            return false;
        }
        _pos = _bits.Offset;
        if (_tile.Cod.Eph && _pos + 2 <= data.Length && data[_pos] == 0xFF && data[_pos + 1] == 0x92) _pos += 2;
        for (var i = 0; i < _pending.Count; i++)
        {
            var (block, segment, length, _) = _pending[i];
            if (length > data.Length - _pos)
            {
                for (var j = _pending.Count - 1; j >= i; j--) Undo(_pending[j]);
                return false;
            }
            block.Chunks ??= new List<int>();
            block.Chunks.Add(_pos);
            block.Chunks.Add(length);
            segment.ChunkEnd = block.Chunks.Count / 2;
            _pos += length;
        }
        return true;
    }

    /// <summary>The passes a packet adds to a block, split into codeword segments (each with its own length), per the termination and bypass styles.</summary>
    private void Contribution(JpxBlock block, int passes, int style)
    {
        while (_bits.Bit() == 1)
            if (++block.LengthBits > 31) throw JpxDecoder.Bad();
        if (block.Passes + passes > 3 * 32) throw JpxDecoder.Bad();
        block.Segments ??= new List<JpxSegment>();
        while (passes > 0)
        {
            var segment = block.Segments.Count > 0 ? block.Segments[^1] : null;
            if (segment is null || segment.FirstPass + segment.Passes >= SegmentEnd(segment.FirstPass, style))
            {
                segment = new JpxSegment(block.Passes);
                block.Segments.Add(segment);
            }
            var n = Math.Min(passes, SegmentEnd(segment.FirstPass, style) - block.Passes);
            var bits = block.LengthBits + Log2(n);
            if (bits > 31) throw JpxDecoder.Bad();
            _pending.Add((block, segment, _bits.Read(bits), n));
            segment.Passes += n;
            block.Passes += n;
            passes -= n;
        }
    }

    private static void Undo((JpxBlock Block, JpxSegment Segment, int Length, int Passes) pending)
    {
        pending.Segment.Passes -= pending.Passes;
        pending.Block.Passes -= pending.Passes;
        if (pending.Segment.Passes == 0) pending.Block.Segments!.Remove(pending.Segment);
    }

    /// <summary>The pass after the last one of the codeword segment that starts at <paramref name="first"/>.</summary>
    internal static int SegmentEnd(int first, int style)
    {
        if ((style & 4) != 0) return first + 1;   // termination on each pass
        if ((style & 1) == 0) return int.MaxValue;
        if (first < 10) return 10;   // bypass: the first four bit-planes are one MQ segment, then raw (SP, MR) and MQ (cleanup) alternate
        return (first - 10) % 3 == 2 ? first + 1 : first - (first - 10) % 3 + 2;
    }

    private static int Log2(int n) => 31 - int.LeadingZeroCount(n);

    /// <summary>Number of coding passes (Table B.4).</summary>
    private int Passes()
    {
        if (_bits.Bit() == 0) return 1;
        if (_bits.Bit() == 0) return 2;
        var v = _bits.Read(2);
        if (v < 3) return 3 + v;
        v = _bits.Read(5);
        return v < 31 ? 6 + v : 37 + _bits.Read(7);
    }

    /// <summary>The code-blocks of each band of precinct <paramref name="k"/>, made when its first packet is read.</summary>
    private PrecinctBand[] MakePrecinct(Resolution res, int k)
    {
        int px = k % res.PrecinctsWide + (res.X0 >> res.PrecinctWidth), py = k / res.PrecinctsWide + (res.Y0 >> res.PrecinctHeight);
        var shrink = res.Bands[0].Kind == 0 ? 0 : 1;
        int pw = res.PrecinctWidth - shrink, ph = res.PrecinctHeight - shrink;
        long x0 = (long)px << pw, y0 = (long)py << ph, x1 = x0 + (1L << pw), y1 = y0 + (1L << ph);
        var bands = new PrecinctBand[res.Bands.Length];
        for (var b = 0; b < bands.Length; b++)
        {
            var band = res.Bands[b];
            int ix0 = (int)Math.Max(x0, band.X0), iy0 = (int)Math.Max(y0, band.Y0), ix1 = (int)Math.Min(x1, band.X1), iy1 = (int)Math.Min(y1, band.Y1);
            if (ix1 <= ix0 || iy1 <= iy0)
            {
                bands[b] = new PrecinctBand(0, 0, []);
                continue;
            }
            int bw = res.BlockWidth, bh = res.BlockHeight;
            int cx0 = ix0 >> bw, cy0 = iy0 >> bh, wide = ((ix1 - 1) >> bw) - cx0 + 1, high = ((iy1 - 1) >> bh) - cy0 + 1;
            _blocks += wide * high;
            if (_blocks > JpxDecoder.MaxBlocksPerTile) throw JpxDecoder.Bad();
            var blocks = new JpxBlock[wide * high];
            for (var j = 0; j < high; j++)
                for (var i = 0; i < wide; i++)
                {
                    int bx = (cx0 + i) << bw, by = (cy0 + j) << bh;
                    blocks[j * wide + i] = new JpxBlock(Math.Max(bx, ix0), Math.Max(by, iy0), Math.Min(bx + (1 << bw), ix1), Math.Min(by + (1 << bh), iy1));
                }
            bands[b] = new PrecinctBand(wide, high, blocks);
        }
        return bands;
    }

    /// <summary>
    /// Component <paramref name="c"/> at <paramref name="reduce"/> levels below full size: its code-blocks decoded into one plane (subbands in
    /// Mallat layout) and the inverse wavelet applied. Returns the plane and its area on the component's reduced grid.
    /// </summary>
    public (float[] Plane, int X0, int Y0, int Width, int Height) Reconstruct(int c, int reduce, JpxBlockDecoder decoder)
    {
        var comp = _comps[c];
        var top = comp.Levels - reduce;
        var full = comp.Resolutions[top];
        int width = full.X1 - full.X0, height = full.Y1 - full.Y0;
        if (width <= 0 || height <= 0) return ([], full.X0, full.Y0, 0, 0);
        if ((long)width * height * sizeof(float) > JpxDecoder.MaxWorkingBytes) throw JpxDecoder.TooLarge();
        var plane = new float[width * height];
        var style = _tile.Styles[c];
        for (var r = 0; r <= top; r++)
        {
            var res = comp.Resolutions[r];
            var below = r == 0 ? null : comp.Resolutions[r - 1];
            foreach (var precinct in res.Precincts)
            {
                if (precinct is null) continue;
                for (var b = 0; b < precinct.Length; b++)
                {
                    var band = res.Bands[b];
                    int offX = band.Kind is 1 or 3 ? below!.X1 - below.X0 : 0, offY = band.Kind is 2 or 3 ? below!.Y1 - below.Y0 : 0;
                    foreach (var block in precinct[b].Blocks)
                    {
                        if (block.Passes == 0) continue;
                        _check?.Invoke();
                        var at = (offY + block.Y0 - band.Y0) * width + offX + block.X0 - band.X0;
                        decoder.Decode(block, _tile.Data, band.Kind, band.Planes, style.BlockStyle, style.Reversible, band.Step, plane, at, width);
                    }
                }
            }
        }
        var bounds = new (int X0, int Y0, int X1, int Y1)[top + 1];
        for (var r = 0; r <= top; r++) bounds[r] = (comp.Resolutions[r].X0, comp.Resolutions[r].Y0, comp.Resolutions[r].X1, comp.Resolutions[r].Y1);
        JpxWavelet.Inverse(plane, width, bounds, style.Reversible, _check);
        return (plane, full.X0, full.Y0, width, height);
    }
}

/// <summary>Packet-header bits (B.10.1): most significant first, with a stuffed zero bit after each 0xFF byte.</summary>
internal sealed class JpxBits(byte[] data)
{
    private int _buffer, _count;
    private bool _afterFF;

    public int Offset { get; private set; }
    /// <summary>True once a read went past the end of the data (it then reads zeros).</summary>
    public bool Overrun { get; private set; }

    public void Start(int position)
    {
        Offset = position;
        _count = 0;
        _afterFF = false;
        Overrun = false;
    }

    public int Bit()
    {
        if (_count == 0)
        {
            if (Offset >= data.Length)
            {
                Overrun = true;
                return 0;
            }
            _buffer = data[Offset++];
            _count = _afterFF ? 7 : 8;
            _afterFF = _buffer == 0xFF;
        }
        _count--;
        return (_buffer >> _count) & 1;
    }

    public int Read(int bits)
    {
        var value = 0;
        for (var i = 0; i < bits; i++) value = value << 1 | Bit();
        return value;
    }

    /// <summary>Ends the header on a byte boundary; after a 0xFF byte the next byte holds only its stuffed bit and is skipped.</summary>
    public void Align()
    {
        _count = 0;
        if (_afterFF) Offset++;
        _afterFF = false;
    }
}

/// <summary>A tag tree (B.10.2) decoded incrementally across packets: each node keeps its value and the lower bound learnt so far.</summary>
internal sealed class JpxTagTree
{
    private readonly int[] _value, _low, _start, _wide;
    private readonly int _levels;

    public JpxTagTree(int wide, int high)
    {
        var starts = new List<int>();
        var widths = new List<int>();
        var total = 0;
        do
        {
            starts.Add(total);
            widths.Add(wide);
            total += wide * high;
            if (wide == 1 && high == 1) break;
            (wide, high) = ((wide + 1) >> 1, (high + 1) >> 1);
        }
        while (wide > 0 && high > 0);
        (_start, _wide, _levels) = (starts.ToArray(), widths.ToArray(), starts.Count);
        _value = new int[total];
        _low = new int[total];
        Array.Fill(_value, int.MaxValue);
    }

    /// <summary>Reads bits until the leaf's value is known to be below <paramref name="threshold"/> or not; true when it is below.</summary>
    public bool Decode(JpxBits bits, int x, int y, int threshold)
    {
        var low = 0;
        var node = 0;
        for (var level = _levels - 1; level >= 0; level--)
        {
            node = _start[level] + (y >> level) * _wide[level] + (x >> level);
            if (low > _low[node]) _low[node] = low;
            else low = _low[node];
            while (low < threshold && low < _value[node])
            {
                if (bits.Bit() == 1) _value[node] = low;
                else low++;
                if (bits.Overrun) return false;
            }
            _low[node] = low;
        }
        return _value[node] < threshold;
    }
}
