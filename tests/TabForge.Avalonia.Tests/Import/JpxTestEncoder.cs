using System;
using System.Collections.Generic;
using System.Linq;

namespace TabForge.Avalonia.Tests;

// Owns: a minimal JPEG 2000 encoder for the decoder's round-trip tests: 8-bit components (one, or three with RCT/ICT or subsampled
//   chroma), 5/3 or 9/7 forward wavelet, scalar quantisation, EBCOT with the MQ coder and every code-block style, tag trees, packet
//   headers, the five progression orders, precincts, tiles, tile-parts, SOP/EPH and the JP2 wrapper. Written from the standard,
//   independently of JpxDecoder (contexts from h/v/d counts, packet order by sorting precinct corners).
// Does not own: the checks (JpxDecoderTests).
// Tests: JpxDecoderTests.
internal sealed partial class JpxTestEncoder
{
    internal sealed record Options
    {
        public bool Reversible { get; init; } = true;
        public int Levels { get; init; } = 3;
        public int Layers { get; init; } = 1;
        public int BlockSize { get; init; } = 4;   // exponent: 16 x 16
        public int Precinct { get; init; } = 15;   // exponent, every resolution
        public int BlockStyle { get; init; }
        public int Progression { get; init; }
        public int X0 { get; init; }
        public int Y0 { get; init; }
        public int TileWidth { get; init; }   // 0: one tile
        public int TileHeight { get; init; }
        public int TileX0 { get; init; }
        public int TileY0 { get; init; }
        public bool Mct { get; init; }
        public int Subsample { get; init; } = 1;   // of components 1 and 2
        public int QuantStyle { get; init; } = 2;   // irreversible only: 1 derived, 2 expounded
        public bool Markers { get; init; }   // SOP, EPH, COC, QCC and a comment
        public bool TileParts { get; init; }   // each tile in two tile-parts
        public bool Jp2 { get; init; }
    }

    private sealed class Block
    {
        public int X0, Y0, X1, Y1, ZeroPlanes, Passes, LengthBits = 3, FirstLayer = int.MaxValue / 2;
        public int[] Q = [];
        public readonly List<(int FirstPass, int Passes, byte[] Bytes)> Segments = new();
        public readonly Dictionary<int, int> Used = new();   // bytes of each segment already sent
    }

    private sealed class PrecinctBand
    {
        public int Wide, High;
        public Block[] Blocks = [];
        public TagTree? Inclusion, Zero;
    }

    private const double Alpha = -1.586134342059924, Beta = -0.052980118572961, Gamma = 0.882911075530934, Delta = 0.443506852043971;
    private const double K = 1.230174104914001;
    private const int Guard = 2;

    private readonly Options _o;
    private readonly int _width, _height, _count;
    private readonly byte[][] _components;

    private JpxTestEncoder(int width, int height, byte[][] components, Options o) => (_width, _height, _components, _o, _count) = (width, height, components, o, components.Length);

    /// <summary>A codestream (or JP2 file) of the components, each row-major on its own grid (components 1 and 2 subsampled by Options.Subsample).</summary>
    public static byte[] Encode(int width, int height, byte[][] components, Options o) => new JpxTestEncoder(width, height, components, o).Write();

    private int Dx(int c) => c == 0 ? 1 : _o.Subsample;

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

