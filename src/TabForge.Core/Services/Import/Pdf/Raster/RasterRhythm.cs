namespace TabForge.Services.Import;

/// <summary>A note column of a notation staff in pixels: its x (the heads' centre), written value (1 ... 32, 0 = not read), dots, head count
/// and the far end of its stem; the heads' top and bottom (pitch, on a staff with no tab) when they were found.</summary>
internal sealed record RasterNote(double X, int Denominator, int Dots, int Heads, double Far, bool Up, (double Top, double Bottom)[]? HeadSpans = null)
{
    /// <summary>A head kept on weaker evidence (a ring beyond the staff with no ledger line found): its pitch is unsure.</summary>
    public bool Doubtful { get; init; }
    /// <summary>RhythmNet's probability of each value (its classes), when the network read the note.</summary>
    public float[]? Odds { get; init; }
}

/// <summary>A digit-sized mark beside the stems (a tuplet number, once read) and the x range of its bracket (or of the note under it).</summary>
internal sealed record RasterMark(DigitFeatures Features, double From, double To);

/// <summary>Stacked time-signature digits (left to right per row) at an x, waiting to be read.</summary>
internal sealed record RasterSignature(double X, List<DigitFeatures> Top, List<DigitFeatures> Bottom);

/// <summary>What one notation staff of a page picture says about rhythm, in pixels.</summary>
internal sealed class RasterNotation
{
    public List<RasterNote> Notes { get; } = new();
    /// <summary>Rests: x, value and the centre's y (in two-voice writing the upper voice's rests sit high, the lower's low).</summary>
    public List<(double X, int Denominator, double Y, int Dots)> Rests { get; } = new();
    public List<RasterMark> Marks { get; } = new();
    public List<RasterSignature> Signatures { get; } = new();
    /// <summary>The x of each accent (a ">" over a note).</summary>
    public List<double> Accents { get; } = new();
}

