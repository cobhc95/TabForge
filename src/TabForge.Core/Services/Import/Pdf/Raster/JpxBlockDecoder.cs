namespace TabForge.Services.Import;

// Owns: JPEG 2000 tier-1: the MQ arithmetic decoder (Annex C), raw (bypass) segments, and the EBCOT significance, refinement and cleanup
//   passes of one code-block (Annex D) with the reset, termination, vertically causal and segmentation-symbol styles; dequantisation.
// Does not own: which bytes and passes belong to a block (JpxPackets).
// Tests: JpxDecoderTests.
/// <summary>Decodes code-blocks into a coefficient plane. One instance per picture: its buffers are reused from block to block.</summary>
internal sealed class JpxBlockDecoder
{
    // Per-sample flag bits: significance of the eight neighbours, signs of the four direct ones, then the sample's own state.
    private const int NW = 1, N = 2, NE = 4, W = 8, E = 16, SW = 32, S = 64, SE = 128;
    private const int NegN = 256, NegW = 512, NegE = 1024, NegS = 2048, Sig = 4096, Visit = 8192, Refined = 16384, Neg = 32768;
    private const int BelowMask = ~(SW | S | SE | NegS);
    private const int RunContext = 17, UniformContext = 18;

    private readonly byte[][] _zero = [new byte[256], new byte[256], new byte[256]];   // zero coding context: LL/LH, HL, HH
    private readonly byte[] _sign = new byte[4096];   // sign context << 1 | xor bit, by the low 12 flag bits
    private readonly byte[] _states = new byte[19];   // MQ state index << 1 | MPS per context
    private readonly int[] _table = new int[47];   // Qe | next MPS state << 16 | next LPS state << 22 | switch << 28
    private int[] _flags = [];
    private int[] _magnitude = [];
    private byte[] _bytes = [];
    private int _width, _height, _stride;
    private bool _causal;

    // MQ decoder registers (C.3) and the raw decoder's byte and bit count.
    private uint _c;
    private int _a, _ct, _bp, _end;

    public JpxBlockDecoder()
    {
        for (var i = 0; i < _table.Length; i++) _table[i] = Qe[i] | NextMps[i] << 16 | NextLps[i] << 22 | Switch[i] << 28;
        for (var f = 0; f < 256; f++)
        {
            int h = Bit(f, W) + Bit(f, E), v = Bit(f, N) + Bit(f, S), d = Bit(f, NW) + Bit(f, NE) + Bit(f, SW) + Bit(f, SE);
            _zero[0][f] = ZeroContext(h, v, d);
            _zero[1][f] = ZeroContext(v, h, d);
            var hv = h + v;
            _zero[2][f] = (byte)(d >= 3 ? 8 : d == 2 ? (hv >= 1 ? 7 : 6) : d == 1 ? (hv >= 2 ? 5 : hv == 1 ? 4 : 3) : (hv >= 2 ? 2 : hv));
        }
        for (var f = 0; f < 4096; f++)
        {
            int h = Math.Clamp(Contribution(f, W, NegW) + Contribution(f, E, NegE), -1, 1);
            int v = Math.Clamp(Contribution(f, N, NegN) + Contribution(f, S, NegS), -1, 1);
            // Table D.3: the context and whether the decoded bit is flipped.
            int context = h == 0 ? (v == 0 ? 9 : 10) : h * v == 1 ? 13 : h * v == 0 ? 12 : 11, flip = (h == 0 ? v : h) < 0 ? 1 : 0;
            _sign[f] = (byte)(context << 1 | flip);
        }
    }

    private static int Bit(int flags, int bit) => (flags & bit) != 0 ? 1 : 0;

    private static int Contribution(int flags, int sig, int neg) => (flags & sig) == 0 ? 0 : (flags & neg) != 0 ? -1 : 1;

    /// <summary>Table D.1 for LL and LH bands (HL swaps h and v).</summary>
    private static byte ZeroContext(int h, int v, int d) => (byte)(h == 2 ? 8 : h == 1 ? (v >= 1 ? 7 : d >= 1 ? 6 : 5) : v == 2 ? 4 : v == 1 ? 3 : d >= 2 ? 2 : d);