    private byte[] Write()
    {
        int x1 = _o.X0 + _width, y1 = _o.Y0 + _height;
        int tw = _o.TileWidth > 0 ? _o.TileWidth : x1, th = _o.TileHeight > 0 ? _o.TileHeight : y1;
        int tilesX = CeilDiv(x1 - _o.TileX0, tw), tilesY = CeilDiv(y1 - _o.TileY0, th);
        var w = new Writer();
        w.U16(0xFF4F);
        w.U16(0xFF51); w.U16(38 + 3 * _count); w.U16(0);
        foreach (var v in new[] { x1, y1, _o.X0, _o.Y0, tw, th, _o.TileX0, _o.TileY0 }) w.U32((uint)v);
        w.U16(_count);
        for (var c = 0; c < _count; c++) { w.U8(7); w.U8(Dx(c)); w.U8(Dx(c)); }
        var custom = _o.Precinct != 15;
        w.U16(0xFF52); w.U16(12 + (custom ? _o.Levels + 1 : 0));
        w.U8((custom ? 1 : 0) | (_o.Markers ? 6 : 0)); w.U8(_o.Progression); w.U16(_o.Layers); w.U8(_o.Mct ? 1 : 0);
        Style(w, custom);
        w.U16(0xFF5C);
        Quant(w, 0);
        if (_o.Markers)
        {
            for (var c = 0; c < _count; c++)
            {
                w.U16(0xFF53); w.U16(9 + (custom ? _o.Levels + 1 : 0)); w.U8(c); w.U8(custom ? 1 : 0);
                Style(w, custom);
                w.U16(0xFF5D);
                Quant(w, 1);
            }
            w.U16(0xFF64); w.U16(2 + 2 + 4); w.U16(1); w.Bytes("test"u8.ToArray());
        }
        for (var t = 0; t < tilesX * tilesY; t++)
        {
            int p = t % tilesX, q = t / tilesX;
            int tx0 = Math.Max(_o.TileX0 + p * tw, _o.X0), tx1 = Math.Min(_o.TileX0 + (p + 1) * tw, x1);
            int ty0 = Math.Max(_o.TileY0 + q * th, _o.Y0), ty1 = Math.Min(_o.TileY0 + (q + 1) * th, y1);
            var packets = Tile(tx0, ty0, tx1, ty1);
            var parts = _o.TileParts && packets.Count > 1 ? new[] { packets.Take(packets.Count / 2), packets.Skip(packets.Count / 2) } : new[] { packets.AsEnumerable() };
            for (var part = 0; part < parts.Length; part++)
            {
                var body = parts[part].SelectMany(b => b).ToArray();
                w.U16(0xFF90); w.U16(10); w.U16(t); w.U32((uint)(12 + 2 + body.Length)); w.U8(part); w.U8(parts.Length);
                w.U16(0xFF93);
                w.Bytes(body);
            }
        }
        w.U16(0xFFD9);
        return _o.Jp2 ? Jp2(w.ToArray()) : w.ToArray();
    }

    private void Style(Writer w, bool custom)
    {
        w.U8(_o.Levels); w.U8(_o.BlockSize - 2); w.U8(_o.BlockSize - 2); w.U8(_o.BlockStyle); w.U8(_o.Reversible ? 1 : 0);
        if (custom)
            for (var r = 0; r <= _o.Levels; r++) w.U8(_o.Precinct | _o.Precinct << 4);
    }

    /// <summary>QCD (or QCC with a component index byte when <paramref name="qcc"/> is 1), from the length field on.</summary>
    private void Quant(Writer w, int qcc)
    {
        var bands = 3 * _o.Levels + 1;
        var style = _o.Reversible ? 0 : _o.QuantStyle;
        var count = style == 0 ? bands : style == 1 ? 2 : 2 * bands;
        w.U16(3 + qcc + count);
        if (qcc == 1) w.U8(0);
        w.U8(Guard << 5 | style);
        for (var b = 0; b < (style == 1 ? 1 : bands); b++)
        {
            var (exponent, _) = Step(b == 0 ? 0 : (b - 1) / 3 + 1, b == 0 ? 0 : (b - 1) % 3 + 1, 0);
            if (style == 0) w.U8(exponent << 3);
            else w.U16(exponent << 11);
        }
    }

    /// <summary>The exponent and step of a band (kind 0 LL, 1 HL, 2 LH, 3 HH) of resolution r; one bit more with RCT (its chroma needs it).</summary>
    private (int Exponent, double Step) Step(int r, int kind, int c)
    {
        var gain = kind == 0 ? 0 : kind == 3 ? 2 : 1;
        if (_o.Reversible) return (8 + gain + (_o.Mct ? 1 : 0), 1);
        var exponent = 9;
        if (_o.QuantStyle == 1) exponent -= r == 0 ? 0 : r - 1;
        else exponent += gain;
        return (exponent, Math.Pow(2, 8 + gain - exponent));
    }