// Owns: reading rhythm from a notation staff in a page picture: filled note heads (thick ink 0.55 to 1.6 line spacings tall, and on a
//   flattened hand-ruled page thinner patches the trained HeadNet calls a head), their stem (which may lean a column at a time),
//   the beams or flags at the stem's far end, augmentation dots, rests (whole and half blocks, quarter, eighth and sixteenth rest shapes),
//   tuplet-number candidates with their brackets, time-signature digits (or a common-time C), the header a note or rest is not read in,
//   the glyph level of a staff printed in grey, chord heads a third apart as one column, and notes nearer another notation staff left to it;
//   a stem drawn as a thin grey line (looked for when no other is found), and a sharp, natural or flat patch is no rest.
// Does not own: the staves (RasterPage), the lines' dark stretches (RasterLines), reading the digits (DigitClassifier) or the signs' shapes (RasterPitch).
// Tests: PdfRasterImportTests, RasterPianoRuleTests, RasterSignRuleTests.
/// <summary>Notation-staff geometry of TabForge's own score pages, every distance scaled by the staff's line spacing.</summary>
internal sealed class RasterRhythm
{
    private readonly RasterPage _page;
    private readonly RasterStaff _staff;
    private readonly double _s;
    private readonly int _x0, _y0, _w, _h;
    private readonly int? _level;   // the glyph level, when the staff's glyphs are grey (else the page's)
    private readonly RasterLines? _dark;   // the stretches of the staff's lines as dark as its glyphs
    private readonly bool[] _ink;   // glyph ink, with those lines left out where no stroke crosses them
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
        _dark = RasterLines.Dark(page, staff);
        _level = GreyLevel(page, staff);
        _ink = new bool[Math.Max(0, _w * _h)];
        for (var i = 0; i < _ink.Length; i++) _ink[i] = RasterLines.Ink(page, _dark, _x0 + i % _w, _y0 + i / _w, _level);
        _across = new ushort[_ink.Length];
        _down = new ushort[_across.Length];
        for (var y = 0; y < _h; y++) Runs(y * _w, 1, _w, _across);
        for (var x = 0; x < _w; x++) Runs(x, _w, _h, _down);
        _blobs = new RasterBlobs(page, _x0, _y0, _x0 + _w, _y0 + _h, _level, _dark?.Staff);
    }

    /// <summary>The glyph level of a staff printed in grey with black lines and stems (a faded copy whose heads are far lighter than the page's
    /// darkest ink): a level near the paper's, when the staff holds more grey ink than dark (its lines left out); else null, the page's.</summary>
    private static int? GreyLevel(RasterPage page, RasterStaff staff)
    {
        var s = staff.Spacing;
        int x0 = Math.Max(0, (int)staff.Left), x1 = Math.Min(page.Width, (int)staff.Right);
        int y0 = Math.Max(0, (int)(staff.Top - 2 * s)), y1 = Math.Min(page.Height, (int)(staff.Bottom + 2 * s));
        int pale = page.GlyphLevel + (page.Paper - page.GlyphLevel) / 3, level = page.Paper - (page.Paper - page.GlyphLevel) / 4;
        var near = page.LineThickness / 2.0 + 1;
        long dark = 0, grey = 0;
        for (var y = y0; y < y1; y++)
        {
            if (staff.Ys.Any(line => Math.Abs(y - line) <= near)) continue;
            for (var x = x0; x < x1; x++)
            {
                var v = page.At(x, y);
                if (v <= page.GlyphLevel) dark++;
                else if (v >= pale && v < level) grey++;
            }
        }
        return grey > 1.5 * dark && grey >= 8 * s * s ? level : null;
    }

    /// <summary>Reads <paramref name="staff"/>; the band searched stops at <paramref name="minY"/> and <paramref name="maxY"/> (the neighbouring staves).
    /// A note whose heads all belong to another notation staff of <paramref name="staves"/> is that staff's (the bands overlap): see <see cref="Theirs"/>.</summary>
    public static RasterNotation Read(RasterPage page, RasterStaff staff, double minY, double maxY, ImportContext context,
        IReadOnlyList<RasterStaff>? staves = null, RhythmNet? net = null)
    {
        var reader = new RasterRhythm(page, staff, minY, maxY);
        if (reader._w <= 0 || reader._h <= 0) return reader._result;
        context.Check();
        if (RasterPitch.Clef(reader._blobs, staff) is { Found: true } clef) reader._clefRight = clef.Right;
        reader.ReadSignatures();
        reader.ReadNotes();
        var others = staves?.Where(s => !s.IsTab && s != staff).ToList() ?? new List<RasterStaff>();
        reader._result.Notes.RemoveAll(n => n.HeadSpans is { Length: > 0 } spans && spans.All(h => others.Any(o => Theirs(page, o, staff, n.X, (h.Top + h.Bottom) / 2))));
        // The value network, where it is sure, reads each note's value and dots from the column round it (beams, flags, hollow heads, dots).
        if (net is not null)
            for (var i = 0; i < reader._result.Notes.Count; i++)
            {
                var n = reader._result.Notes[i];
                var odds = net.Probabilities(RhythmNet.Patch(page, staff, n.X, n.Up, n.Far));
                var best = Enumerable.Range(0, RhythmNet.Outputs).MaxBy(k => odds[k]);
                reader._result.Notes[i] = n = n with { Odds = odds };
                if (odds[best] < RhythmSure) continue;
                var (denominator, dots) = RhythmNet.Value(best);
                reader._result.Notes[i] = n with { Denominator = denominator, Dots = dots };
            }
        context.Check();
        reader.ReadRests();
        reader.ReadMarks(page.Verticals);
        reader.ReadAccents();
        return reader._result;
    }

    /// <summary>The least probability at which <see cref="RhythmNet"/> overrules a note's read value (chosen on the training songs).</summary>
    private const float RhythmSure = 0.97f;

    /// <summary>Whether a head at (x, y) read for <paramref name="mine"/> belongs to <paramref name="other"/>: never when it sits on or next to
    /// mine; else when only the other staff has the ledger lines its height needs (a piano's chord below the treble staff hangs on the
    /// treble's ledger lines however near the bass staff it comes); else when it lies nearer the other staff.</summary>
    internal static bool Theirs(RasterPage page, RasterStaff other, RasterStaff mine, double x, double y)
    {
        static double Gap(RasterStaff s, double y) => y < s.Top ? s.Top - y : y > s.Bottom ? y - s.Bottom : 0;
        var own = RasterPitch.Ledgers(page, mine, x, y);
        if (own.Needed == 0) return false;
        var their = RasterPitch.Ledgers(page, other, x, y);
        bool fitsMine = own.Found == own.Needed, fitsTheirs = their.Found == their.Needed;
        return fitsMine != fitsTheirs ? fitsTheirs : Gap(other, y) < Gap(mine, y);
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

    private bool Glyph(int at) => _ink[at];
    private bool Glyph(int x, int y) => Inside(x, y) && _ink[(y - _y0) * _w + x - _x0];
    private bool Inside(int x, int y) => x >= _x0 && y >= _y0 && x < _x0 + _w && y < _y0 + _h;
    // Outside the region read (a probe past a crowded page's edge) there is no ink.
    private int Across(int x, int y) => Inside(x, y) ? _across[(y - _y0) * _w + x - _x0] : 0;
    private int Down(int x, int y) => Inside(x, y) ? _down[(y - _y0) * _w + x - _x0] : 0;

    private double _clefRight;
    private readonly HashSet<Head> _doubtful = new();

    /// <summary>Within the clef (which may reach past two spacings into the staff), left of a time signature at the staff's start (among the
    /// key's accidentals), or beside any time signature.</summary>
    private bool InHeader(double x) => x < HeaderEnd || _result.Signatures.Any(sig => Math.Abs(x - sig.X) < 1.5 * _s || x < sig.X && sig.X <= HeaderEnd + 8 * _s);

    private double HeaderEnd => Math.Max(_staff.Left + 2 * _s, _clefRight);

    /// <summary>Digit-sized patches 1.4 to 2.4 spacings tall inside the staff: those above the middle line are numerators, below denominators, paired by x.
    /// The digits are looked for with the staff lines as ink first (a digit's stroke along a line stays whole), then with them left out.</summary>
    private void ReadSignatures()
    {
        var middle = (_staff.Top + _staff.Bottom) / 2;
        var plain = new RasterBlobs(_page, _x0, _y0, _x0 + _w, _y0 + _h);
        Pair(plain, plain.Blobs.Where(Digit).OrderBy(b => b.Left).ToList());
        if (_result.Signatures.Count > 0) return;
        // A numerator printed touching its denominator at the middle line is one patch the staff's height: it is cut along that line. A note
        // as tall (a head on a stem) holds a head's solid ink, or one of its halves is only a stem; a thick bar line is narrower. At the staff's
        // start (after the clef and key) the patch may begin lower: a bold numerator's stem alone touching the denominator (LilyPond's 4/4).
        var half = _page.LineThickness / 2.0 + 0.5;
        var middle0 = middle;
        bool Joined(RasterBlob b) => Math.Abs(b.Top - _staff.Top) <= 0.4 * _s
            || b.Left <= HeaderEnd + 8 * _s && b.Height >= 2.4 * _s && b.Top <= middle0 - 0.5 * _s;
        bool Cut(RasterBlob b) => b.Height >= 2.4 * _s && b.Height <= 4.6 * _s && b.Width >= 0.9 * _s && b.Width <= 1.8 * _s
            && b.Left >= _staff.Left + 2.5 * _s && Joined(b) && Math.Abs(b.Bottom - _staff.Bottom) <= 0.4 * _s && !Solid(b);
        var patches = _blobs.Blobs.SelectMany(b => Cut(b)
            ? new[] { b with { Bottom = (int)Math.Floor(middle - half) }, b with { Top = (int)Math.Ceiling(middle + half) } } : new[] { b })
            .Where(b => InkWidth(b) >= 0.6 * _s).ToList();
        // The upper half of a cut patch too short for a digit is part of a numerator in pieces: that numerator is not read (its pieces read as
        // another digit). Only cut halves count: a numerator's own bit split off by a staff line is not one.
        var pieces = _blobs.Blobs.Where(Cut).Select(b => b with { Bottom = (int)Math.Floor(middle - half) }).Where(b => !Digit(b)).ToList();
        Pair(_blobs, patches.Where(Digit).OrderBy(b => b.Left).ToList(), pieces);
        if (_result.Signatures.Count == 0 && CommonTime() is { } c) _result.Signatures.Add(new RasterSignature(c.Left, new(), new()));
    }

    private bool Digit(RasterBlob b) => b.Height >= 1.4 * _s && b.Height <= 2.4 * _s && b.Width >= 0.6 * _s && b.Width <= 1.8 * _s
        && b.Top >= _staff.Top - 0.4 * _s && b.Bottom <= _staff.Bottom + 0.4 * _s;

    /// <summary>Numerators (above the middle line) paired with the denominators under them, read from <paramref name="blobs"/>.</summary>
    private void Pair(RasterBlobs blobs, List<RasterBlob> digits, List<RasterBlob>? pieces = null)
    {
        var middle = (_staff.Top + _staff.Bottom) / 2;
        DigitFeatures Features(RasterBlob b) => RasterGlyphs.Features(_page, blobs, b);
        foreach (var top in digits.Where(b => b.CentreY < middle))
        {
            if (_result.Signatures.Any(sig => Math.Abs(sig.X - top.Left) < 2 * _s)) continue;
            // A numerator stands over a denominator: a flat of the key just before the signature is as tall as a digit but has nothing under it.
            if (!digits.Any(b => b.CentreY >= middle && b.Right >= top.Left && b.Left <= top.Right)) continue;
            var row = digits.Where(b => b.CentreY < middle && b.Left >= top.Left && b.Left - top.Left < 2.5 * _s).ToList();
            var bottom = digits.Where(b => b.CentreY >= middle && b.Right >= top.Left - 0.5 * _s && b.Left <= row[^1].Right + 0.5 * _s).ToList();
            if (bottom.Count == 0) continue;
            var broken = pieces?.Any(p => row.Any(r => p.Left <= r.Right && p.Right >= r.Left)) == true;
            _result.Signatures.Add(new RasterSignature(top.Left, broken ? new() : row.Select(Features).ToList(), bottom.Select(Features).ToList()));
        }
    }

    /// <summary>A common-time C just after the clef and key: two spacings tall on the middle line, with no hole, its arcs running across
    /// its top and bottom rows and its middle row inked only at the left (a quarter rest's top and foot are short strokes). It is kept as a
    /// signature with no digits (none is read, so 4/4 is assumed and flagged), and nothing beside it is read as a rest or a note.</summary>
    private RasterBlob? CommonTime()
    {
        var middle = (_staff.Top + _staff.Bottom) / 2;
        foreach (var b in _blobs.Blobs.Where(b => b.Left >= _clefRight && b.Left <= HeaderEnd + 8 * _s).OrderBy(b => b.Left))
        {
            if (b.Height < 1.6 * _s || b.Height > 2.6 * _s || b.Width < 1.0 * _s || b.Width > 2.0 * _s || Math.Abs(b.CentreY - middle) > 0.4 * _s) continue;
            if (RasterGlyphs.Features(_page, _blobs, b).Holes > 0) continue;
            (int From, int To)? Span(int y0, int y1)
            {
                int left = int.MaxValue, right = -1;
                for (var y = y0; y <= y1; y++)
                    for (var x = b.Left; x <= b.Right; x++)
                        if (_blobs.LabelAt(x, y) == b.Label) { left = Math.Min(left, x); right = Math.Max(right, x); }
                return right < 0 ? null : (left, right);
            }
            var band = Math.Max(1, b.Height / 5);
            if (Span(b.Top, b.Top + band) is not { } top || Span(b.Bottom - band, b.Bottom) is not { } foot
                || Span((int)b.CentreY - 1, (int)b.CentreY + 1) is not { } waist) continue;
            if (top.To - top.From >= 0.6 * b.Width && foot.To - foot.From >= 0.6 * b.Width && waist.To <= b.Left + 0.45 * b.Width) return b;
        }
        return null;
    }

    /// <summary>Whether a patch holds a head's solid ink (0.6 of a spacing squared of pixels whose ink runs head-wide both ways; a bold digit
    /// has about half that).</summary>
    private bool Solid(RasterBlob b)
    {
        var count = 0;
        for (var y = b.Top; y <= b.Bottom; y++)
            for (var x = b.Left; x <= b.Right; x++)
                if (_blobs.LabelAt(x, y) == b.Label && Across(x, y) >= 0.7 * _s && Down(x, y) is var d && d >= 0.55 * _s && d <= 1.6 * _s) count++;
        return count >= 0.6 * _s * _s;
    }

    /// <summary>How wide a patch's own ink is within its rows (a patch cut in two keeps its whole width in its box).</summary>
    private int InkWidth(RasterBlob b)
    {
        int left = int.MaxValue, right = -1;
        for (var y = b.Top; y <= b.Bottom; y++)
            for (var x = b.Left; x <= b.Right; x++)
                if (_blobs.LabelAt(x, y) == b.Label) { left = Math.Min(left, x); right = Math.Max(right, x); }
        return right - left + 1;
    }

    private sealed record Head(int Left, int Top, int Right, int Bottom)
    {
        public double CentreX => (Left + Right) / 2.0;
    }

    /// <summary>Filled heads (patches of thick ink) grouped by the stem they hang on; each stem is one note column.</summary>
    private void ReadNotes()
    {
        var heads = HeadPatches();
        heads.AddRange(Proposed(heads));
        heads.AddRange(CrossHeads(heads));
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
        foreach (var (stemX, y0, y1, _, all) in columns)
        {
            // A thin patch at the stem's end with the heads far off at the other end is a beam's stub (a sixteenth's hook), not a head.
            bool Stub(Head h) => h.Bottom - h.Top + 1 < 0.6 * _s && Math.Min(h.Top - y0, y1 - h.Bottom) <= 0.8 * _s
                && all.Any(o => Math.Abs((o.Top + o.Bottom) - (h.Top + h.Bottom)) >= 3 * _s);
            var group = all.Where(h => !Stub(h)).ToList();
            if (group.Count == 0) continue;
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
            if (OtherVoice(group, stemX, up) is { } other) _result.Notes.Add(other);
        }
        ReadHollowNotes();
        _result.Notes.Sort((a, b) => a.X.CompareTo(b.X));
    }

    /// <summary>The other voice's note on a head its stem shares (two voices a step or a third apart touch in one patch): a stem leaving
    /// the far head the other way from its other edge, starting at the head and at least 2.5 spacings long. It takes that one head.</summary>
    private RasterNote? OtherVoice(List<Head> group, int stemX, bool up)
    {
        var head = up ? group.MaxBy(h => h.Bottom)! : group.MinBy(h => h.Top)!;
        var edge = up ? head.Left : head.Right;
        if (Math.Abs(edge - stemX) < 0.5 * _s) return null;
        var inside = up ? head.Bottom - (int)(0.2 * _s) : head.Top + (int)(0.2 * _s);
        for (var x = (int)(edge - 0.2 * _s); x <= edge + 0.2 * _s; x++)
        {
            if (!Glyph(x, inside)) continue;
            int a = Walk(x, inside, -1), b = Walk(x, inside, 1);
            if (up ? a < head.Top - 0.3 * _s || b - head.Bottom < 2.5 * _s : b > head.Bottom + 0.3 * _s || head.Top - a < 2.5 * _s) continue;
            if (Across(x, up ? (head.Bottom + b) / 2 : (a + head.Top) / 2) > 0.4 * _s) continue;
            double from = up ? Math.Max(head.Top, head.Bottom - 1.1 * _s) : head.Top, to = up ? head.Bottom : Math.Min(head.Bottom, head.Top + 1.1 * _s);
            var far = up ? b : a;
            return new RasterNote(head.CentreX, 4 << Math.Min(Beams(x, far, !up, up ? head.Bottom : head.Top), 3), Dots(head.Right, (int)from, (int)to), 1, far, !up,
                new[] { (from, to) });
        }
        return null;
    }

    private static (double Top, double Bottom)[] Spans(List<Head> heads) => heads.Select(h => ((double)h.Top, (double)h.Bottom)).OrderBy(h => h.Item1).ToArray();

    /// <summary>Half notes (a hollow head on a stem) and whole notes (a hollow head alone); a chord's heads share the stem or the x.</summary>
    private void ReadHollowNotes()
    {
        var columns = new List<(int StemX, int Y0, int Y1, double X, List<Head> Heads)>();
        foreach (var head in HollowHeads())
        {
            var stem = Stem(head);
            // A flat's bowl is a ring with a stem rising from its bottom at its left side (a half note's up stem stands at its right, and a
            // chord's stem runs on past a head set beside it).
            if (stem is { Up: true } flat && flat.X <= head.Left + 0.25 * _s && flat.Y1 <= head.Bottom + 0.6 * _s) continue;
            var doubtful = !Ledgered(head);
            if (doubtful && stem is null) continue;
            if (doubtful) _doubtful.Add(head);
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
                stemmed ? (up ? y0 : y1) : (top + bottom) / 2.0, up, Spans(group)) { Doubtful = group.Any(_doubtful.Contains) });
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
                if (!Joined(x, y, (right, y), (cx, top), (cx, bottom))) continue;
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
            && h.Head.Right - h.Head.Left + 1 <= 1.9 * _s && (Ledgered(h.Head) || Near(h.Head))).Select(h => h.Head).ToList();
    }

    /// <summary>A ring within two spacings of the staff with no ledger line found (a drawing may leave its ledger lines out): kept only with a
    /// stem, and its note marked doubtful.</summary>
    private bool Near(Head head)
    {
        var centre = (head.Top + head.Bottom) / 2.0;
        return centre >= _staff.Top - 2.1 * _s && centre <= _staff.Bottom + 2.1 * _s;
    }

    /// <summary>Whether the region points <paramref name="to"/> are ink joined (8-connected) to (<paramref name="x"/>, <paramref name="y"/>)
    /// within the box around them all and a pixel more: staff lines left out (a ring on a line is still one patch), and grey ink counted
    /// (a small picture's thin ring is grey where it curves).</summary>
    private bool Joined(int x, int y, params (int X, int Y)[] to)
    {
        int left = to.Min(p => p.X), right = to.Max(p => p.X), top = to.Min(p => p.Y), bottom = to.Max(p => p.Y);
        left = Math.Max(0, Math.Min(left, x) - 1); right = Math.Min(_w - 1, Math.Max(right, x) + 1);
        top = Math.Max(0, Math.Min(top, y) - 1); bottom = Math.Min(_h - 1, Math.Max(bottom, y) + 1);
        int bw = right - left + 1, bh = bottom - top + 1;
        var seen = new bool[bw * bh];
        var stack = new Stack<(int, int)>();
        var lines = RasterLines.All(_page, _staff);
        bool Dark(int px, int py) => RasterLines.Ink(_page, lines, _x0 + px, _y0 + py, _page.LineLevel);
        if (!Dark(x, y)) return false;
        seen[(y - top) * bw + x - left] = true;
        stack.Push((x, y));
        while (stack.Count > 0)
        {
            var (px, py) = stack.Pop();
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = px + dx, ny = py + dy;
                    if (nx < left || nx > right || ny < top || ny > bottom || seen[(ny - top) * bw + nx - left] || !Dark(nx, ny)) continue;
                    seen[(ny - top) * bw + nx - left] = true;
                    stack.Push((nx, ny));
                }
        }
        return to.All(p => seen[(p.Y - top) * bw + p.X - left]);
    }

    /// <summary>Whether a head sits on or next to the staff, or has the outermost ledger line its height needs (a letter of a section
    /// name above the staff is a ring too, but nothing joins it to the lines).</summary>
    private bool Ledgered(Head head)
    {
        var centre = (head.Top + head.Bottom) / 2.0;
        if (centre >= _staff.Top - 0.7 * _s && centre <= _staff.Bottom + 0.7 * _s) return true;
        // The outermost ledger line the head needs: on it, or just inside it (a beam crossing nearer the staff is no ledger of a far head).
        var lines = Math.Max(1, Math.Floor((centre < _staff.Top ? _staff.Top - centre : centre - _staff.Bottom) / _s + 0.1));
        var ledger = (int)Math.Round(centre < _staff.Top ? _staff.Top - lines * _s : _staff.Bottom + lines * _s);
        for (var y = Math.Max(0, ledger - 2); y <= Math.Min(_page.Height - 1, ledger + 2); y++)
        {
            // The ledger line runs under the head and a little past it (its faint ends may fall short of the margin); it shows on both sides
            // just outside the head (a letter's crossbar stops at its edges).
            int from = Math.Max(0, (int)(head.Left - 0.2 * _s)), to = Math.Min(_page.Width - 1, (int)(head.Right + 0.2 * _s));
            if (Enumerable.Range(from, to - from + 1).Count(x => _page.At(x, y) <= _page.LineLevel) >= 0.85 * (to - from + 1)
                && _page.At(Math.Max(0, head.Left - 2), y) <= _page.LineLevel && _page.At(Math.Min(_page.Width - 1, head.Right + 2), y) <= _page.LineLevel) return true;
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

    /// <summary>Dead notes' cross heads (an X a head wide and tall at a line or space, the staff's own lines or ledger heights): ink along both
    /// diagonals and at the middle, paper straight over and under the middle; one per run of columns, clear of the heads found.</summary>
    private static readonly double[] Diagonals = { 0.2, 0.38 };

    private List<Head> CrossHeads(List<Head> found)
    {
        var heads = new List<Head>();
        var half = _s / 2;
        bool Ink(double x, double y) => Glyph((int)Math.Round(x), (int)Math.Round(y));
        for (var step = -10; step <= 18; step++)
        {
            var cy = _staff.Top + step * half;
            if (cy - half < _y0 || cy + half >= _y0 + _h) continue;
            var run = new List<int>();
            void Close()
            {
                if (run.Count > 0 && run.Count <= 0.5 * _s)
                {
                    var cx = run[run.Count / 2];
                    var head = new Head((int)(cx - 0.45 * _s), (int)(cy - 0.45 * _s), (int)(cx + 0.45 * _s), (int)(cy + 0.45 * _s));
                    if (!found.Any(f => f.Left <= head.Right && head.Left <= f.Right && f.Top <= head.Bottom && head.Top <= f.Bottom) && !InHeader(cx)) heads.Add(head);
                }
                run.Clear();
            }
            for (var x = _x0 + (int)_s; x < _x0 + _w - (int)_s; x++)
            {
                // The centre first: on paper there the diagonals need no look.
                var cross = Ink(x, cy) && !Ink(x, cy - 0.38 * _s) && !Ink(x, cy + 0.38 * _s);
                foreach (var d in Diagonals)
                    if (cross) cross = Ink(x - d * _s, cy - d * _s) && Ink(x + d * _s, cy + d * _s) && Ink(x - d * _s, cy + d * _s) && Ink(x + d * _s, cy - d * _s);
                if (cross) run.Add(x); else Close();
            }
            Close();
        }
        return heads;
    }

    /// <summary>Patches of pixels whose ink runs 0.7 to 3 spacings across and 0.55 to 1.6 down (a filled head; beams are thinner, stems narrower),
    /// or up to 4.5 down for a patch a head wide (a chord's heads a third apart touch in one column; RasterPitch cuts it into heads).</summary>
    private List<Head> HeadPatches(double across = 0.7, double down = 0.55)
    {
        var core = new bool[_w * _h];
        for (var i = 0; i < core.Length; i++)
            core[i] = _across[i] >= across * _s && _across[i] <= 3 * _s && _down[i] >= down * _s && _down[i] <= 4.5 * _s;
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
            // A tall patch is a column of heads only when it is a head wide (a thick bar line beside a thin one is narrower).
            if (bottom - top + 1 > 1.6 * _s && right - left + 1 < 0.9 * _s) continue;
            if (right - left + 1 >= 0.4 * _s && bottom - top + 1 >= 0.25 * _s && !InHeader(head.CentreX)) heads.Add(head);
        }
        return heads;
    }

    /// <summary>The longest thin vertical run beside or through the head that is at least 2.5 spacings long (1.6 into a beam) and reaches 0.8 beyond it;
    /// none found, a stem drawn as a thin grey line (anti-aliased over two columns, too pale to be glyph ink) is looked for.</summary>
    private (int X, int Y0, int Y1, bool Up)? Stem(Head head)
    {
        if (Stem(head, false) is { } stem) return stem;
        _weakStems = true;
        try { return Stem(head, true); }
        finally { _weakStems = false; }
    }

    private bool _weakStems;

    private (int X, int Y0, int Y1, bool Up)? Stem(Head head, bool weak)
    {
        (int X, int Y0, int Y1, bool Up)? best = null;
        for (var x = (int)(head.Left - 0.3 * _s); x <= head.Right + 0.3 * _s; x++)
            foreach (var y in new[] { head.Top, (head.Top + head.Bottom) / 2, head.Bottom })
            {
                if (!(weak ? StemInk(x, y) : Glyph(x, y))) continue;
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
                // A pale stem is pale along most of its length: black ink joined through grey edges is some other mark's.
                if (weak && Enumerable.Range(a, b - a + 1).Count(yy => Glyph(x - 1, yy) || Glyph(x, yy) || Glyph(x + 1, yy)) > 0.5 * (b - a + 1)) continue;
                if (best is null || b - a > best.Value.Y1 - best.Value.Y0) best = (x, a, b, above > below);
            }
        return best;
    }

    /// <summary>Stem ink at (x, y): glyph ink, or a stem that leans across two columns (a hand's stem, or one turned level with its page), each
    /// grey but together as dark as glyph ink and a fifth more (a staff line's two grey pixels are not).</summary>
    private bool StemInk(int x, int y)
    {
        if (!Inside(x, y)) return false;
        if (Glyph(x, y)) return true;
        int Cover(int px) => Inside(px, y) ? Math.Max(0, _page.Paper - _page.At(px, y)) : 0;
        // A thin grey stem (looked for when no other is found) may hold under half a pixel of full ink per row.
        var least = 1.2 * (_page.Paper - _page.GlyphLevel);
        if (_weakStems) least = Math.Min(least, 0.45 * (_page.Paper - _page.Ink));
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

    /// <summary>Augmentation dots: small round patches 0.1 to 1.3 spacings right of the heads, level with them (a head on a line has its dot in
    /// the space above); two when a second dot stands level with one of them, 0.3 to 1 spacing further right (a double dot).</summary>
    private int Dots(int right, int top, int bottom)
    {
        bool Small(RasterBlob b) => b.Width >= 0.2 * _s && b.Width <= 0.6 * _s && b.Height >= 0.2 * _s && b.Height <= 0.6 * _s && b.Pixels >= 0.5 * b.Width * b.Height
            && b.CentreY >= top - 0.7 * _s && b.CentreY <= bottom + 0.2 * _s;
        var first = _blobs.Blobs.Where(b => Small(b) && b.Left >= right + 0.1 * _s && b.Left <= right + 1.3 * _s).ToList();
        if (first.Count == 0) return 0;
        return first.Any(a => _blobs.Blobs.Any(b => Small(b) && b.CentreX - a.CentreX >= 0.3 * _s && b.CentreX - a.CentreX <= 1.0 * _s
            && Math.Abs(b.CentreY - a.CentreY) <= 0.2 * _s)) ? 2 : 1;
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
                if (Math.Abs(b.Top - _staff.Ys[1]) <= 0.3 * _s) _result.Rests.Add((b.CentreX, 1, b.CentreY, RestDot(b)));
                else if (Math.Abs(b.Bottom - _staff.Ys[2]) <= 0.3 * _s) _result.Rests.Add((b.CentreX, 2, b.CentreY, RestDot(b)));
                continue;
            }
            if (w is < 0.6 or > 1.3 || h is < 1.2 or > 3.0 || RasterGlyphs.Features(_page, _blobs, b).Holes > 0) continue;
            if (_result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 0.8 * _s)) continue;
            // A key's sharp, natural or flat after the header has a rest's height and thick spots (its bars), but its uprights tell it.
            if (RasterPitch.Shape(_blobs, b, _s) is '#' or 'n' or 'b') continue;
            // A fingering digit stands just left of its head and level with it; a rest keeps clear of the heads at its height.
            if (_result.Notes.Any(n => n.X - b.Right >= 0 && n.X - b.Right <= 1.5 * _s
                && n.HeadSpans is { } spans && spans.Any(h => h.Bottom >= b.Top && h.Top <= b.Bottom))) continue;
            var spots = ThickSpots(b);
            // A quarter rest zigzags: its rows swing right and left again at least twice (a thin one shows no thick spots).
            var value = h >= 1.9 && h <= 2.9 && (spots >= 3 || Turns(b) >= 2) ? 4 : h <= 2.2 && spots == 1 ? 8 : h >= 2.2 && spots == 2 ? 16 : 0;
            if (value > 0) _result.Rests.Add((b.CentreX, value, b.CentreY, RestDot(b)));
        }
    }

    /// <summary>1 when a dot stands 0.1 to 1.3 spacings right of the rest <paramref name="rest"/>, level with it or in the space over it; the note in the same column
    /// that took that dot for its own (a dotted rest of one voice over a note of the other) loses it.</summary>
    private int RestDot(RasterBlob rest)
    {
        var dots = _blobs.Blobs.Where(b => b.Width >= 0.2 * _s && b.Width <= 0.6 * _s && b.Height >= 0.2 * _s && b.Height <= 0.6 * _s
            && b.Pixels >= 0.5 * b.Width * b.Height && b.Left >= rest.Right + 0.1 * _s && b.Left <= rest.Right + 1.3 * _s
            && b.CentreY >= rest.Top - 0.8 * _s && b.CentreY <= rest.Bottom + 0.3 * _s).Take(1).ToList();
        if (dots.Count == 0) return 0;
        var dot = dots[0];
        for (var i = 0; i < _result.Notes.Count; i++)
        {
            var n = _result.Notes[i];
            if (n.Dots == 0 || Math.Abs(n.X - rest.CentreX) > 1.5 * _s || n.HeadSpans is not { } spans) continue;
            if (dot.CentreY >= spans.Min(h => h.Top) - 0.7 * _s && dot.CentreY <= spans.Max(h => h.Bottom) + 0.2 * _s && dot.Left > n.X)
                _result.Notes[i] = n with { Dots = 0 };
        }
        return 1;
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

    /// <summary>Tuplet-number candidates: digit-sized patches outside the staff (inside it with a bracket), beyond a nearby stem's end (within 3 spacings of it) and not
    /// at a bar line (bar numbers), with the bracket either side of them (a thin run of ink level with the number) as their range, else the
    /// 1.2 spacings around them.</summary>
    private void ReadMarks(List<RasterVertical> bars)
    {
        foreach (var b in _blobs.Blobs)
        {
            if (b.Height < 0.6 * _s || b.Height > 1.4 * _s || b.Width < 0.35 * _s || b.Width > 1.0 * _s) continue;
            // Inside the staff (low notes' tuplets) only with its bracket out both sides.
            var inside = b.Bottom > _staff.Top - 0.3 * _s && b.Top < _staff.Bottom + 0.3 * _s;
            if (bars.Any(v => v.Top <= _staff.Bottom && v.Bottom >= _staff.Top && b.Left - v.X >= -0.2 * _s && b.Left - v.X <= 1.5 * _s)) continue;   // this staff's bar lines only
            if (!_result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 3.5 * _s && (n.Up ? b.Bottom < n.Far && b.Bottom > Math.Min(n.Far, _staff.Top) - 3 * _s : b.Top > n.Far && b.Top < Math.Max(n.Far, _staff.Bottom) + 3 * _s)))
                continue;
            double from = b.CentreX - 1.2 * _s, to = b.CentreX + 1.2 * _s;
            (int L, int R)? bracket = null;
            // A bracket level with the number or with its foot; the shortest run found (a row lower may run on along a beam or staff line).
            for (var y = (int)(b.CentreY - 0.4 * _s); y <= b.Bottom + 0.25 * _s; y++)
                if (Bracket(b.Left - 1, y, -1) is { } l && Bracket(b.Right + 1, y, 1) is { } r && r - l > 2.5 * _s && (bracket is null || r - l < bracket.Value.R - bracket.Value.L))
                    bracket = (l, r);
            if (inside && bracket is null) continue;
            if (bracket is { } found) (from, to) = (Math.Min(from, found.L), Math.Max(to, found.R));
            _result.Marks.Add(new RasterMark(RasterGlyphs.Features(_page, _blobs, b), from, to));
        }
    }

    /// <summary>Accents: a ">" (about a spacing wide, half as tall: ink at the left's top and foot and at the right's middle, none at the
    /// left's middle) over a note's top (its stem's end when up, else its top head), within 3 spacings of it or of the staff's top line.</summary>
    private void ReadAccents()
    {
        foreach (var b in _blobs.Blobs)
        {
            if (b.Width < 0.5 * _s || b.Width > 1.3 * _s || b.Height < 0.3 * _s || b.Height > 0.9 * _s || b.Width < b.Height) continue;
            var over = _result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 1.0 * _s
                && (n.Up ? n.Far : n.HeadSpans is { Length: > 0 } heads ? heads.Min(h => h.Top) : double.NaN) is var top && !double.IsNaN(top)
                && b.Bottom < top && b.Bottom > Math.Min(top, _staff.Top) - 3 * _s);
            if (!over) continue;
            bool Ink(double fx, double fy0, double fy1)
            {
                var x = (int)Math.Round(b.Left + fx * (b.Width - 1));
                for (var y = (int)Math.Round(b.Top + fy0 * (b.Height - 1)); y <= (int)Math.Round(b.Top + fy1 * (b.Height - 1)); y++)
                    if (_blobs.LabelAt(x, y) == b.Label) return true;
                return false;
            }
            if (Ink(0.08, 0, 0.25) && Ink(0.08, 0.75, 1) && !Ink(0.08, 0.4, 0.6) && Ink(0.92, 0.35, 0.65) && !Ink(0.92, 0, 0.15) && !Ink(0.92, 0.85, 1))
                _result.Accents.Add(b.CentreX);
        }
    }

    /// <summary>The far end of a bracket line that starts within 0.6 spacings of <paramref name="x"/> going in <paramref name="direction"/>, or null.</summary>
    private int? Bracket(int x, int y, int direction)
    {
        var gap = 0;
        // A bracket is a hairline: it is read at the staff-line level, which keeps its grey anti-aliased pixels.
        bool Line(int px) => px >= 0 && px < _page.Width && y >= 0 && y < _page.Height && _page.At(px, y) <= _page.LineLevel;
        while (!Line(x) && gap++ < 0.6 * _s) x += direction;
        if (!Line(x) || Down(x, y) > 0.3 * _s) return null;
        while (Line(x + direction)) x += direction;
        return x;
    }
}