    /// <summary>
    /// Decodes <paramref name="block"/> from <paramref name="data"/> and writes its dequantised coefficients into <paramref name="plane"/>
    /// from <paramref name="at"/> with row stride <paramref name="stride"/>. <paramref name="kind"/>: 0 LL, 1 HL, 2 LH, 3 HH.
    /// </summary>
    public void Decode(JpxBlock block, byte[] data, int kind, int planes, int style, bool reversible, float step, float[] plane, int at, int stride)
    {
        int width = block.X1 - block.X0, height = block.Y1 - block.Y0;
        var top = planes - 1 - block.ZeroPlanes;
        if (top < 0 || width <= 0 || height <= 0 || block.Segments is null || block.Chunks is null) return;
        Prepare(width, height, (style & 8) != 0);
        var total = 0;
        for (var i = 1; i < block.Chunks.Count; i += 2) total += block.Chunks[i];
        if (_bytes.Length < total) _bytes = new byte[Math.Max(total, _bytes.Length * 2)];
        ResetContexts();
        var zero = _zero[kind == 1 ? 1 : kind == 3 ? 2 : 0];
        int pass = 0, chunk = 0, filled = 0;
        foreach (var segment in block.Segments)
        {
            var start = filled;
            for (; chunk < segment.ChunkEnd; chunk++)
            {
                int from = block.Chunks[2 * chunk], length = block.Chunks[2 * chunk + 1];
                Array.Copy(data, from, _bytes, filled, length);
                filled += length;
            }
            var raw = (style & 1) != 0 && segment.FirstPass >= 10 && (segment.FirstPass - 10) % 3 != 2;
            if (raw) (_bp, _end, _c, _ct) = (start, filled, 0, 0);
            else StartMq(start, filled);
            for (var k = 0; k < segment.Passes; k++, pass++)
            {
                var bitPlane = pass == 0 ? top : top - (pass + 2) / 3;
                if (bitPlane < 0) break;
                var type = pass == 0 ? 2 : (pass - 1) % 3;
                if (type == 0) Significance(bitPlane, raw, zero);
                else if (type == 1) Refinement(bitPlane, raw);
                else Cleanup(bitPlane, zero, (style & 0x20) != 0);
                if ((style & 2) != 0) ResetContexts();
            }
        }
        // Magnitudes are kept in half units at the middle of the interval their decoded bits leave open (exact once bit-plane 0 is in).
        var scale = 0.5f * step;
        for (var y = 0; y < height; y++)
        {
            var row = at + y * stride;
            for (var x = 0; x < width; x++)
            {
                var m = _magnitude[y * width + x];
                if (m == 0) continue;
                var value = reversible ? (m >> 1) * step : m * scale;
                plane[row + x] = (_flags[(y + 1) * _stride + x + 1] & Neg) != 0 ? -value : value;
            }
        }
    }

    private void Prepare(int width, int height, bool causal)
    {
        (_width, _height, _stride, _causal) = (width, height, width + 2, causal);
        var flags = (width + 2) * (height + 2);
        if (_flags.Length < flags) _flags = new int[flags];
        else Array.Clear(_flags, 0, flags);
        if (_magnitude.Length < width * height) _magnitude = new int[width * height];
        else Array.Clear(_magnitude, 0, width * height);
    }

    private void ResetContexts()
    {
        Array.Clear(_states);
        _states[0] = 4 << 1;
        _states[RunContext] = 3 << 1;
        _states[UniformContext] = 46 << 1;
    }

    private void Significant(int i, int y, int x, int bitPlane, bool negative)
    {
        var f = _flags;
        int s = _stride, sign = negative ? 1 : 0;
        f[i] |= Sig | (negative ? Neg : 0);
        f[i - s - 1] |= SE;
        f[i - s] |= S | sign * NegS;
        f[i - s + 1] |= SW;
        f[i - 1] |= E | sign * NegE;
        f[i + 1] |= W | sign * NegW;
        f[i + s - 1] |= NE;
        f[i + s] |= N | sign * NegN;
        f[i + s + 1] |= NW;
        _magnitude[y * _width + x] = 3 << bitPlane;   // 1.5 times the bit-plane, in half units
    }