    private static byte[] Jp2(byte[] codestream)
    {
        var w = new Writer();
        w.U32(12); w.U32(0x6A502020); w.U32(0x0D0A870A);
        w.U32(20); w.Bytes("ftypjp2 "u8.ToArray()); w.U32(0); w.Bytes("jp2 "u8.ToArray());
        w.U32(8 + 22 + 15); w.Bytes("jp2h"u8.ToArray());
        w.U32(22); w.Bytes("ihdr"u8.ToArray()); w.U32(0); w.U32(0); w.U16(1); w.U8(7); w.U8(7); w.U8(0); w.U8(0);
        w.U32(15); w.Bytes("colr"u8.ToArray()); w.U8(1); w.U8(0); w.U8(0); w.U32(16);
        w.U32((uint)(8 + codestream.Length)); w.Bytes("jp2c"u8.ToArray()); w.Bytes(codestream);
        return w.ToArray();
    }

    // ---- one tile: samples, colour transform, wavelet, code-blocks, packets ----

    private sealed class Resolution
    {
        public int X0, Y0, X1, Y1, Wide, High, PrecinctExp, BlockW, BlockH;
        public (int Kind, int X0, int Y0, int X1, int Y1, int OffX, int OffY)[] Bands = [];
        public PrecinctBand[][] Precincts = [];
    }

    /// <summary>The tile's packets in progression order.</summary>
    private List<byte[]> Tile(int tx0, int ty0, int tx1, int ty1)
    {
        var resolutions = new Resolution[_count][];
        var planes = new double[_count][];
        var bounds = new (int X0, int Y0, int X1, int Y1)[_count];
        for (var c = 0; c < _count; c++)
        {
            var d = Dx(c);
            bounds[c] = (CeilDiv(tx0, d), CeilDiv(ty0, d), CeilDiv(tx1, d), CeilDiv(ty1, d));
            int cw = bounds[c].X1 - bounds[c].X0, gridX0 = CeilDiv(_o.X0, d), gridY0 = CeilDiv(_o.Y0, d), gridW = CeilDiv(_o.X0 + _width, d) - gridX0;
            planes[c] = new double[cw * (bounds[c].Y1 - bounds[c].Y0)];
            for (var y = bounds[c].Y0; y < bounds[c].Y1; y++)
                for (var x = bounds[c].X0; x < bounds[c].X1; x++)
                    planes[c][(y - bounds[c].Y0) * cw + x - bounds[c].X0] = _components[c][(y - gridY0) * gridW + x - gridX0] - 128;
        }
        if (_o.Mct) ColourTransform(planes);
        for (var c = 0; c < _count; c++)
        {
            resolutions[c] = Geometry(bounds[c]);
            Forward(planes[c], resolutions[c]);
            Blocks(planes[c], resolutions[c], c);
        }
        var order = new List<(int L, int R, int C, int K, long Y, long X)>();
        for (var c = 0; c < _count; c++)
            for (var r = 0; r <= _o.Levels; r++)
            {
                var res = resolutions[c][r];
                var level = _o.Levels - r;
                for (var k = 0; k < res.Precincts.Length; k++)
                {
                    long px = ((long)(res.X0 >> res.PrecinctExp) + k % res.Wide) << res.PrecinctExp, py = ((long)(res.Y0 >> res.PrecinctExp) + k / res.Wide) << res.PrecinctExp;
                    long x = Math.Max(tx0, (px << level) * Dx(c)), y = Math.Max(ty0, (py << level) * Dx(c));
                    for (var l = 0; l < _o.Layers; l++) order.Add((l, r, c, k, y, x));
                }
            }
        var sorted = _o.Progression switch
        {
            0 => order.OrderBy(p => p.L).ThenBy(p => p.R).ThenBy(p => p.C).ThenBy(p => p.K),
            1 => order.OrderBy(p => p.R).ThenBy(p => p.L).ThenBy(p => p.C).ThenBy(p => p.K),
            2 => order.OrderBy(p => p.R).ThenBy(p => p.Y).ThenBy(p => p.X).ThenBy(p => p.C).ThenBy(p => p.L),
            3 => order.OrderBy(p => p.Y).ThenBy(p => p.X).ThenBy(p => p.C).ThenBy(p => p.R).ThenBy(p => p.L),
            _ => order.OrderBy(p => p.C).ThenBy(p => p.Y).ThenBy(p => p.X).ThenBy(p => p.R).ThenBy(p => p.L),
        };
        var packets = new List<byte[]>();
        foreach (var p in sorted) packets.Add(Packet(resolutions[p.C][p.R].Precincts[p.K], p.L, packets.Count));
        return packets;
    }

