namespace TabForge.Services.Import;

// Owns: the glyph outlines of an embedded CFF font program (a PDF's FontFile3 /Type1C): the INDEX and DICT structures, the charset and
//   encoding that name each glyph, and the Type 2 charstring interpreter (subroutines, hints skipped, curves flattened), all bounded.
// Does not own: choosing the font program or mapping a PDF character code to a glyph (PdfFontProgram), or painting (VectorPainter).
// Tests: VectorPainterTests.
/// <summary>A CFF font program read for its outlines: each glyph as closed contours of (x, y) pairs in text-space units (FontMatrix applied).</summary>
internal sealed class CffOutlines
{
    private const int MaxOperations = 20_000, MaxDepth = 10, MaxPoints = 4_000, CurveSteps = 6;
    private readonly byte[] _data;
    private readonly List<(int Start, int End)> _charStrings, _globalSubrs, _localSubrs = new();
    private readonly List<(int Start, int End)> _strings;
    private readonly int[] _sids;
    private readonly int[] _codeToGlyph = new int[256];
    private double _scale = 0.001;

    public int GlyphCount => _charStrings.Count;

    private CffOutlines(byte[] data)
    {
        _data = data;
        int at = data[2];
        Index(ref at);                         // names
        var topDicts = Index(ref at);
        _strings = Index(ref at);
        _globalSubrs = Index(ref at);
        if (topDicts.Count == 0) throw new InvalidDataException("CFF without a Top DICT");
        var top = Dict(topDicts[0].Start, topDicts[0].End);
        if (!top.TryGetValue(17, out var charStrings) || charStrings.Count == 0) throw new InvalidDataException("CFF without CharStrings");
        var csAt = (int)charStrings[0];
        _charStrings = Index(ref csAt);
        if (top.TryGetValue(12 << 8 | 7, out var matrix) && matrix.Count >= 1 && matrix[0] is > 1e-6 and < 1) _scale = matrix[0];
        if (top.TryGetValue(18, out var priv) && priv.Count == 2)
        {
            int size = (int)priv[0], offset = (int)priv[1];
            if (offset > 0 && size >= 0 && offset + size <= data.Length && Dict(offset, offset + size).TryGetValue(19, out var subrs) && subrs.Count == 1)
            {
                var subrAt = offset + (int)subrs[0];
                _localSubrs = Index(ref subrAt);
            }
        }
        _sids = Charset(top.TryGetValue(15, out var cs) && cs.Count == 1 ? (int)cs[0] : 0);
        Encoding(top.TryGetValue(16, out var enc) && enc.Count == 1 ? (int)enc[0] : 0);
    }

    /// <summary>The program in <paramref name="data"/>, or null when it is not a readable CFF font.</summary>
    public static CffOutlines? Read(byte[] data)
    {
        if (data.Length < 8 || data[0] != 1 || data[2] < 4) return null;
        try { return new CffOutlines(data); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF CFF font: " + ex.Message);
            return null;
        }
    }

    /// <summary>The glyph a character code names through the font's own encoding (0 = .notdef).</summary>
    public int GlyphOfCode(int code) => code is >= 0 and < 256 ? _codeToGlyph[code] : 0;

    /// <summary>The glyph called <paramref name="name"/> in the charset, or -1.</summary>
    public int GlyphNamed(string name)
    {
        for (var g = 1; g < _sids.Length; g++)
            if (_sids[g] >= 391 && _sids[g] - 391 < _strings.Count && StringEquals(_strings[_sids[g] - 391], name)) return g;
        return -1;
    }

    private bool StringEquals((int Start, int End) s, string name)
    {
        if (s.End - s.Start != name.Length) return false;
        for (var i = 0; i < name.Length; i++) if (_data[s.Start + i] != name[i]) return false;
        return true;
    }

    private List<(int Start, int End)> Index(ref int at)
    {
        var list = new List<(int, int)>();
        var count = _data[at] << 8 | _data[at + 1];
        if (count == 0) { at += 2; return list; }
        var size = _data[at + 2];
        if (size is < 1 or > 4) throw new InvalidDataException("CFF INDEX offset size");
        var offsets = at + 3;
        var dataStart = offsets + (count + 1) * size - 1;
        int Offset(int i) { var v = 0; for (var b = 0; b < size; b++) v = v << 8 | _data[offsets + i * size + b]; return v; }
        for (var i = 0; i < count; i++)
        {
            int first = Offset(i), next = Offset(i + 1);
            // A 4-byte offset can read negative (or overflow the sum), which would point before the data.
            if (first < 0 || next < 0 || (long)dataStart + next > _data.Length) throw new InvalidDataException("CFF INDEX range");
            int start = dataStart + first, end = dataStart + next;
            if (start > end) throw new InvalidDataException("CFF INDEX range");
            list.Add((start, end));
        }
        at = dataStart + Offset(count);
        return list;
    }

