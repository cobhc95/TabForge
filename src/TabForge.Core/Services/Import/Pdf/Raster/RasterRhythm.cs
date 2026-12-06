namespace TabForge.Services.Import;

/// <summary>A note column of a notation staff in pixels: its x (the heads' centre), written value (1 ... 32, 0 = not read), dots, head count
/// and the far end of its stem; the heads' top and bottom (pitch, on a staff with no tab) when they were found.</summary>
internal sealed record RasterNote(double X, int Denominator, int Dots, int Heads, double Far, bool Up, (double Top, double Bottom)[]? HeadSpans = null);

/// <summary>A digit-sized mark beside the stems (a tuplet number, once read) and the x range of its bracket (or of the note under it).</summary>
internal sealed record RasterMark(DigitFeatures Features, double From, double To);

/// <summary>Stacked time-signature digits (left to right per row) at an x, waiting to be read.</summary>
internal sealed record RasterSignature(double X, List<DigitFeatures> Top, List<DigitFeatures> Bottom);

/// <summary>What one notation staff of a page picture says about rhythm, in pixels.</summary>
internal sealed class RasterNotation
{
    public List<RasterNote> Notes { get; } = new();
    /// <summary>Rests: x, value and the centre's y (in two-voice writing the upper voice's rests sit high, the lower's low).</summary>
    public List<(double X, int Denominator, double Y)> Rests { get; } = new();
    public List<RasterMark> Marks { get; } = new();
    public List<RasterSignature> Signatures { get; } = new();
}

// Owns: reading rhythm from a notation staff in a page picture: filled note heads (thick ink 0.55 to 1.6 line spacings tall, and on a
//   flattened hand-ruled page thinner patches the trained HeadNet calls a head), their stem (which may lean a column at a time),
//   the beams or flags at the stem's far end, augmentation dots, rests (whole and half blocks, quarter, eighth and sixteenth rest shapes),
//   tuplet-number candidates with their brackets, and time-signature digits.
// Does not own: the staves (RasterPage) or reading the digits (DigitClassifier).
// Tests: PdfRasterImportTests.
/// <summary>Notation-staff geometry of TabForge's own score pages, every distance scaled by the staff's line spacing.</summary>
internal sealed class RasterRhythm
{
    private readonly RasterPage _page;
    private readonly RasterStaff _staff;
    private readonly double _s;
    private readonly int _x0, _y0, _w, _h;
    private readonly ushort[] _across, _down;   // glyph-ink run length through each pixel, along x and along y
    private readonly RasterBlobs _blobs;
    private readonly RasterNotation _result = new();
    /// <summary>How far above and below the staff heads are looked for, in spacings (a low bass part written in treble has six ledger lines).</summary>
    private const double Reach = 8;

    private RasterRhythm(RasterPage page, RasterStaff staff, double minY, double maxY)
    {
        _page = page;
        _staff = staff;
        _s = staff.Spacing;
        _x0 = (int)staff.Left;
        _y0 = (int)Math.Max(0, Math.Max(minY, staff.Top - Reach * _s));
        _w = (int)Math.Min(page.Width, staff.Right) - _x0;
        _h = (int)Math.Min(page.Height, Math.Min(maxY, staff.Bottom + Reach * _s)) - _y0;
        _across = new ushort[Math.Max(0, _w * _h)];
        _down = new ushort[_across.Length];
        for (var y = 0; y < _h; y++) Runs(y * _w, 1, _w, _across);
        for (var x = 0; x < _w; x++) Runs(x, _w, _h, _down);
        _blobs = new RasterBlobs(page, _x0, _y0, _x0 + _w, _y0 + _h);
    }

    /// <summary>Reads <paramref name="staff"/>; the band searched stops at <paramref name="minY"/> and <paramref name="maxY"/> (the neighbouring staves).</summary>
    public static RasterNotation Read(RasterPage page, RasterStaff staff, double minY, double maxY, ImportContext context)
    {
        var reader = new RasterRhythm(page, staff, minY, maxY);
        if (reader._w <= 0 || reader._h <= 0) return reader._result;
        context.Check();
        reader.ReadSignatures();
        reader.ReadNotes();
        context.Check();
        reader.ReadRests();
        reader.ReadMarks(page.Verticals);
        return reader._result;
    }

