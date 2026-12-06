using System;
using System.Collections.Generic;
using System.Linq;

namespace TabForge.Avalonia.Tests;

// Owns: the test encoder's tier-1: EBCOT passes of one code-block (contexts from neighbour counts, Tables D.1-D.3), the MQ coder and raw bits.
// Does not own: wavelets, quantisation and packets (JpxTestEncoder).
// Tests: JpxDecoderTests.
internal sealed partial class JpxTestEncoder
{
    /// <summary>EBCOT tier-1 (Annex D) of one block into its codeword segments.</summary>
    private sealed class BlockCoder(Block block, int width, int height, int kind, int planes, int style)
    {
        private readonly bool[] _sig = new bool[width * height], _visit = new bool[width * height], _refined = new bool[width * height], _neg = new bool[width * height];
        private readonly byte[] _states = new byte[19];
        private MqEncoder _mq = new();
        private RawEncoder _raw = new();
        private bool _isRaw;
        private int _plane;

        public void Run()
        {
            var max = block.Q.Length == 0 ? 0 : block.Q.Max(Math.Abs);
            var used = max == 0 ? 0 : Log2(max) + 1;
            if (used > planes) throw new InvalidOperationException($"a coefficient needs {used} bit-planes, the band has {planes}");
            block.ZeroPlanes = planes - used;
            block.Passes = used == 0 ? 0 : 1 + 3 * (used - 1);
            for (var i = 0; i < block.Q.Length; i++) _neg[i] = block.Q[i] < 0;
            Reset();
            int segStart = 0, segEnd = 0;
            for (var p = 0; p < block.Passes; p++)
            {
                if (p == segEnd)
                {
                    (segStart, segEnd) = (p, SegmentEnd(p, style));
                    _isRaw = (style & 1) != 0 && p >= 10 && (p - 10) % 3 != 2;
                    (_mq, _raw) = (new MqEncoder(), new RawEncoder());
                }
                _plane = p == 0 ? used - 1 : used - 1 - (p + 2) / 3;
                var type = p == 0 ? 2 : (p - 1) % 3;
                if (type == 0) Significance();
                else if (type == 1) Refinement();
                else Cleanup();
                if ((style & 2) != 0) Reset();
                if (p + 1 == segEnd || p + 1 == block.Passes) block.Segments.Add((segStart, p + 1 - segStart, _isRaw ? _raw.Finish() : _mq.Finish()));
            }
        }

        private void Reset()
        {
            Array.Clear(_states);
            _states[0] = 4 << 1;
            _states[17] = 3 << 1;
            _states[18] = 46 << 1;
        }

        private void Code(int bit, int context)
        {
            if (_isRaw) _raw.Put(bit);
            else _mq.Encode(bit, context, _states);
        }

        private int BitAt(int i) => (Math.Abs(block.Q[i]) >> _plane) & 1;

        /// <summary>Whether the neighbour (x, y) of a sample in row <paramref name="row"/> counts as significant (vertically causal: not below a stripe).</summary>
        private bool Seen(int x, int y, int row) =>
            x >= 0 && y >= 0 && x < width && y < height && _sig[y * width + x] && !((style & 8) != 0 && (row & 3) == 3 && y == row + 1);

        private int One(int x, int y, int row) => Seen(x, y, row) ? 1 : 0;

        private int Zero(int x, int y)
        {
            int h = One(x - 1, y, y) + One(x + 1, y, y), v = One(x, y - 1, y) + One(x, y + 1, y);
            int d = One(x - 1, y - 1, y) + One(x + 1, y - 1, y) + One(x - 1, y + 1, y) + One(x + 1, y + 1, y);
            if (kind == 3)
            {
                var hv = h + v;
                if (d >= 3) return 8;
                if (d == 2) return hv >= 1 ? 7 : 6;
                if (d == 1) return hv >= 2 ? 5 : hv == 1 ? 4 : 3;
                return hv >= 2 ? 2 : hv;
            }
            if (kind == 1) (h, v) = (v, h);
            if (h == 2) return 8;
            if (h == 1) return v >= 1 ? 7 : d >= 1 ? 6 : 5;
            if (v == 2) return 4;
            if (v == 1) return 3;
            return d >= 2 ? 2 : d;
        }