    /// <summary>RCT for the 5/3 filter, ICT for 9/7, on the level-shifted samples.</summary>
    private void ColourTransform(double[][] p)
    {
        for (var i = 0; i < p[0].Length; i++)
        {
            double r = p[0][i], g = p[1][i], b = p[2][i];
            (p[0][i], p[1][i], p[2][i]) = _o.Reversible
                ? (Math.Floor((r + 2 * g + b) / 4), b - g, r - g)
                : (0.299 * r + 0.587 * g + 0.114 * b, -0.16875 * r - 0.33126 * g + 0.5 * b, 0.5 * r - 0.41869 * g - 0.08131 * b);
        }
    }

    private Resolution[] Geometry((int X0, int Y0, int X1, int Y1) b)
    {
        var res = new Resolution[_o.Levels + 1];
        for (var r = 0; r <= _o.Levels; r++)
        {
            var level = _o.Levels - r;
            int Shift(int v) => (int)(((long)v + (1L << level) - 1) >> level);
            var e = _o.Precinct;
            var cur = res[r] = new Resolution { X0 = Shift(b.X0), Y0 = Shift(b.Y0), X1 = Shift(b.X1), Y1 = Shift(b.Y1), PrecinctExp = e };
            cur.BlockW = cur.BlockH = Math.Min(_o.BlockSize, r == 0 ? e : e - 1);
            if (cur.X1 > cur.X0 && cur.Y1 > cur.Y0)
            {
                cur.Wide = ((cur.X1 - 1) >> e) - (cur.X0 >> e) + 1;
                cur.High = ((cur.Y1 - 1) >> e) - (cur.Y0 >> e) + 1;
            }
            if (r == 0) cur.Bands = [(0, cur.X0, cur.Y0, cur.X1, cur.Y1, 0, 0)];
            else
            {
                var below = res[r - 1];
                int lw = below.X1 - below.X0, lh = below.Y1 - below.Y0;
                cur.Bands =
                [
                    (1, cur.X0 >> 1, (cur.Y0 + 1) >> 1, cur.X1 >> 1, (cur.Y1 + 1) >> 1, lw, 0),
                    (2, (cur.X0 + 1) >> 1, cur.Y0 >> 1, (cur.X1 + 1) >> 1, cur.Y1 >> 1, 0, lh),
                    (3, cur.X0 >> 1, cur.Y0 >> 1, cur.X1 >> 1, cur.Y1 >> 1, lw, lh),
                ];
            }
        }
        return res;
    }

    // ---- forward wavelet (F.4), Mallat layout, columns then rows ----

    private void Forward(double[] plane, Resolution[] res)
    {
        var top = res[^1];
        int stride = top.X1 - top.X0;
        var buffer = new double[Math.Max(stride, top.Y1 - top.Y0) + 16];
        for (var r = _o.Levels; r >= 1; r--)
        {
            var cur = res[r];
            int w = cur.X1 - cur.X0, h = cur.Y1 - cur.Y0;
            for (var x = 0; x < w; x++) Line(plane, x, stride, h, cur.Y0, buffer);
            for (var y = 0; y < h; y++) Line(plane, y * stride, 1, w, cur.X0, buffer);
        }
    }