    private void Runs(int start, int step, int count, ushort[] into)
    {
        var run = 0;
        for (var i = 0; i <= count; i++)
        {
            if (i < count && Glyph(start + i * step)) { run++; continue; }
            for (var k = i - run; k < i; k++) into[start + k * step] = (ushort)Math.Min(run, ushort.MaxValue);
            run = 0;
        }
    }

    private bool Glyph(int at) => _page.IsGlyph(_x0 + at % _w, _y0 + at / _w);
    private bool Glyph(int x, int y) => x >= _x0 && y >= _y0 && x < _x0 + _w && y < _y0 + _h && _page.IsGlyph(x, y);
    private bool Inside(int x, int y) => x >= _x0 && y >= _y0 && x < _x0 + _w && y < _y0 + _h;
    // Outside the region read (a probe past a crowded page's edge) there is no ink.
    private int Across(int x, int y) => Inside(x, y) ? _across[(y - _y0) * _w + x - _x0] : 0;
    private int Down(int x, int y) => Inside(x, y) ? _down[(y - _y0) * _w + x - _x0] : 0;

    private bool InHeader(double x) => x < _staff.Left + 2 * _s || _result.Signatures.Any(sig => Math.Abs(x - sig.X) < 1.5 * _s);

    /// <summary>Digit-sized patches 1.4 to 2.4 spacings tall inside the staff: those above the middle line are numerators, below denominators, paired by x.</summary>
    private void ReadSignatures()
    {
        var middle = (_staff.Top + _staff.Bottom) / 2;
        var digits = _blobs.Blobs.Where(b => b.Height >= 1.4 * _s && b.Height <= 2.4 * _s && b.Width >= 0.6 * _s && b.Width <= 1.8 * _s
            && b.Top >= _staff.Top - 0.4 * _s && b.Bottom <= _staff.Bottom + 0.4 * _s).OrderBy(b => b.Left).ToList();
        foreach (var top in digits.Where(b => b.CentreY < middle))
        {
            if (_result.Signatures.Any(sig => Math.Abs(sig.X - top.Left) < 2 * _s)) continue;
            // A numerator stands over a denominator: a flat of the key just before the signature is as tall as a digit but has nothing under it.
            if (!digits.Any(b => b.CentreY >= middle && b.Right >= top.Left && b.Left <= top.Right)) continue;
            var row = digits.Where(b => b.CentreY < middle && b.Left >= top.Left && b.Left - top.Left < 2.5 * _s).ToList();
            var bottom = digits.Where(b => b.CentreY >= middle && b.Right >= top.Left - 0.5 * _s && b.Left <= row[^1].Right + 0.5 * _s).ToList();
            if (bottom.Count == 0) continue;
            _result.Signatures.Add(new RasterSignature(top.Left, row.Select(Features).ToList(), bottom.Select(Features).ToList()));
        }
    }

    private DigitFeatures Features(RasterBlob b) => RasterGlyphs.Features(_page, _blobs, b);

    private sealed record Head(int Left, int Top, int Right, int Bottom)
    {
        public double CentreX => (Left + Right) / 2.0;
    }