        private int Signed(int x, int y, int row) => Seen(x, y, row) ? (_neg[y * width + x] ? -1 : 1) : 0;

        private void Sign(int x, int y)
        {
            var i = y * width + x;
            if (_isRaw) { _raw.Put(_neg[i] ? 1 : 0); return; }
            int h = Math.Clamp(Signed(x - 1, y, y) + Signed(x + 1, y, y), -1, 1), v = Math.Clamp(Signed(x, y - 1, y) + Signed(x, y + 1, y), -1, 1);
            var (context, flip) = (h, v) switch
            {
                (1, 1) => (13, 0), (1, 0) => (12, 0), (1, -1) => (11, 0),
                (0, 1) => (10, 0), (0, 0) => (9, 0), (0, -1) => (10, 1),
                (-1, 1) => (11, 1), (-1, 0) => (12, 1), _ => (13, 1),
            };
            _mq.Encode((_neg[i] ? 1 : 0) ^ flip, context, _states);
        }

        private void Became(int x, int y)
        {
            Sign(x, y);
            _sig[y * width + x] = true;
        }

        private void Significance()
        {
            for (var y0 = 0; y0 < height; y0 += 4)
                for (var x = 0; x < width; x++)
                    for (var y = y0; y < Math.Min(y0 + 4, height); y++)
                    {
                        var i = y * width + x;
                        var context = Zero(x, y);
                        if (_sig[i] || context == 0) continue;
                        _visit[i] = true;
                        Code(BitAt(i), context);
                        if (BitAt(i) == 1) Became(x, y);
                    }
        }

        private void Refinement()
        {
            for (var y0 = 0; y0 < height; y0 += 4)
                for (var x = 0; x < width; x++)
                    for (var y = y0; y < Math.Min(y0 + 4, height); y++)
                    {
                        var i = y * width + x;
                        if (!_sig[i] || _visit[i]) continue;
                        var any = false;
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++) any |= (dx != 0 || dy != 0) && Seen(x + dx, y + dy, y);
                        Code(BitAt(i), _refined[i] ? 16 : any ? 15 : 14);
                        _refined[i] = true;
                    }
        }