    private void Line(double[] p, int start, int step, int n, int i0, double[] buf)
    {
        if (n <= 0) return;
        if (n == 1)
        {
            if ((i0 & 1) != 0) p[start] *= 2;
            return;
        }
        var o = 4 + (i0 & 1);
        for (var j = 0; j < n; j++) buf[o + j] = p[start + j * step];
        int period = 2 * (n - 1), length = o + n + 5;
        for (var j = 0; j < length; j++)
            if (j < o || j >= o + n)
            {
                var t = ((j - o) % period + period) % period;
                buf[j] = buf[o + (t >= n ? period - t : t)];
            }
        if (_o.Reversible)
        {
            for (var j = o - 1; j <= o + n; j++) if ((j & 1) == 1) buf[j] -= Math.Floor((buf[j - 1] + buf[j + 1]) / 2);
            for (var j = o; j < o + n; j++) if ((j & 1) == 0) buf[j] += Math.Floor((buf[j - 1] + buf[j + 1] + 2) / 4);
        }
        else
        {
            Lift(buf, o - 3, o + n + 2, 1, Alpha);
            Lift(buf, o - 2, o + n + 1, 0, Beta);
            Lift(buf, o - 1, o + n, 1, Gamma);
            Lift(buf, o, o + n - 1, 0, Delta);
            for (var j = o; j < o + n; j++) buf[j] *= (j & 1) == 1 ? K : 1 / K;
        }
        int lowCount = (i0 + n + 1) / 2 - (i0 + 1) / 2, lowStart = (i0 + 1) >> 1, highStart = i0 >> 1;
        for (var j = 0; j < n; j++)
        {
            var k = i0 + j;
            p[start + ((k & 1) == 0 ? (k >> 1) - lowStart : lowCount + (k >> 1) - highStart) * step] = buf[o + j];
        }
    }

    private static void Lift(double[] buf, int from, int to, int parity, double factor)
    {
        for (var j = from; j <= to; j++)
            if ((j & 1) == parity) buf[j] += factor * (buf[j - 1] + buf[j + 1]);
    }

    // ---- code-blocks: quantisation and tier-1 ----

    private void Blocks(double[] plane, Resolution[] res, int c)
    {
        var top = res[^1];
        var stride = top.X1 - top.X0;
        for (var r = 0; r <= _o.Levels; r++)
        {
            var cur = res[r];
            cur.Precincts = new PrecinctBand[cur.Wide * cur.High][];
            var e = r == 0 ? cur.PrecinctExp : cur.PrecinctExp - 1;
            for (var k = 0; k < cur.Precincts.Length; k++)
            {
                int px = (cur.X0 >> cur.PrecinctExp) + k % cur.Wide, py = (cur.Y0 >> cur.PrecinctExp) + k / cur.Wide;
                var bands = cur.Precincts[k] = new PrecinctBand[cur.Bands.Length];
                for (var b = 0; b < bands.Length; b++)
                {
                    var band = cur.Bands[b];
                    var (exponent, stepSize) = Step(r, band.Kind, c);
                    var planes = Guard + exponent - 1;
                    int ix0 = Math.Max(px << e, band.X0), iy0 = Math.Max(py << e, band.Y0), ix1 = Math.Min((px + 1) << e, band.X1), iy1 = Math.Min((py + 1) << e, band.Y1);
                    var pb = bands[b] = new PrecinctBand();
                    if (ix1 <= ix0 || iy1 <= iy0) continue;
                    int bx0 = ix0 >> cur.BlockW, by0 = iy0 >> cur.BlockH;
                    pb.Wide = ((ix1 - 1) >> cur.BlockW) - bx0 + 1;
                    pb.High = ((iy1 - 1) >> cur.BlockH) - by0 + 1;
                    pb.Blocks = new Block[pb.Wide * pb.High];
                    for (var j = 0; j < pb.High; j++)
                        for (var i = 0; i < pb.Wide; i++)
                        {
                            var block = pb.Blocks[j * pb.Wide + i] = new Block
                            {
                                X0 = Math.Max((bx0 + i) << cur.BlockW, ix0), Y0 = Math.Max((by0 + j) << cur.BlockH, iy0),
                                X1 = Math.Min((bx0 + i + 1) << cur.BlockW, ix1), Y1 = Math.Min((by0 + j + 1) << cur.BlockH, iy1),
                            };
                            int bw = block.X1 - block.X0, bh = block.Y1 - block.Y0;
                            block.Q = new int[bw * bh];
                            for (var y = 0; y < bh; y++)
                                for (var x = 0; x < bw; x++)
                                {
                                    var v = plane[(band.OffY + block.Y0 - band.Y0 + y) * stride + band.OffX + block.X0 - band.X0 + x];
                                    block.Q[y * bw + x] = Math.Sign(v) * (int)Math.Floor(Math.Abs(v) / stepSize);
                                }
                            new BlockCoder(block, bw, bh, band.Kind, planes, _o.BlockStyle).Run();
                            if (block.Passes > 0)
                                for (var l = 0; l < _o.Layers; l++)
                                    if (Share(block, l).Passes > 0) { block.FirstLayer = l; break; }
                        }
                    pb.Inclusion = new TagTree(pb.Wide, pb.High, pb.Blocks.Select(x => x.FirstLayer).ToArray());
                    pb.Zero = new TagTree(pb.Wide, pb.High, pb.Blocks.Select(x => x.ZeroPlanes).ToArray());
                }
            }
        }
    }