    /// <summary>Filled heads (patches of thick ink) grouped by the stem they hang on; each stem is one note column.</summary>
    private void ReadNotes()
    {
        var heads = HeadPatches();
        heads.AddRange(Proposed(heads));
        var columns = new List<(int StemX, int Y0, int Y1, bool Up, List<Head> Heads)>();
        foreach (var head in heads)
        {
            if (Stem(head) is not { } stem) continue;
            var at = columns.FindIndex(c => Math.Abs(c.StemX - stem.X) <= 2 && Math.Min(c.Y1, stem.Y1) > Math.Max(c.Y0, stem.Y0));
            if (at >= 0) columns[at].Heads.Add(head);
            else columns.Add((stem.X, stem.Y0, stem.Y1, stem.Up, new List<Head> { head }));
        }
        // A grace note's head is printed small (about two thirds of the staff's usual head): it takes no time in the bar, so it is left out. A
        // hand's heads vary in size, so on a flattened page a head must be small both ways and its stem shorter than the usual one.
        static int Area(Head h) => (h.Right - h.Left + 1) * (h.Bottom - h.Top + 1);
        var widths = heads.Select(h => h.Right - h.Left + 1).Order().ToList();
        var areas = columns.Select(c => c.Heads.Max(Area)).Order().ToList();
        var stems = columns.Select(c => c.Y1 - c.Y0).Order().ToList();
        double usual = widths.Count >= 4 ? widths[widths.Count / 2] : 0, usualArea = areas.Count >= 4 ? areas[areas.Count / 2] : 0;
        var usualStem = stems.Count >= 4 ? stems[stems.Count / 2] : 0;
        foreach (var (stemX, y0, y1, _, group) in columns)
        {
            if (_page.Tracked ? group.Max(Area) < 0.55 * usualArea && y1 - y0 < 0.9 * usualStem : group.Max(h => h.Right - h.Left + 1) < 0.75 * usual) continue;
            // The stem points away from all of its heads: one head of a chord alone can see the stem through the others as pointing its way.
            var up = group.Min(h => h.Top) - y0 > y1 - group.Max(h => h.Bottom);
            // Heads sit left of an up stem and right of a down stem; a second's head on the other side does not move the column.
            var normal = group.Where(h => up ? h.CentreX < stemX : h.CentreX > stemX).ToList();
            var x = (normal.Count > 0 ? normal : group).Average(h => h.CentreX);
            int top = group.Min(h => h.Top), bottom = group.Max(h => h.Bottom);
            var far = up ? y0 : y1;
            var beams = Beams(stemX, far, up, up ? top : bottom);
            _result.Notes.Add(new RasterNote(x, 4 << Math.Min(beams, 3), Dots(group.Max(h => h.Right), top, bottom), group.Count, far, up, Spans(group)));
        }
        ReadHollowNotes();
        _result.Notes.Sort((a, b) => a.X.CompareTo(b.X));
    }

    private static (double Top, double Bottom)[] Spans(List<Head> heads) => heads.Select(h => ((double)h.Top, (double)h.Bottom)).OrderBy(h => h.Item1).ToArray();

    /// <summary>Half notes (a hollow head on a stem) and whole notes (a hollow head alone); a chord's heads share the stem or the x.</summary>
    private void ReadHollowNotes()
    {
        var columns = new List<(int StemX, int Y0, int Y1, double X, List<Head> Heads)>();
        foreach (var head in HollowHeads())
        {
            var stem = Stem(head);
            var at = columns.FindIndex(c => stem is { } st ? c.Y1 > c.Y0 && Math.Abs(c.StemX - st.X) <= 2 : c.Y1 == c.Y0 && Math.Abs(c.X - head.CentreX) < 0.6 * _s);
            if (at >= 0) columns[at].Heads.Add(head);
            else columns.Add(stem is { } s ? (s.X, s.Y0, s.Y1, head.CentreX, new List<Head> { head }) : (0, 0, 0, head.CentreX, new List<Head> { head }));
        }
        foreach (var (_, y0, y1, _, group) in columns)
        {
            int top = group.Min(h => h.Top), bottom = group.Max(h => h.Bottom);
            var stemmed = y1 > y0;
            var up = stemmed && top - y0 > y1 - bottom;
            _result.Notes.Add(new RasterNote(group.Average(h => h.CentreX), stemmed ? 2 : 1, Dots(group.Max(h => h.Right), top, bottom), group.Count,
                stemmed ? (up ? y0 : y1) : (top + bottom) / 2.0, up, Spans(group)));
        }
    }