    private Dictionary<int, List<double>> Dict(int at, int end)
    {
        var dict = new Dictionary<int, List<double>>();
        var operands = new List<double>();
        while (at < end)
        {
            int b = _data[at];
            if (b <= 21)
            {
                var op = b == 12 ? 12 << 8 | _data[++at] : b;
                at++;
                dict[op] = operands;
                operands = new List<double>();
                continue;
            }
            if (b == 30) { operands.Add(Real(ref at)); continue; }
            operands.Add(Number(ref at));
            if (operands.Count > 48) throw new InvalidDataException("CFF DICT operands");
        }
        return dict;
    }

    private double Number(ref int at)
    {
        int b = _data[at];
        switch (b)
        {
            case 28: at += 3; return (short)(_data[at - 2] << 8 | _data[at - 1]);
            case 29: at += 5; return _data[at - 4] << 24 | _data[at - 3] << 16 | _data[at - 2] << 8 | _data[at - 1];
            case >= 32 and <= 246: at++; return b - 139;
            case >= 247 and <= 250: at += 2; return (b - 247) * 256 + _data[at - 1] + 108;
            case >= 251 and <= 254: at += 2; return -(b - 251) * 256 - _data[at - 1] - 108;
            default: throw new InvalidDataException("CFF DICT byte");
        }
    }