        private void Cleanup()
        {
            for (var y0 = 0; y0 < height; y0 += 4)
                for (var x = 0; x < width; x++)
                {
                    var y = y0;
                    var end = Math.Min(y0 + 4, height);
                    var run = end - y0 == 4;
                    for (var k = y0; k < end && run; k++) run = !_sig[k * width + x] && !_visit[k * width + x] && Zero(x, k) == 0;
                    if (run)
                    {
                        var first = -1;
                        for (var k = 0; k < 4 && first < 0; k++) if (BitAt((y0 + k) * width + x) == 1) first = k;
                        Code(first < 0 ? 0 : 1, 17);
                        if (first < 0) continue;
                        Code(first >> 1, 18);
                        Code(first & 1, 18);
                        Became(x, y0 + first);
                        y = y0 + first + 1;
                    }
                    for (; y < end; y++)
                    {
                        var i = y * width + x;
                        if (!_sig[i] && !_visit[i])
                        {
                            Code(BitAt(i), Zero(x, y));
                            if (BitAt(i) == 1) Became(x, y);
                        }
                    }
                    for (var k = y0; k < end; k++) _visit[k * width + x] = false;
                }
            if ((style & 0x20) != 0)
                foreach (var bit in new[] { 1, 0, 1, 0 }) Code(bit, 18);
        }
    }

    /// <summary>The MQ coder (C.2), software conventions, with the byte before the first kept as a dummy.</summary>
    private sealed class MqEncoder
    {
        private static ReadOnlySpan<ushort> Qe => [0x5601, 0x3401, 0x1801, 0x0AC1, 0x0521, 0x0221, 0x5601, 0x5401, 0x4801, 0x3801, 0x3001, 0x2401,
            0x1C01, 0x1601, 0x5601, 0x5401, 0x5101, 0x4801, 0x3801, 0x3401, 0x3001, 0x2801, 0x2401, 0x2201, 0x1C01, 0x1801, 0x1601, 0x1401, 0x1201,
            0x1101, 0x0AC1, 0x09C1, 0x08A1, 0x0521, 0x0441, 0x02A1, 0x0221, 0x0141, 0x0111, 0x0085, 0x0049, 0x0025, 0x0015, 0x0009, 0x0005, 0x0001, 0x5601];
        private static ReadOnlySpan<byte> Nmps => [1, 2, 3, 4, 5, 38, 7, 8, 9, 10, 11, 12, 13, 29, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28,
            29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 45, 46];
        private static ReadOnlySpan<byte> Nlps => [1, 6, 9, 12, 29, 33, 6, 14, 14, 14, 17, 18, 20, 21, 14, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 23, 24,
            25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 46];

        private readonly List<byte> _out = new() { 0 };
        private uint _c;
        private int _a = 0x8000, _ct = 12;

        public void Encode(int bit, int cx, byte[] states)
        {
            int index = states[cx] >> 1, mps = states[cx] & 1, qe = Qe[index];
            _a -= qe;
            if (bit == mps)
            {
                if ((_a & 0x8000) != 0)
                {
                    _c += (uint)qe;
                    return;
                }
                if (_a < qe) _a = qe;
                else _c += (uint)qe;
                index = Nmps[index];
            }
            else
            {
                if (_a < qe) _c += (uint)qe;
                else _a = qe;
                if (index is 0 or 6 or 14) mps = 1 - mps;   // the states whose LPS switches the MPS
                index = Nlps[index];
            }
            do
            {
                _a <<= 1;
                _c <<= 1;
                if (--_ct == 0) ByteOut();
            }
            while ((_a & 0x8000) == 0);
            states[cx] = (byte)(index << 1 | mps);
        }

        private void ByteOut()
        {
            if (_out[^1] == 0xFF) Emit(20);
            else if (_c < 0x8000000) Emit(19);
            else
            {
                _out[^1]++;
                if (_out[^1] == 0xFF)
                {
                    _c &= 0x7FFFFFF;
                    Emit(20);
                }
                else Emit(19);
            }
        }

        private void Emit(int shift)
        {
            _out.Add((byte)(_c >> shift));
            _c &= (1u << shift) - 1;
            _ct = shift == 20 ? 7 : 8;
        }

        public byte[] Finish()
        {
            var temp = _c + (uint)_a;
            _c |= 0xFFFF;
            if (_c >= temp) _c -= 0x8000;
            _c <<= _ct;
            ByteOut();
            _c <<= _ct;
            ByteOut();
            if (_out[^1] == 0xFF) _out.RemoveAt(_out.Count - 1);
            return _out.Skip(1).ToArray();
        }
    }

    /// <summary>Raw (bypass) bits, with a stuffed zero bit after each 0xFF byte; the last byte is padded with zeros.</summary>
    private sealed class RawEncoder
    {
        private readonly List<byte> _out = new();
        private int _current, _count;
        private bool _afterFF;

        public void Put(int bit)
        {
            _current = _current << 1 | bit;
            if (++_count < (_afterFF ? 7 : 8)) return;
            _out.Add((byte)_current);
            _afterFF = _current == 0xFF;
            (_current, _count) = (0, 0);
        }

        public byte[] Finish()
        {
            while (_count != 0) Put(0);
            return _out.ToArray();
        }
    }
}