    /// <summary>Rings of glyph ink 1 to 1.9 spacings wide and 0.6 to 1.3 tall around paper (staff lines inside are grey, not glyph ink):
    /// rows that cross ink, a gap of 0.3 to 1 spacing and ink again, confirmed by ink above and below the gap's middle, joined into heads.</summary>
    private List<Head> HollowHeads()
    {
        var found = new List<(int Left, int Top, int Right, int Bottom)>();
        double thin = 0.6 * _s, minGap = 0.3 * _s, maxGap = 1.0 * _s;
        for (var y = 0; y < _h; y++)
        {
            for (var x = 1; x < _w; x++)
            {
                var at = y * _w + x;
                if (_across[at] == 0 || _across[at - 1] != 0 || _across[at] > thin) continue;
                var gapStart = x + _across[at];
                var x2 = gapStart;
                while (x2 < _w && _across[y * _w + x2] == 0 && x2 - gapStart <= maxGap) x2++;
                if (x2 >= _w || x2 - gapStart < minGap || x2 - gapStart > maxGap || _across[y * _w + x2] > thin) continue;
                var right = x2 + _across[y * _w + x2] - 1;
                if (right - x + 1 < 1.0 * _s || right - x + 1 > 1.9 * _s) continue;
                var cx = (gapStart + x2 - 1) / 2;
                int up = y, down = y;
                while (up > 0 && _down[(up - 1) * _w + cx] == 0 && y - up < 0.7 * _s) up--;
                while (down + 1 < _h && _down[(down + 1) * _w + cx] == 0 && down - y < 0.7 * _s) down++;
                if (up == 0 || down + 1 >= _h || _down[(up - 1) * _w + cx] > 0.5 * _s || _down[(down + 1) * _w + cx] > 0.5 * _s) continue;
                int top = up - _down[(up - 1) * _w + cx], bottom = down + _down[(down + 1) * _w + cx];
                if (bottom - top + 1 < 0.6 * _s || bottom - top + 1 > 1.3 * _s) continue;
                // A ring's side is a short curve on at least one side (the stem may run on from the other); the box of a sharp or a
                // natural, or a clef's loop, has strokes running on past it on both sides.
                if (Math.Min(_down[at], _down[y * _w + right]) > bottom - top + 1 + 0.3 * _s) continue;
                // One printed ring: both sides, top and bottom are one patch of ink (a stem, a tie and a dot round paper are three).
                var ring = _blobs.LabelAt(_x0 + x, _y0 + y);
                if (ring == 0 || _blobs.LabelAt(_x0 + right, _y0 + y) != ring || _blobs.LabelAt(_x0 + cx, _y0 + top) != ring
                    || _blobs.LabelAt(_x0 + cx, _y0 + bottom) != ring) continue;
                found.Add((x, top, right, bottom));
            }
        }
        var heads = new List<(Head Head, int Rows)>();
        foreach (var f in found)
        {
            var head = new Head(_x0 + f.Left, _y0 + f.Top, _x0 + f.Right, _y0 + f.Bottom);
            var at = heads.FindIndex(h => Math.Abs(h.Head.CentreX - head.CentreX) < 0.4 * _s && Math.Min(h.Head.Bottom, head.Bottom) > Math.Max(h.Head.Top, head.Top));
            if (at < 0) { heads.Add((head, 1)); continue; }
            var (old, rows) = heads[at];
            heads[at] = (new Head(Math.Min(old.Left, head.Left), Math.Min(old.Top, head.Top), Math.Max(old.Right, head.Right), Math.Max(old.Bottom, head.Bottom)), rows + 1);
        }
        // A ring is crossed by several rows; one row alone is a gap between two strokes (an accidental, a clef's loop).
        return heads.Where(h => h.Rows >= Math.Max(2, 0.15 * _s) && !InHeader(h.Head.CentreX) && h.Head.Bottom - h.Head.Top + 1 <= 1.3 * _s
            && h.Head.Right - h.Head.Left + 1 <= 1.9 * _s && Ledgered(h.Head)).Select(h => h.Head).ToList();
    }

    /// <summary>Whether a head sits on or next to the staff, or has the first ledger line between it and the staff (a letter of a section
    /// name above the staff is a ring too, but nothing joins it to the lines).</summary>
    private bool Ledgered(Head head)
    {
        var centre = (head.Top + head.Bottom) / 2.0;
        if (centre >= _staff.Top - 0.7 * _s && centre <= _staff.Bottom + 0.7 * _s) return true;
        var ledger = (int)Math.Round(centre < _staff.Top ? _staff.Top - _s : _staff.Bottom + _s);
        for (var y = Math.Max(0, ledger - 2); y <= Math.Min(_page.Height - 1, ledger + 2); y++)
        {
            // The ledger line runs under the head and a little past it (its faint ends may fall short of the margin).
            int from = Math.Max(0, (int)(head.Left - 0.2 * _s)), to = Math.Min(_page.Width - 1, (int)(head.Right + 0.2 * _s));
            if (Enumerable.Range(from, to - from + 1).Count(x => _page.At(x, y) <= _page.LineLevel) >= 0.85 * (to - from + 1)) return true;
        }
        return false;
    }