    private double Real(ref int at)
    {
        var text = new System.Text.StringBuilder();
        at++;
        for (var done = false; !done && text.Length < 32; at++)
        {
            foreach (var nibble in new[] { _data[at] >> 4, _data[at] & 15 })
            {
                if (nibble == 15) { done = true; break; }
                text.Append(nibble switch { <= 9 => ((char)('0' + nibble)).ToString(), 10 => ".", 11 => "E", 12 => "E-", 14 => "-", _ => "" });
            }
        }
        return double.TryParse(text.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private int[] Charset(int offset)
    {
        var sids = new int[_charStrings.Count];
        if (offset <= 2) { for (var g = 0; g < sids.Length; g++) sids[g] = g; return sids; }
        var at = offset;
        var format = _data[at++];
        for (var g = 1; g < sids.Length;)
        {
            var first = _data[at] << 8 | _data[at + 1];
            at += 2;
            if (format == 0) { sids[g++] = first; continue; }
            var left = format == 1 ? _data[at++] : _data[at] << 8 | _data[at + 1];
            if (format == 2) at += 2;
            for (var i = 0; i <= left && g < sids.Length; i++) sids[g++] = first + i;
        }
        return sids;
    }

    private void Encoding(int offset)
    {
        if (offset <= 1)
        {
            // Standard encoding: the printable ASCII codes 32-126 are the standard strings 1-95 in order.
            var bySid = new Dictionary<int, int>();
            for (var g = _sids.Length - 1; g > 0; g--) bySid[_sids[g]] = g;
            for (var code = 32; code <= 126 && offset == 0; code++) _codeToGlyph[code] = bySid.GetValueOrDefault(code - 31);
            return;
        }
        var at = offset;
        var format = _data[at++];
        if ((format & 0x7F) == 0)
        {
            var count = _data[at++];
            for (var g = 1; g <= count; g++) _codeToGlyph[_data[at++]] = g;
        }
        else
        {
            var ranges = _data[at++];
            var g = 1;
            for (var r = 0; r < ranges; r++)
            {
                int first = _data[at], left = _data[at + 1];
                at += 2;
                for (var i = 0; i <= left && first + i < 256; i++) _codeToGlyph[first + i] = g++;
            }
        }
        if ((format & 0x80) == 0) return;
        var sups = _data[at++];
        for (var s = 0; s < sups; s++, at += 3)
        {
            var sid = _data[at + 1] << 8 | _data[at + 2];
            var glyph = Array.IndexOf(_sids, sid);
            if (glyph > 0) _codeToGlyph[_data[at]] = glyph;
        }
    }

    /// <summary>The contours of glyph <paramref name="glyph"/>, or null when it is out of range or its charstring is broken.</summary>
    public List<double[]>? Outline(int glyph)
    {
        if (glyph < 0 || glyph >= _charStrings.Count) return null;
        var run = new Run(this);
        try { run.Execute(_charStrings[glyph], 0); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF CFF glyph: " + ex.Message);
            return null;
        }
        run.Finish();
        return run.Contours;
    }

    private static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

    /// <summary>One charstring being run: the argument stack, the pen and the contours drawn so far.</summary>
    private sealed class Run
    {
        private readonly CffOutlines _font;
        private readonly List<double> _stack = new();
        private readonly List<double> _contour = new();
        private double _x, _y;
        private int _stems, _operations, _points;
        private bool _widthDone, _ended;
        public List<double[]> Contours { get; } = new();

        public Run(CffOutlines font) => _font = font;

        public void Finish()
        {
            if (_contour.Count >= 6) Contours.Add(Scaled(_contour));
            _contour.Clear();
        }

        private double[] Scaled(List<double> points)
        {
            var array = new double[points.Count];
            for (var i = 0; i < array.Length; i++) array[i] = points[i] * _font._scale;
            return array;
        }

        private void MoveTo(double dx, double dy)
        {
            Finish();
            _x += dx; _y += dy;
            _contour.Add(_x); _contour.Add(_y);
        }

        private void LineTo(double dx, double dy)
        {
            _x += dx; _y += dy;
            Add(_x, _y);
        }

        private void Add(double x, double y)
        {
            if (++_points > MaxPoints) throw new InvalidDataException("CFF glyph too complex");
            _contour.Add(x); _contour.Add(y);
        }

        private void CurveTo(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
        {
            double x0 = _x, y0 = _y, x1 = x0 + dx1, y1 = y0 + dy1, x2 = x1 + dx2, y2 = y1 + dy2, x3 = x2 + dx3, y3 = y2 + dy3;
            for (var i = 1; i <= CurveSteps; i++)
            {
                double t = (double)i / CurveSteps, u = 1 - t;
                Add(u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3, u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3);
            }
            _x = x3; _y = y3;
        }

        /// <summary>Drops the advance width the first stack-clearing operator may carry (an extra leading argument).</summary>
        private void Width(bool odd)
        {
            if (!_widthDone && odd && _stack.Count > 0) _stack.RemoveAt(0);
            _widthDone = true;
        }

        public void Execute((int Start, int End) code, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("CFF subroutines nest too deep");
            var data = _font._data;
            var at = code.Start;
            while (at < code.End && !_ended)
            {
                if (++_operations > MaxOperations) throw new InvalidDataException("CFF charstring too long");
                int b = data[at];
                if (b >= 32 || b == 28)
                {
                    if (b == 28) { _stack.Add((short)(data[at + 1] << 8 | data[at + 2])); at += 3; }
                    else if (b <= 246) { _stack.Add(b - 139); at++; }
                    else if (b <= 250) { _stack.Add((b - 247) * 256 + data[at + 1] + 108); at += 2; }
                    else if (b <= 254) { _stack.Add(-(b - 251) * 256 - data[at + 1] - 108); at += 2; }
                    else { _stack.Add((data[at + 1] << 24 | data[at + 2] << 16 | data[at + 3] << 8 | data[at + 4]) / 65536.0); at += 5; }
                    if (_stack.Count > 96) throw new InvalidDataException("CFF stack overflow");
                    continue;
                }
                at++;
                if (b == 12) { Escape(data[at++]); continue; }
                if (b is 10 or 29)
                {
                    var subrs = b == 10 ? _font._localSubrs : _font._globalSubrs;
                    if (_stack.Count == 0) throw new InvalidDataException("CFF call without index");
                    var index = (int)_stack[^1] + Bias(subrs.Count);
                    _stack.RemoveAt(_stack.Count - 1);
                    if (index < 0 || index >= subrs.Count) throw new InvalidDataException("CFF subroutine index");
                    Execute(subrs[index], depth + 1);
                    continue;
                }
                if (b == 11) return;
                Operator(b, data, ref at);
            }
        }

        private void Operator(int b, byte[] data, ref int at)
        {
            var s = _stack;
            switch (b)
            {
                case 1 or 3 or 18 or 23:   // stems
                    Width(s.Count % 2 == 1);
                    _stems += s.Count / 2;
                    break;
                case 19 or 20:             // hintmask, cntrmask (pending vstem arguments count)
                    Width(s.Count % 2 == 1);
                    _stems += s.Count / 2;
                    at += (_stems + 7) / 8;
                    break;
                case 21: Width(s.Count > 2); MoveTo(s[^2], s[^1]); break;
                case 22: Width(s.Count > 1); MoveTo(s[^1], 0); break;
                case 4: Width(s.Count > 1); MoveTo(0, s[^1]); break;
                case 5: for (var i = 0; i + 1 < s.Count; i += 2) LineTo(s[i], s[i + 1]); break;
                case 6 or 7:
                    for (var i = 0; i < s.Count; i++)
                    {
                        if ((i % 2 == 0) == (b == 6)) LineTo(s[i], 0); else LineTo(0, s[i]);
                    }
                    break;
                case 8: for (var i = 0; i + 5 < s.Count; i += 6) CurveTo(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]); break;
                case 24:
                    {
                        var i = 0;
                        for (; i + 7 < s.Count; i += 6) CurveTo(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        if (i + 1 < s.Count) LineTo(s[i], s[i + 1]);
                        break;
                    }
                case 25:
                    {
                        var i = 0;
                        for (; i + 7 < s.Count; i += 2) LineTo(s[i], s[i + 1]);
                        if (i + 5 < s.Count) CurveTo(s[i], s[i + 1], s[i + 2], s[i + 3], s[i + 4], s[i + 5]);
                        break;
                    }
                case 26 or 27: Straight(b == 27); break;
                case 30 or 31: Alternate(b == 31); break;
                case 14:
                    Width(s.Count is 1 or 5);
                    Finish();
                    _ended = true;
                    break;
                default: break;
            }
            s.Clear();
        }

        /// <summary>vvcurveto (vertical tangents) and hhcurveto (horizontal), with the optional first offset.</summary>
        private void Straight(bool horizontal)
        {
            var s = _stack;
            var i = 0;
            var first = s.Count % 4 == 1 ? s[i++] : 0;
            for (; i + 3 < s.Count; i += 4, first = 0)
            {
                if (horizontal) CurveTo(s[i], first, s[i + 1], s[i + 2], s[i + 3], 0);
                else CurveTo(first, s[i], s[i + 1], s[i + 2], 0, s[i + 3]);
            }
        }

        /// <summary>hvcurveto and vhcurveto: the tangents alternate between horizontal and vertical, with an optional last offset.</summary>
        private void Alternate(bool horizontalFirst)
        {
            var s = _stack;
            var horizontal = horizontalFirst;
            for (var i = 0; i + 3 < s.Count; i += 4, horizontal = !horizontal)
            {
                var last = i + 5 == s.Count ? s[i + 4] : 0;
                if (horizontal) CurveTo(s[i], 0, s[i + 1], s[i + 2], last, s[i + 3]);
                else CurveTo(0, s[i], s[i + 1], s[i + 2], s[i + 3], last);
            }
        }

        private void Escape(int op)
        {
            var s = _stack;
            switch (op)
            {
                case 35 when s.Count >= 12:   // flex
                    CurveTo(s[0], s[1], s[2], s[3], s[4], s[5]);
                    CurveTo(s[6], s[7], s[8], s[9], s[10], s[11]);
                    break;
                case 34 when s.Count >= 7:    // hflex
                    {
                        var y = _y;
                        CurveTo(s[0], 0, s[1], s[2], s[3], 0);
                        CurveTo(s[4], 0, s[5], y - _y, s[6], 0);
                        break;
                    }
                case 36 when s.Count >= 9:    // hflex1
                    {
                        var y = _y;
                        CurveTo(s[0], s[1], s[2], s[3], s[4], 0);
                        CurveTo(s[5], 0, s[6], s[7], s[8], y - _y - s[7]);
                        break;
                    }
                case 37 when s.Count >= 11:   // flex1
                    {
                        double dx = s[0] + s[2] + s[4] + s[6] + s[8], dy = s[1] + s[3] + s[5] + s[7] + s[9];
                        CurveTo(s[0], s[1], s[2], s[3], s[4], s[5]);
                        if (Math.Abs(dx) > Math.Abs(dy)) CurveTo(s[6], s[7], s[8], s[9], s[10], -dy);
                        else CurveTo(s[6], s[7], s[8], s[9], -dx, s[10]);
                        break;
                    }
                default: break;
            }
            s.Clear();
        }
    }
}
