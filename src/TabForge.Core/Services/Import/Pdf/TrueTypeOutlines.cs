namespace TabForge.Services.Import;

// Owns: the glyph outlines of an embedded TrueType font program (a PDF's FontFile2): the table directory, head, loca, glyf (simple and
//   composite glyphs, quadratic curves flattened) and the cmap subtables that map a character code to a glyph, all bounded.
// Does not own: choosing the font program or mapping a PDF character code to a glyph (PdfFontProgram), or painting (VectorPainter).
// Tests: VectorPainterTests.
/// <summary>A TrueType font program read for its outlines: each glyph as closed contours of (x, y) pairs in em units.</summary>
internal sealed class TrueTypeOutlines
{
    private const int MaxPoints = 4_000, MaxParts = 256, MaxDepth = 4, CurveSteps = 4;
    private readonly byte[] _data;
    private readonly int _glyf, _glyfEnd, _loca, _cmap, _cmapEnd;
    private readonly bool _longLoca;
    private readonly double _unitsPerEm;
    public int GlyphCount { get; }

    private TrueTypeOutlines(byte[] data)
    {
        _data = data;
        var tables = new Dictionary<string, (int Offset, int Length)>();
        var count = U16(4);
        for (var i = 0; i < Math.Min(count, 64); i++)
        {
            var at = 12 + 16 * i;
            var tag = System.Text.Encoding.ASCII.GetString(data, at, 4);
            int offset = (int)U32(at + 8), length = (int)U32(at + 12);
            if (offset >= 0 && length >= 0 && (long)offset + length <= data.Length) tables[tag] = (offset, length);
        }
        if (!tables.TryGetValue("head", out var head) || !tables.TryGetValue("loca", out var loca) || !tables.TryGetValue("glyf", out var glyf))
            throw new InvalidDataException("TrueType without head, loca or glyf");
        _unitsPerEm = Math.Max(16, U16(head.Offset + 18));
        _longLoca = U16(head.Offset + 50) == 1;
        (_loca, _glyf, _glyfEnd) = (loca.Offset, glyf.Offset, glyf.Offset + glyf.Length);
        GlyphCount = Math.Max(0, loca.Length / (_longLoca ? 4 : 2) - 1);
        if (tables.TryGetValue("cmap", out var cmap)) (_cmap, _cmapEnd) = (cmap.Offset, cmap.Offset + cmap.Length);
    }

    /// <summary>The program in <paramref name="data"/>, or null when it is not a readable TrueType font.</summary>
    public static TrueTypeOutlines? Read(byte[] data)
    {
        if (data.Length < 12 || !(data[0] == 0 && data[1] == 1 || data[0] == (byte)'t' && data[1] == (byte)'r')) return null;
        try { return new TrueTypeOutlines(data); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF TrueType font: " + ex.Message);
            return null;
        }
    }

    private int U16(int at) => _data[at] << 8 | _data[at + 1];
    private short S16(int at) => (short)(_data[at] << 8 | _data[at + 1]);
    private uint U32(int at) => (uint)(_data[at] << 24 | _data[at + 1] << 16 | _data[at + 2] << 8 | _data[at + 3]);