    /// <summary>Heads the trained net (HeadNet) proposes where the shape test found none, on a flattened page (a hand's staff; a printed page's
    /// heads all pass the shape test, and there the net's guesses at beam ends and flags only add notes): thinner patches of ink (a head drawn
    /// small, flat or broken by a line) that the net calls a filled head with 0.8 or more. A proposed head still needs its stem (ReadNotes).</summary>
    private IEnumerable<Head> Proposed(List<Head> found)
    {
        if (!_page.Tracked || HeadNet.Load() is not { } net) yield break;
        foreach (var head in HeadPatches(0.45, 0.35))
        {
            if (found.Any(f => f.Left <= head.Right && head.Left <= f.Right && f.Top <= head.Bottom && head.Top <= f.Bottom)) continue;
            if (head.Right - head.Left + 1 > 1.9 * _s || head.Bottom - head.Top + 1 > 1.3 * _s) continue;
            var p = net.Probabilities(HeadNet.Patch(_page, head.CentreX, (head.Top + head.Bottom) / 2.0, _s));
            if (p[HeadNet.Filled] >= 0.8) yield return head;
        }
    }

    /// <summary>Patches of pixels whose ink runs 0.7 to 3 spacings across and 0.55 to 1.6 down (a filled head; beams are thinner, stems narrower).</summary>
    private List<Head> HeadPatches(double across = 0.7, double down = 0.55)
    {
        var core = new bool[_w * _h];
        for (var i = 0; i < core.Length; i++)
            core[i] = _across[i] >= across * _s && _across[i] <= 3 * _s && _down[i] >= down * _s && _down[i] <= 1.6 * _s;
        var heads = new List<Head>();
        var stack = new Stack<int>();
        for (var i = 0; i < core.Length; i++)
        {
            if (!core[i]) continue;
            int left = _w, right = -1, top = _h, bottom = -1;
            core[i] = false;
            stack.Push(i);
            while (stack.Count > 0)
            {
                var at = stack.Pop();
                int x = at % _w, y = at / _w;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                foreach (var n in new[] { at - 1, at + 1, at - _w, at + _w })
                {
                    if (n < 0 || n >= core.Length || !core[n] || Math.Abs(n % _w - x) > 1) continue;
                    core[n] = false;
                    stack.Push(n);
                }
            }
            var head = new Head(_x0 + left, _y0 + top, _x0 + right, _y0 + bottom);
            if (right - left + 1 >= 0.4 * _s && bottom - top + 1 >= 0.25 * _s && !InHeader(head.CentreX)) heads.Add(head);
        }
        return heads;
    }

    /// <summary>The longest thin vertical run beside or through the head that is at least 2.5 spacings long (1.6 into a beam) and reaches 0.8 beyond it.</summary>
    private (int X, int Y0, int Y1, bool Up)? Stem(Head head)
    {
        (int X, int Y0, int Y1, bool Up)? best = null;
        for (var x = (int)(head.Left - 0.3 * _s); x <= head.Right + 0.3 * _s; x++)
            foreach (var y in new[] { head.Top, (head.Top + head.Bottom) / 2, head.Bottom })
            {
                if (!Glyph(x, y)) continue;
                int a = Walk(x, y, -1), b = Walk(x, y, 1);
                int above = head.Top - a, below = b - head.Bottom;
                // A stem ending in a beam may be short (a high note under a sloping beam); a free one is at least 2.5 spacings long. The
                // beam (1.2 spacings of ink across) is looked for in the stem's last 0.6 spacing: a steep beam meets the stem's end in a corner only.
                var beamed = Enumerable.Range(1, Math.Max(1, (int)(0.6 * _s))).Any(d => Across(x, above > below ? a + d : b - d) >= 1.2 * _s);
                if (b - a < (beamed ? 1.6 : 2.5) * _s || Math.Max(above, below) < 0.8 * _s) continue;
                // Thin somewhere between the head and the far end (beams and a chord's other heads cross a stem): a stem, not a thick patch.
                var probes = above > below ? new[] { head.Top - (int)(0.4 * _s), (a + head.Top) / 2, a + (int)(0.1 * _s) }
                    : new[] { head.Bottom + (int)(0.4 * _s), (b + head.Bottom) / 2, b - (int)(0.1 * _s) };
                if (probes.All(y2 => Across(x, y2) > 0.4 * _s)) continue;
                if (best is null || b - a > best.Value.Y1 - best.Value.Y0) best = (x, a, b, above > below);
            }
        return best;
    }

    /// <summary>Stem ink at (x, y): glyph ink, or a stem that leans across two columns (a hand's stem, or one turned level with its page), each
    /// grey but together as dark as glyph ink and a fifth more (a staff line's two grey pixels are not).</summary>
    private bool StemInk(int x, int y)
    {
        if (!Inside(x, y)) return false;
        if (_page.IsGlyph(x, y)) return true;
        int Cover(int px) => Inside(px, y) ? Math.Max(0, _page.Paper - _page.At(px, y)) : 0;
        var least = 1.2 * (_page.Paper - _page.GlyphLevel);
        return Cover(x) + Cover(x + 1) >= least || Cover(x - 1) + Cover(x) >= least;
    }