    /// <summary>The passes of a block sent in layer <paramref name="l"/>: [P*l/L, P*(l+1)/L).</summary>
    private (int First, int Passes) Share(Block b, int l)
    {
        int first = b.Passes * l / _o.Layers, end = b.Passes * (l + 1) / _o.Layers;
        return (first, end - first);
    }

    // ---- tier-2: packet headers ----

    private byte[] Packet(PrecinctBand[] precinct, int layer, int index)
    {
        var header = new BitWriter();
        var body = new List<byte>();
        var any = precinct.Any(pb => pb.Blocks.Any(b => Share(b, layer).Passes > 0));
        header.Put(any ? 1 : 0);
        if (any)
            foreach (var pb in precinct)
                for (var i = 0; i < pb.Blocks.Length; i++)
                {
                    var b = pb.Blocks[i];
                    var (first, passes) = Share(b, layer);
                    if (b.FirstLayer >= layer)
                    {
                        pb.Inclusion!.Encode(header, i % pb.Wide, i / pb.Wide, layer + 1);
                        if (b.FirstLayer != layer) continue;
                        pb.Zero!.Encode(header, i % pb.Wide, i / pb.Wide, int.MaxValue);
                    }
                    else
                    {
                        header.Put(passes > 0 ? 1 : 0);
                        if (passes == 0) continue;
                    }
                    PassCount(header, passes);
                    var pieces = new List<(int Passes, byte[] Bytes)>();
                    foreach (var seg in b.Segments)
                    {
                        int from = Math.Max(first, seg.FirstPass), to = Math.Min(first + passes, seg.FirstPass + seg.Passes);
                        if (to <= from) continue;
                        var used = b.Used.GetValueOrDefault(seg.FirstPass);
                        var left = seg.Bytes.Length - used;
                        var take = to == seg.FirstPass + seg.Passes ? left : left * (to - from) / (seg.FirstPass + seg.Passes - from);
                        pieces.Add((to - from, seg.Bytes.Skip(used).Take(take).ToArray()));
                        b.Used[seg.FirstPass] = used + take;
                    }
                    var need = pieces.Max(p => Bits(p.Bytes.Length) - Log2(p.Passes));
                    while (b.LengthBits < need) { header.Put(1); b.LengthBits++; }
                    header.Put(0);
                    foreach (var (n, bytes) in pieces)
                    {
                        header.Put(bytes.Length, b.LengthBits + Log2(n));
                        body.AddRange(bytes);
                    }
                }
        var packet = new List<byte>();
        if (_o.Markers) packet.AddRange(new byte[] { 0xFF, 0x91, 0, 4, (byte)(index >> 8), (byte)index });
        packet.AddRange(header.Finish());
        if (_o.Markers) packet.AddRange(new byte[] { 0xFF, 0x92 });
        packet.AddRange(body);
        return packet.ToArray();
    }