    /// <summary>The mask of the flags a context is formed from: in vertically causal mode the last row of a stripe does not see the stripe below.</summary>
    private int Mask(int y) => _causal && (y & 3) == 3 ? BelowMask : -1;

    private bool SignBit(int f)
    {
        var entry = _sign[f & 0xFFF];
        return (Mq(entry >> 1) ^ (entry & 1)) != 0;
    }

    private void Significance(int bitPlane, bool raw, byte[] zero)
    {
        var flags = _flags;
        int s = _stride;
        for (var y0 = 0; y0 < _height; y0 += 4)
        {
            var end = Math.Min(y0 + 4, _height);
            for (var x = 0; x < _width; x++)
            {
                var top = (y0 + 1) * s + x + 1;
                if (end - y0 == 4 && ((flags[top] | flags[top + s] | flags[top + 2 * s] | flags[top + 3 * s]) & 0xFF) == 0) continue;   // no candidate
                for (int y = y0, i = top; y < end; y++, i += s)
                {
                    var f = flags[i];
                    if ((f & Sig) != 0 || (f & 0xFF) == 0) continue;
                    f &= Mask(y);
                    if ((f & 0xFF) == 0) continue;
                    flags[i] |= Visit;
                    if ((raw ? Raw() : Mq(zero[f & 0xFF])) == 0) continue;
                    Significant(i, y, x, bitPlane, raw ? Raw() != 0 : SignBit(f));
                }
            }
        }
    }

    private void Refinement(int bitPlane, bool raw)
    {
        var flags = _flags;
        for (var y0 = 0; y0 < _height; y0 += 4)
        {
            var end = Math.Min(y0 + 4, _height);
            for (var x = 0; x < _width; x++)
                for (int y = y0, i = (y0 + 1) * _stride + x + 1; y < end; y++, i += _stride)
                {
                    var f = flags[i];
                    if ((f & (Sig | Visit)) != Sig) continue;
                    f &= Mask(y);
                    var bit = raw ? Raw() : Mq((f & Refined) != 0 ? 16 : (f & 0xFF) != 0 ? 15 : 14);
                    _magnitude[y * _width + x] += bit != 0 ? 1 << bitPlane : -(1 << bitPlane);
                    flags[i] |= Refined;
                }
        }
    }

    private void Cleanup(int bitPlane, byte[] zero, bool segmentation)
    {
        var flags = _flags;
        int s = _stride, last = _causal ? BelowMask : -1;
        for (var y0 = 0; y0 < _height; y0 += 4)
        {
            var end = Math.Min(y0 + 4, _height);
            for (var x = 0; x < _width; x++)
            {
                var y = y0;
                var i = (y0 + 1) * s + x + 1;
                if (end - y0 == 4 && ((flags[i] | flags[i + s] | flags[i + 2 * s] | (flags[i + 3 * s] & last)) & (0xFF | Sig | Visit)) == 0)
                {
                    if (Mq(RunContext) == 0) continue;
                    y = y0 + (Mq(UniformContext) << 1 | Mq(UniformContext));
                    i += (y - y0) * s;
                    Significant(i, y, x, bitPlane, SignBit(flags[i] & Mask(y)));
                    y++;
                    i += s;
                }
                for (; y < end; y++, i += s)
                {
                    var f = flags[i];
                    if ((f & (Sig | Visit)) == 0)
                    {
                        f &= Mask(y);
                        if (Mq(zero[f & 0xFF]) != 0) Significant(i, y, x, bitPlane, SignBit(f));
                    }
                    flags[i] &= ~Visit;
                }
            }
        }
        if (segmentation)
            for (var k = 0; k < 4; k++) Mq(UniformContext);
    }

    private int Byte(int at) => at < _end ? _bytes[at] : 0xFF;