    /// <summary>The far row of the stem ink run from (x, y) going <paramref name="step"/> (-1 up, 1 down); the run may lean a column at a
    /// time, up to a quarter of a spacing from <paramref name="x"/>.</summary>
    private int Walk(int x, int y, int step)
    {
        var drift = Math.Max(1, (int)(0.25 * _s));
        var at = x;
        while (true)
        {
            var next = y + step;
            if (StemInk(at, next)) { y = next; continue; }
            if (Math.Abs(at - 1 - x) <= drift && StemInk(at - 1, next)) { at--; y = next; continue; }
            if (Math.Abs(at + 1 - x) <= drift && StemInk(at + 1, next)) { at++; y = next; continue; }
            return y;
        }
    }

    /// <summary>Whether the ink at (x, y) is a patch no bigger than a dot (a dotted note's dot beside a short stem is not a beam).</summary>
    private bool Dot(int x, int y)
    {
        var label = _blobs.LabelAt(x, y);
        return label != 0 && _blobs.Blobs.Any(b => b.Label == label && b.Width <= 0.6 * _s && b.Height <= 0.6 * _s);
    }

    /// <summary>Beams or flags at the stem's far end: the most ink bars (0.2 to 1 spacing thick) met by a column 0.25, 0.45 or 0.7 spacings either side,
    /// within 2.2 spacings of the end and clear of the heads.</summary>
    private int Beams(int stemX, int far, bool up, int headEdge)
    {
        int from = up ? far - (int)(0.2 * _s) : Math.Max(far - (int)(2.2 * _s), headEdge + (int)(0.3 * _s));
        int to = up ? Math.Min(far + (int)(2.2 * _s), headEdge - (int)(0.3 * _s)) : far + (int)(0.2 * _s);
        var most = 0;
        foreach (var dx in new[] { -0.7, -0.45, -0.25, 0.25, 0.45, 0.7 })   // 0.25: a flag is narrow
        {
            var x = (int)Math.Round(stemX + dx * _s);
            var count = 0;
            for (var y = from; y <= to; y++)
            {
                if (!Glyph(x, y)) continue;
                var length = Down(x, y);
                if (length >= 0.2 * _s && length <= 1.0 * _s && !Dot(x, y)) count++;
                y += Math.Max(0, length - 1);
            }
            most = Math.Max(most, count);
        }
        return most;
    }

    /// <summary>Augmentation dots: small round patches 0.1 to 1.3 spacings right of the heads, level with them (a head on a line has its dot in the space above).</summary>
    private int Dots(int right, int top, int bottom)
    {
        var dots = _blobs.Blobs.Count(b => b.Width >= 0.2 * _s && b.Width <= 0.6 * _s && b.Height >= 0.2 * _s && b.Height <= 0.6 * _s
            && b.Pixels >= 0.5 * b.Width * b.Height && b.Left >= right + 0.1 * _s && b.Left <= right + 1.3 * _s
            && b.CentreY >= top - 0.7 * _s && b.CentreY <= bottom + 0.2 * _s);
        return Math.Min(dots, 1);
    }