    private static void PassCount(BitWriter w, int n)
    {
        if (n == 1) w.Put(0, 1);
        else if (n == 2) w.Put(0b10, 2);
        else if (n <= 5) w.Put(0b1100 | (n - 3), 4);
        else if (n <= 36) w.Put(0b1111 << 5 | (n - 6), 9);
        else w.Put(0x1FF << 7 | (n - 37), 16);
    }

    private static int Log2(int n) => 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)n);

    private static int Bits(int length) => length == 0 ? 0 : Log2(length) + 1;

    /// <summary>The pass after the last one of the codeword segment that starts at pass <paramref name="first"/>.</summary>
    internal static int SegmentEnd(int first, int style)
    {
        if ((style & 4) != 0) return first + 1;
        if ((style & 1) == 0) return int.MaxValue;
        if (first < 10) return 10;
        var type = (first - 10) % 3;   // 0 significance, 1 refinement (raw), 2 cleanup (MQ)
        return type == 2 ? first + 1 : first + (2 - type);
    }

    private sealed class Writer
    {
        private readonly List<byte> _bytes = new();
        public void U8(int v) => _bytes.Add((byte)v);
        public void U16(int v) { U8(v >> 8); U8(v); }
        public void U32(uint v) { U16((int)(v >> 16)); U16((int)(v & 0xFFFF)); }
        public void Bytes(byte[] b) => _bytes.AddRange(b);
        public byte[] ToArray() => _bytes.ToArray();
    }

    /// <summary>Packet-header bits with a stuffed zero bit after each 0xFF byte.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = new();
        private int _current, _count;
        private bool _afterFF;

        public void Put(int bit)
        {
            _current = _current << 1 | bit;
            if (++_count < (_afterFF ? 7 : 8)) return;
            _bytes.Add((byte)_current);
            _afterFF = _current == 0xFF;
            (_current, _count) = (0, 0);
        }

        public void Put(int value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--) Put((value >> i) & 1);
        }

        public byte[] Finish()
        {
            while (_count != 0) Put(0);
            if (_afterFF) _bytes.Add(0);
            return _bytes.ToArray();
        }
    }

    /// <summary>A tag tree (B.10.2) encoded incrementally: each node keeps the lower bound already sent and whether its value was sent.</summary>
    private sealed class TagTree
    {
        private readonly List<int[]> _value = new(), _low = new();
        private readonly List<bool[]> _known = new();
        private readonly List<int> _wide = new();

        public TagTree(int wide, int high, int[] leaves)
        {
            var values = leaves;
            while (true)
            {
                _value.Add(values); _low.Add(new int[values.Length]); _known.Add(new bool[values.Length]); _wide.Add(wide);
                if (wide <= 1 && high <= 1) break;
                int pw = (wide + 1) / 2, ph = (high + 1) / 2;
                var parent = Enumerable.Repeat(int.MaxValue, pw * ph).ToArray();
                for (var y = 0; y < high; y++)
                    for (var x = 0; x < wide; x++) parent[y / 2 * pw + x / 2] = Math.Min(parent[y / 2 * pw + x / 2], values[y * wide + x]);
                (values, wide, high) = (parent, pw, ph);
            }
        }

        public void Encode(BitWriter w, int x, int y, int threshold)
        {
            var low = 0;
            for (var level = _value.Count - 1; level >= 0; level--)
            {
                var i = (y >> level) * _wide[level] + (x >> level);
                if (low > _low[level][i]) _low[level][i] = low;
                else low = _low[level][i];
                while (low < threshold)
                {
                    if (low >= _value[level][i])
                    {
                        if (!_known[level][i]) { w.Put(1); _known[level][i] = true; }
                        break;
                    }
                    w.Put(0);
                    low++;
                }
                _low[level][i] = low;
            }
        }
    }
}