    /// <summary>The glyph a single-byte code (or a Unicode value) maps to through the font's cmap: the symbol subtable (tried at code and
    /// 0xF000 + code), then Unicode, then Macintosh Roman; 0 when none maps it.</summary>
    public int GlyphOfCode(int code)
    {
        if (_cmap == 0) return 0;
        try
        {
            var count = U16(_cmap + 2);
            var best = 0;
            foreach (var wanted in new[] { (3, 0), (3, 1), (1, 0) })
            {
                for (var i = 0; i < Math.Min(count, 32) && best == 0; i++)
                {
                    var rec = _cmap + 4 + 8 * i;
                    if ((U16(rec), U16(rec + 2)) != wanted) continue;
                    var table = _cmap + (int)U32(rec + 4);
                    if (table < _cmap || table + 6 > _cmapEnd) continue;
                    best = Lookup(table, code);
                    if (best == 0 && wanted.Item2 == 0) best = Lookup(table, 0xF000 + code);
                }
                if (best != 0) return best;
            }
            return 0;
        }
        catch (IndexOutOfRangeException ex)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF TrueType cmap: " + ex.Message);
            return 0;
        }
    }

    private int Lookup(int table, int code)
    {
        switch (U16(table))
        {
            case 0: return code is >= 0 and < 256 ? _data[table + 6 + code] : 0;
            case 6:
                {
                    int first = U16(table + 6), entries = U16(table + 8);
                    return code >= first && code < first + entries ? U16(table + 10 + 2 * (code - first)) : 0;
                }
            case 4:
                {
                    var segments = U16(table + 6) / 2;
                    int ends = table + 14, starts = ends + 2 * segments + 2, deltas = starts + 2 * segments, ranges = deltas + 2 * segments;
                    for (var s = 0; s < segments; s++)
                    {
                        if (code > U16(ends + 2 * s)) continue;
                        var start = U16(starts + 2 * s);
                        if (code < start) return 0;
                        var rangeAt = ranges + 2 * s;
                        var range = U16(rangeAt);
                        if (range == 0) return (code + S16(deltas + 2 * s)) & 0xFFFF;
                        var glyph = U16(rangeAt + range + 2 * (code - start));
                        return glyph == 0 ? 0 : (glyph + S16(deltas + 2 * s)) & 0xFFFF;
                    }
                    return 0;
                }
            default: return 0;
        }
    }

    /// <summary>The contours of glyph <paramref name="glyph"/> in em units, or null when it is out of range or broken.</summary>
    public List<double[]>? Outline(int glyph, Action? check = null)
    {
        var contours = new List<double[]>();
        try { Glyph(glyph, 1, 0, 0, 1, 0, 0, 0, contours, new Walk(check)); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF TrueType glyph: " + ex.Message);
            return null;
        }
        return contours;
    }

    private (int Start, int End) Range(int glyph)
    {
        if (glyph < 0 || glyph >= GlyphCount) return (0, 0);
        int start = _longLoca ? (int)U32(_loca + 4 * glyph) : 2 * U16(_loca + 2 * glyph);
        int end = _longLoca ? (int)U32(_loca + 4 * glyph + 4) : 2 * U16(_loca + 2 * glyph + 2);
        return start >= 0 && start < end && _glyf + end <= _glyfEnd ? (_glyf + start, _glyf + end) : (0, 0);
    }

    /// <summary>One Outline call: the points and composite parts read so far (capped in total, since parts can repeat a glyph 64 times a
    /// level) and the composite glyphs being read (a part that names one of them is refused).</summary>
    private sealed class Walk(Action? check)
    {
        public int Points, Parts;
        public readonly List<int> Open = new();
        public readonly Action? Check = check;
    }

    private void Glyph(int glyph, double a, double b, double c, double d, double e, double f, int depth, List<double[]> contours, Walk walk)
    {
        if (depth > MaxDepth) throw new InvalidDataException("TrueType composite glyphs nest too deep");
        if (walk.Open.Contains(glyph)) throw new InvalidDataException("TrueType composite glyph refers to itself");
        var (at, end) = Range(glyph);
        if (at == 0) return;
        var contoursCount = S16(at);
        if (contoursCount >= 0)
        {
            Simple(at, contoursCount, a, b, c, d, e, f, contours, walk);
            return;
        }
        walk.Open.Add(glyph);
        Composite(at + 10, end, a, b, c, d, e, f, depth, contours, walk);
        walk.Open.RemoveAt(walk.Open.Count - 1);
    }

    private void Simple(int at, int count, double a, double b, double c, double d, double e, double f, List<double[]> contours, Walk walk)
    {
        var ends = new int[count];
        for (var i = 0; i < count; i++) ends[i] = U16(at + 10 + 2 * i);
        var points = count == 0 ? 0 : ends[^1] + 1;
        walk.Points += points;
        if (walk.Points > MaxPoints) throw new InvalidDataException("TrueType glyph too complex");
        var p = at + 10 + 2 * count;
        p += 2 + U16(p);
        var flags = new byte[points];
        for (var i = 0; i < points;)
        {
            var flag = _data[p++];
            flags[i++] = flag;
            if ((flag & 8) == 0) continue;
            for (var r = _data[p++]; r > 0 && i < points; r--) flags[i++] = flag;
        }
        var xs = new int[points];
        var ys = new int[points];
        for (int i = 0, v = 0; i < points; i++)
        {
            var flag = flags[i];
            if ((flag & 2) != 0) v += (flag & 16) != 0 ? _data[p++] : -_data[p++];
            else if ((flag & 16) == 0) { v += S16(p); p += 2; }
            xs[i] = v;
        }
        for (int i = 0, v = 0; i < points; i++)
        {
            var flag = flags[i];
            if ((flag & 4) != 0) v += (flag & 32) != 0 ? _data[p++] : -_data[p++];
            else if ((flag & 32) == 0) { v += S16(p); p += 2; }
            ys[i] = v;
        }
        var scale = 1 / _unitsPerEm;
        for (int k = 0, first = 0; k < count; first = ends[k] + 1, k++)
        {
            var n = ends[k] - first + 1;
            if (n < 2) continue;
            var outline = new List<double>();
            void Put(double x, double y)
            {
                outline.Add((a * x + c * y + e) * scale);
                outline.Add((b * x + d * y + f) * scale);
            }
            (double X, double Y) Pt(int i) => (xs[first + (i % n + n) % n], ys[first + (i % n + n) % n]);
            bool On(int i) => (flags[first + (i % n + n) % n] & 1) != 0;
            // Start on an on-curve point (or the midpoint of two off-curve ones).
            var startIndex = Enumerable.Range(0, n).FirstOrDefault(On, -1);
            (double X, double Y) start = startIndex >= 0 ? Pt(startIndex) : ((Pt(0).X + Pt(1).X) / 2, (Pt(0).Y + Pt(1).Y) / 2);
            if (startIndex < 0) startIndex = 0;
            Put(start.X, start.Y);
            var current = start;
            for (var j = 1; j <= n; j++)
            {
                var i = startIndex + j;
                var point = Pt(i);
                if (On(i)) { Put(point.X, point.Y); current = point; continue; }
                var next = Pt(i + 1);
                (double X, double Y) to = On(i + 1) ? next : ((point.X + next.X) / 2, (point.Y + next.Y) / 2);
                for (var s = 1; s <= CurveSteps; s++)
                {
                    double t = (double)s / CurveSteps, u = 1 - t;
                    Put(u * u * current.X + 2 * u * t * point.X + t * t * to.X, u * u * current.Y + 2 * u * t * point.Y + t * t * to.Y);
                }
                current = to;
                if (On(i + 1)) j++;
            }
            if (outline.Count >= 6) contours.Add(outline.ToArray());
        }
    }

    private void Composite(int p, int end, double a, double b, double c, double d, double e, double f, int depth, List<double[]> contours, Walk walk)
    {
        for (var parts = 0; p + 4 <= end && parts < 64; parts++)
        {
            if (++walk.Parts > MaxParts) throw new InvalidDataException("TrueType composite glyph has too many parts");
            if ((walk.Parts & 63) == 0) walk.Check?.Invoke();
            int flags = U16(p), glyph = U16(p + 2);
            p += 4;
            double dx, dy;
            if ((flags & 1) != 0) { dx = S16(p); dy = S16(p + 2); p += 4; }
            else { dx = (sbyte)_data[p]; dy = (sbyte)_data[p + 1]; p += 2; }
            double sa = 1, sb = 0, sc = 0, sd = 1;
            if ((flags & 8) != 0) { sa = sd = S16(p) / 16384.0; p += 2; }
            else if ((flags & 0x40) != 0) { sa = S16(p) / 16384.0; sd = S16(p + 2) / 16384.0; p += 4; }
            else if ((flags & 0x80) != 0) { sa = S16(p) / 16384.0; sb = S16(p + 2) / 16384.0; sc = S16(p + 4) / 16384.0; sd = S16(p + 6) / 16384.0; p += 8; }
            if ((flags & 2) == 0) dx = dy = 0;   // point matching is not supported: the part keeps its own place
            // The part's matrix, then the parent's.
            Glyph(glyph, sa * a + sb * c, sa * b + sb * d, sc * a + sd * c, sc * b + sd * d, dx * a + dy * c + e, dx * b + dy * d + f, depth + 1, contours, walk);
            if ((flags & 0x20) == 0) break;
        }
    }
}