    /// <summary>Rests: a solid block hanging from the second line (whole) or sitting on the middle line (half); hole-free patches inside the
    /// staff told by height and their thick spots (quarter: zigzag, eighth: one hook, sixteenth: two hooks).</summary>
    private void ReadRests()
    {
        var holeFree = new HashSet<int>();
        foreach (var b in _blobs.Blobs)
        {
            if (InHeader(b.CentreX) || b.CentreY < _staff.Top - 0.5 * _s || b.CentreY > _staff.Bottom + 0.5 * _s) continue;
            double w = b.Width / _s, h = b.Height / _s;
            if (w is >= 0.8 and <= 1.6 && h is >= 0.3 and <= 0.75 && b.Pixels >= 0.8 * b.Width * b.Height)
            {
                if (Math.Abs(b.Top - _staff.Ys[1]) <= 0.3 * _s) _result.Rests.Add((b.CentreX, 1, b.CentreY));
                else if (Math.Abs(b.Bottom - _staff.Ys[2]) <= 0.3 * _s) _result.Rests.Add((b.CentreX, 2, b.CentreY));
                continue;
            }
            if (w is < 0.6 or > 1.3 || h is < 1.2 or > 3.0 || RasterGlyphs.Features(_page, _blobs, b).Holes > 0) continue;
            if (_result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 0.8 * _s)) continue;
            var spots = ThickSpots(b);
            // A quarter rest zigzags: its rows swing right and left again at least twice (a thin one shows no thick spots).
            var value = h >= 1.9 && h <= 2.9 && (spots >= 3 || Turns(b) >= 2) ? 4 : h <= 2.2 && spots == 1 ? 8 : h >= 2.2 && spots == 2 ? 16 : 0;
            if (value > 0) _result.Rests.Add((b.CentreX, value, b.CentreY));
        }
    }

    /// <summary>How often the middle of a patch's rows changes direction across (by at least 0.15 spacings each way).</summary>
    private int Turns(RasterBlob b)
    {
        int turns = 0, direction = 0;
        double? anchor = null;
        for (var y = b.Top; y <= b.Bottom; y++)
        {
            var xs = Enumerable.Range(b.Left, b.Width).Where(x => _blobs.LabelAt(x, y) == b.Label).ToList();
            if (xs.Count == 0) continue;
            var mid = xs.Average();
            if (anchor is null) { anchor = mid; continue; }
            var move = mid - anchor.Value;
            if (Math.Abs(move) < 0.15 * _s) continue;
            var now = Math.Sign(move);
            if (direction != 0 && now != direction) turns++;
            direction = now;
            anchor = mid;
        }
        return turns;
    }

    /// <summary>Groups of rows of a patch that hold a pixel whose ink runs at least 0.3 spacings both ways.</summary>
    private int ThickSpots(RasterBlob b)
    {
        int groups = 0, last = -2;
        for (var y = b.Top; y <= b.Bottom; y++)
        {
            var thick = false;
            for (var x = b.Left; x <= b.Right && !thick; x++)
                thick = _blobs.LabelAt(x, y) == b.Label && Across(x, y) >= 0.3 * _s && Down(x, y) >= 0.3 * _s;
            if (!thick) continue;
            if (y - last > 1) groups++;
            last = y;
        }
        return groups;
    }

    /// <summary>Tuplet-number candidates: digit-sized patches outside the staff, beyond a nearby stem's end (within 3 spacings of it) and not
    /// at a bar line (bar numbers), with the bracket either side of them (a thin run of ink level with the number) as their range, else the
    /// 1.2 spacings around them.</summary>
    private void ReadMarks(List<RasterVertical> bars)
    {
        foreach (var b in _blobs.Blobs)
        {
            if (b.Height < 0.6 * _s || b.Height > 1.4 * _s || b.Width < 0.35 * _s || b.Width > 1.0 * _s) continue;
            if (b.Bottom > _staff.Top - 0.3 * _s && b.Top < _staff.Bottom + 0.3 * _s) continue;
            if (bars.Any(v => b.Left - v.X >= -0.2 * _s && b.Left - v.X <= 1.5 * _s)) continue;
            if (!_result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 3.5 * _s && (n.Up ? b.Bottom < n.Far && b.Bottom > n.Far - 3 * _s : b.Top > n.Far && b.Top < n.Far + 3 * _s)))
                continue;
            double from = b.CentreX - 1.2 * _s, to = b.CentreX + 1.2 * _s;
            for (var y = (int)(b.CentreY - 0.4 * _s); y <= b.CentreY + 0.4 * _s; y++)
            {
                var left = Bracket(b.Left - 1, y, -1);
                var right = Bracket(b.Right + 1, y, 1);
                if (left is { } l && right is { } r && r - l > 2.5 * _s) { from = Math.Min(from, l); to = Math.Max(to, r); }
            }
            _result.Marks.Add(new RasterMark(Features(b), from, to));
        }
    }

    /// <summary>The far end of a bracket line that starts within 0.6 spacings of <paramref name="x"/> going in <paramref name="direction"/>, or null.</summary>
    private int? Bracket(int x, int y, int direction)
    {
        var gap = 0;
        while (!Glyph(x, y) && gap++ < 0.6 * _s) x += direction;
        if (!Glyph(x, y) || Down(x, y) > 0.3 * _s) return null;
        while (Glyph(x + direction, y)) x += direction;
        return x;
    }
}