    /// <summary>A raw (bypass) bit: after a 0xFF byte the next byte gives only seven bits.</summary>
    private int Raw()
    {
        if (_ct == 0)
        {
            if (_c == 0xFF)
            {
                var b = Byte(_bp);
                if (b > 0x8F) (_c, _ct) = (0xFF, 8);
                else (_c, _ct, _bp) = ((uint)b, 7, _bp + 1);
            }
            else (_c, _ct, _bp) = ((uint)Byte(_bp), 8, _bp + 1);
        }
        _ct--;
        return (int)(_c >> _ct) & 1;
    }

    private void StartMq(int start, int end)
    {
        (_bp, _end) = (start, end);
        _c = (uint)Byte(_bp) << 16;
        ByteIn();
        _c <<= 7;
        _ct -= 7;
        _a = 0x8000;
    }

    private void ByteIn()
    {
        if (Byte(_bp) == 0xFF)
        {
            var next = Byte(_bp + 1);
            if (next > 0x8F)
            {
                _c += 0xFF00;
                _ct = 8;
            }
            else
            {
                _bp++;
                _c += (uint)next << 9;
                _ct = 7;
            }
        }
        else
        {
            _bp++;
            _c += (uint)Byte(_bp) << 8;
            _ct = 8;
        }
    }

    /// <summary>One MQ-coded decision in context <paramref name="cx"/> (C.3.2), on local copies of the registers.</summary>
    private int Mq(int cx)
    {
        int state = _states[cx], entry = _table[state >> 1], qe = entry & 0xFFFF, mps = state & 1, a = _a - qe, d;
        var c = _c;
        if ((c >> 16) < (uint)qe)
        {
            if (a < qe) (d, state) = (mps, (entry >> 16 & 0x3F) << 1 | mps);
            else (d, state) = (1 - mps, (entry >> 22 & 0x3F) << 1 | (mps ^ entry >> 28));
            a = qe;
        }
        else
        {
            c -= (uint)qe << 16;
            if ((a & 0x8000) != 0)
            {
                (_a, _c) = (a, c);
                return mps;
            }
            if (a < qe) (d, state) = (1 - mps, (entry >> 22 & 0x3F) << 1 | (mps ^ entry >> 28));
            else (d, state) = (mps, (entry >> 16 & 0x3F) << 1 | mps);
        }
        var ct = _ct;
        do
        {
            if (ct == 0)
            {
                (_c, _ct) = (c, ct);
                ByteIn();
                (c, ct) = (_c, _ct);
            }
            a <<= 1;
            c <<= 1;
            ct--;
        }
        while ((a & 0x8000) == 0);
        (_a, _c, _ct) = (a, c, ct);
        _states[cx] = (byte)state;
        return d;
    }

    // Table C.2: probability estimates and state transitions.
    private static ReadOnlySpan<ushort> Qe =>
    [
        0x5601, 0x3401, 0x1801, 0x0AC1, 0x0521, 0x0221, 0x5601, 0x5401, 0x4801, 0x3801, 0x3001, 0x2401, 0x1C01, 0x1601, 0x5601, 0x5401,
        0x5101, 0x4801, 0x3801, 0x3401, 0x3001, 0x2801, 0x2401, 0x2201, 0x1C01, 0x1801, 0x1601, 0x1401, 0x1201, 0x1101, 0x0AC1, 0x09C1,
        0x08A1, 0x0521, 0x0441, 0x02A1, 0x0221, 0x0141, 0x0111, 0x0085, 0x0049, 0x0025, 0x0015, 0x0009, 0x0005, 0x0001, 0x5601,
    ];

    private static ReadOnlySpan<byte> NextMps =>
    [
        1, 2, 3, 4, 5, 38, 7, 8, 9, 10, 11, 12, 13, 29, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
        33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 45, 46,
    ];

    private static ReadOnlySpan<byte> NextLps =>
    [
        1, 6, 9, 12, 29, 33, 6, 14, 14, 14, 17, 18, 20, 21, 14, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29,
        30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 46,
    ];

    private static ReadOnlySpan<byte> Switch =>
    [
        1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    ];
}
