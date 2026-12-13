namespace TabForge.Services.Import;

/// <summary>The clef a notation staff starts with (a staff with none is read as treble, and says so).</summary>
internal enum RasterClef { Treble, Bass }

/// <summary>One note column of a notation-only staff in pixels: its x, the pitch of each head (MIDI; treble an octave below the written note,
/// as guitar music is written; bass as written), whether a head or accidental was not read for certain, and which heads a tie carries on.</summary>
internal sealed record RasterPitched(double X, int[] Pitches, bool Unsure, bool[] Tied);

/// <summary>What the pitch reader found on a notation-only staff.</summary>
internal sealed record RasterPitchReading(List<RasterPitched> Notes, RasterClef Clef, bool ClefFound, int Key);

// Owns: the pitch of the heads on a notation staff with no tab under it: the clef at its start (bass: two dots right of it; else treble),
//   the key signature after it (sharps or flats, told by their upright strokes), accidentals
//   left of a head (carried to the bar line), the step of each head from the bottom line, and ties (a thin arc from one head to the same pitch);
//   a sharp, natural or key of sharps whose bars were lost with the staff lines is read from its two grey uprights (a ring is none).
// Does not own: the heads and their rhythm (RasterRhythm), the staves (RasterPage) or the frets (the fingering engine, PdfPitchedTrack).
// Tests: PdfNotationOnlyImportTests, RasterPianoRuleTests, RasterSignRuleTests.
/// <summary>Reads pitches from one notation staff of a page picture, every distance scaled by its line spacing.</summary>
internal static class RasterPitch
{
    private static int[] Scale() => new[] { 0, 2, 4, 5, 7, 9, 11 };
    // Letters (C = 0 ... B = 6) in the order sharps, and flats, are added to a key signature.
    private static int[] SharpOrder() => new[] { 3, 0, 4, 1, 5, 2, 6 };
    private static int[] FlatOrder() => new[] { 6, 2, 5, 1, 4, 0, 3 };
    /// <summary>The diatonic number (octave * 7 + letter) of the bottom line: E4 in treble, G2 in bass.</summary>
    private static int BottomLine(RasterClef clef) => clef == RasterClef.Treble ? 4 * 7 + 2 : 2 * 7 + 4;

    /// <summary>Whether a head beyond the staff of a flattened page has as many ledger lines from it to the staff as its step needs (a hand's
    /// spacing outside the staff is not the spacing inside it, so the step counted from the staff may be one off). A head near the staff, or
    /// on a page that was not flattened, passes.</summary>
    private static bool LedgersFit(RasterPage page, RasterStaff staff, double x, double y, int step) =>
        !page.Tracked || step is > -2 and < 10 || Ledgers(page, staff, x, y) is var (found, needed) && found == needed;

    /// <summary>The ledger lines between the staff and a head centred at (x, y), and how many its step needs (0 and 0 for a head on the staff
    /// or next to it, or one too near the picture's edge to tell). A ledger line is a row dark on both sides just past the head (where a
    /// ledger line runs on beyond its head).</summary>
    internal static (int Found, int Needed) Ledgers(RasterPage page, RasterStaff staff, double x, double y)
    {
        var sp = staff.Spacing;
        var step = (int)Math.Round((staff.Bottom - y) / (sp / 2));
        if (step is > -2 and < 10) return (0, 0);
        var needed = step >= 10 ? step / 2 - 4 : -step / 2;
        int from = (int)Math.Round(step >= 10 ? y - 0.3 * sp : staff.Bottom + 0.5 * sp), to = (int)Math.Round(step >= 10 ? staff.Top - 0.5 * sp : y + 0.3 * sp);
        int near = (int)Math.Round(0.68 * sp), far = Math.Max(near, (int)Math.Round(0.8 * sp)), cx = (int)Math.Round(x);
        if (cx - far < 0 || cx + far >= page.Width) return (0, 0);
        bool Dark(int from2, int to2, int row) => Enumerable.Range(from2, to2 - from2 + 1).All(px => page.At(px, row) <= page.LineLevel);
        var found = 0;
        var inLine = false;
        for (var row = Math.Max(0, from); row <= Math.Min(page.Height - 1, to); row++)
        {
            var line = Dark(cx - far, cx - near, row) && Dark(cx + near, cx + far, row);
            if (line && !inLine) found++;
            inLine = line;
        }
        return (found, needed);
    }

    public static RasterPitchReading Read(RasterPage page, RasterStaff staff, RasterNotation notation, List<RasterVertical> verticals, bool lowerHand = false)
    {
        var sp = staff.Spacing;
        // The clef may stand left of where the staff lines start (TabForge draws it there).
        var dark = RasterLines.Dark(page, staff);
        var blobs = new RasterBlobs(page, (int)(staff.Left - 3 * sp), (int)(staff.Top - 4.5 * sp), (int)staff.Right, (int)(staff.Bottom + 4.5 * sp), staff: dark?.Staff);
        var notes = notation.Notes.Where(n => n.HeadSpans is { Length: > 0 }).OrderBy(n => n.X).ToList();
        var (clef, found, clefRight) = Clef(blobs, staff);
        if (lowerHand && (!found || !blobs.Blobs.Any(b => b.Left < staff.Left + 3.5 * sp && b.Width >= sp && b.Height > 5 * sp)))
            clef = RasterClef.Bass;
        var heads = notes.SelectMany(n => n.HeadSpans!.Select(h => (n.X, Y: (h.Top + h.Bottom) / 2))).ToList();
        var boxes = notes.SelectMany(n => n.HeadSpans!.Select(h => (n.X, h.Top, h.Bottom))).ToList();
        var signatureXs = notation.Signatures.Select(s => s.X).ToList();
        bool HoldsHead(RasterBlob b) => heads.Any(h => h.X >= b.Left - 0.2 * sp && h.X <= b.Right + 0.2 * sp && h.Y >= b.Top && h.Y <= b.Bottom);
        bool InSignature(RasterBlob b) => notation.Signatures.Any(s => b.Left >= s.X - 0.5 * sp && b.Left <= s.X + 2.5 * sp);
        // TabForge's own sharp is barely a spacing tall, a little less when its ink is faint: a mark under a spacing counts only as a sharp.
        var marks = blobs.Blobs.Where(b => b.Height >= 0.85 * sp && b.Height <= 3.8 * sp && b.Width >= 0.12 * sp && b.Width <= 1.5 * sp
            && b.Left > clefRight && !HoldsHead(b) && !InSignature(b)).Select(b => (Blob: b, Shape: Shape(blobs, b, sp)))
            .Where(m => (m.Blob.Height >= 1.0 * sp || m.Shape == '#') && m.Shape != 'o').ToList();
        var accidentals = marks.Where(a => a.Shape != '?').ToList();
        // An accidental-sized mark that is no sharp, flat or natural (faint ink, a hand-drawn sign): the notes it may belong to are unsure.
        var unread = marks.Where(a => a.Shape == '?').Select(a => a.Blob).ToList();
        // On a pale page an accidental's thin strokes may break where a staff line crosses: its pieces make the notes beside them unsure.
        if (page.Faint)
            unread.AddRange(blobs.Blobs.Where(b => b.Height >= 0.45 * sp && b.Height < 0.85 * sp && b.Width >= 0.12 * sp && b.Width <= 1.5 * sp
                && b.Left > clefRight && !HoldsHead(b) && !InSignature(b)));

        // The key signature: accidentals of one kind between the clef and the time signature (or the first note's own accidental).
        var keyEnd = notation.Signatures.Count > 0 && notation.Signatures.Min(s => s.X) < (notes.FirstOrDefault()?.X ?? double.MaxValue)
            ? notation.Signatures.Min(s => s.X) : (notes.FirstOrDefault()?.X ?? staff.Right) - 2.2 * sp;
        var keyMarks = accidentals.Where(a => a.Blob.Right < keyEnd && a.Blob.Left < clefRight + 9 * sp).ToList();
        var key = keyMarks.Count == 0 || keyMarks.Any(a => a.Shape != keyMarks[0].Shape) || keyMarks[0].Shape == 'n' ? 0
            : Math.Min(7, keyMarks.Count) * (keyMarks[0].Shape == '#' ? 1 : -1);
        // A key's sign stands on the staff: a mark above it there is a tempo's note or a word, not part of the key.
        var keyUnsure = keyMarks.Count > 0 && key == 0 || unread.Any(b => b.Left > clefRight && b.Right < keyEnd && b.Left < clefRight + 9 * sp
            && b.Bottom > staff.Top && b.Top < staff.Bottom);
        accidentals = accidentals.Except(keyMarks).ToList();
        // No sign read there in one patch: a key of small grey sharps may still show by its uprights.
        if (keyMarks.Count == 0) key = UprightKey(page, staff, clefRight, keyEnd, signatureXs);

        var bars = BarLines(verticals, staff, notation);
        var result = new List<RasterPitched>();
        var memory = new Dictionary<int, int>();
        var bar = 0;
        foreach (var n in notes)
        {
            while (bar < bars.Count && bars[bar] < n.X) { bar++; memory.Clear(); }
            var pitches = new List<int>();
            var unsure = keyUnsure || !found || n.Doubtful;
            foreach (var (y, split) in Centres(n.HeadSpans!, sp))
            {
                var step = (staff.Bottom - y) / (sp / 2);
                var r = (int)Math.Round(step);
                // A flattened page's head may sit a little off its step: a fifth of a step off is already unsure there.
                unsure |= split || Math.Abs(step - r) > (page.Tracked ? 0.2 : 0.3) || !LedgersFit(page, staff, n.X, y, r)
                    || unread.Any(b => b.Right <= n.X - 0.3 * sp && b.Right >= n.X - 2.6 * sp && y >= b.Top - 0.3 * sp && y <= b.Bottom + 0.3 * sp);
                var d = BottomLine(clef) + r;
                var mark = accidentals.Where(a => a.Blob.Right <= n.X - 0.3 * sp && a.Blob.Right >= n.X - 2.6 * sp && Fits(a.Blob, a.Shape, y, sp))
                    .OrderByDescending(a => a.Blob.Right).Select(a => (char?)a.Shape).FirstOrDefault();
                // No sign read in one patch: its uprights alone may show one. A flat has one upright, so two found beside a 'flat' make a broken
                // sharp or natural that was taken for one.
                if (mark is null or 'b') mark = Uprights(page, staff, n.X, y, Math.Max(clefRight, keyEnd), signatureXs, boxes) ?? mark;
                if (mark is { } m) memory[d] = m == '#' ? 1 : m == 'b' ? -1 : 0;
                var alter = memory.TryGetValue(d, out var held) ? held : KeyAlter(key, d % 7);
                var midi = 12 * (d / 7 + 1) + Scale()[d % 7] + alter;
                pitches.Add(clef == RasterClef.Treble ? midi - 12 : midi);
            }
            var distinct = pitches.Distinct().Order().ToArray();
            result.Add(new RasterPitched(n.X, distinct, unsure, new bool[distinct.Length]));
        }
        Ties(page, dark, notes, result, sp);
        return new RasterPitchReading(result, clef, found, key);
    }

    /// <summary>The x of the bar lines crossing a notation staff: verticals over its whole height and not beside a head (a stem through
    /// the staff is no bar line) or in a time signature (a digit's upright).</summary>
    public static List<double> BarLines(List<RasterVertical> verticals, RasterStaff staff, RasterNotation notation)
    {
        var sp = staff.Spacing;
        return verticals.Where(v => v.X > staff.Left + sp && v.X < staff.Right - 0.5 * sp && v.Top <= staff.Top + 0.3 * sp && v.Bottom >= staff.Bottom - 0.3 * sp
            && !notation.Notes.Any(n => Math.Abs(n.X - v.X) <= 0.9 * sp) && !notation.Signatures.Any(s => v.X >= s.X - 0.3 * sp && v.X <= s.X + 2 * sp))
            .Select(v => v.X).Order().ToList();
    }

    /// <summary>The tallest glyph at the staff's start (drawn at any size, on the lines or left of them): a bass clef when two dots stand one
    /// over the other right of it, else treble; with its right edge (a brace is passed over). None found: treble, not found.</summary>
    internal static (RasterClef Clef, bool Found, double Right) Clef(RasterBlobs blobs, RasterStaff staff)
    {
        var sp = staff.Spacing;
        // A piano system's brace is as tall but far narrower for its height (a clef is under four times as tall as it is wide).
        var first = blobs.Blobs.Where(b => b.Left < staff.Left + 2.5 * sp && b.Height >= 2.0 * sp && b.Width >= 0.8 * sp && b.Width <= 4 * sp && b.Height <= 4.5 * b.Width)
            .OrderByDescending(b => b.Height).Select(b => (RasterBlob?)b).FirstOrDefault();
        if (first is not { } clef) return (RasterClef.Treble, false, staff.Left + sp);
        var dots = blobs.Blobs.Where(d => d.Width <= 0.6 * sp && d.Height <= 0.6 * sp && d.Width >= 0.15 * sp && d.Left >= clef.Right - 0.2 * sp
            && d.Left <= clef.Right + 1.2 * sp && d.CentreY >= clef.Top && d.CentreY <= clef.Bottom).ToList();
        var bass = dots.Any(a => dots.Any(b => b.CentreY - a.CentreY >= 0.5 * sp && b.CentreY - a.CentreY <= 1.6 * sp && Math.Abs(b.CentreX - a.CentreX) <= 0.4 * sp));
        return (bass ? RasterClef.Bass : RasterClef.Treble, true, bass ? dots.Max(d => d.Right) : clef.Right);
    }

    /// <summary>The centre height of each head of a span list; a span taller than one head (heads a third apart touching) is cut into heads a
    /// line spacing apart, and marked as cut.</summary>
    private static IEnumerable<(double Y, bool Split)> Centres((double Top, double Bottom)[] spans, double sp)
    {
        foreach (var (top, bottom) in spans)
        {
            var height = bottom - top + 1;
            var count = height > 1.4 * sp ? Math.Max(2, (int)Math.Round((height - sp) / sp) + 1) : 1;
            if (count == 1) { yield return ((top + bottom) / 2, false); continue; }
            var step = (height - sp) / (count - 1);
            for (var k = 0; k < count; k++) yield return (top + sp / 2 + k * step, true);
        }
    }

    /// <summary>Whether an accidental stands level with a head at <paramref name="y"/>: a sharp or natural centred on it, a flat's bowl on it.</summary>
    private static bool Fits(RasterBlob b, char shape, double y, double sp)
    {
        var at = shape == 'b' ? b.Top + 0.7 * b.Height : b.CentreY;
        return Math.Abs(at - y) <= 0.45 * sp;
    }

    /// <summary>A sharp or natural left of a head at (x, y) read from its two upright strokes alone, at a level between the glyphs' and the
    /// lines': a small sign's uprights may be thin grey strokes, and its bars may lie on a staff or ledger line or touch one, so its patch is
    /// lost or joined to the line. Two uprights 1.7 to 3.4 spacings tall (a digit is shorter) through the head's height, a stroke's width apart and centred on it,
    /// nearest the head and clear of the key (<paramref name="from"/>), any time signature and every head of <paramref name="heads"/> (a stem
    /// and a head's edge touch one); a stem or bar line runs on further. Else null.</summary>
    internal static char? Uprights(RasterPage page, RasterStaff staff, double x, double y, double from, IReadOnlyList<double> signatures,
        IReadOnlyList<(double X, double Top, double Bottom)> heads) =>
        new[] { (page.GlyphLevel + page.LineLevel) / 2, page.LineLevel }.Select(level => Signs(page, staff, Math.Max(x - 3.2 * staff.Spacing, from),
            x - 0.75 * staff.Spacing, y, signatures, heads, level)).Where(s => s.Count > 0).Select(s => (char?)s[0].Shape).FirstOrDefault();

    /// <summary>The sharps and naturals told by their uprights (<see cref="Uprights"/>) between <paramref name="from"/> and <paramref name="to"/>,
    /// centred on row <paramref name="y"/>: x of the right upright and the sign, the nearest <paramref name="to"/> first.</summary>
    private static List<(int X, char Shape)> Signs(RasterPage page, RasterStaff staff, double from, double to, double y, IReadOnlyList<double> signatures,
        IReadOnlyList<(double X, double Top, double Bottom)> heads, int level)
    {
        var sp = staff.Spacing;
        var found = new List<(int X, char Shape)>();
        var ringLevel = Math.Min(level, (page.GlyphLevel + page.LineLevel) / 2);
        int x0 = Math.Max(0, (int)from), x1 = Math.Min(page.Width - 1, (int)to), cy = (int)Math.Round(y);
        int reach = (int)(1.9 * sp), gap = Math.Max(1, (int)(0.15 * sp));
        if (x1 <= x0 || cy - reach < 0 || cy + reach >= page.Height) return found;
        // Each column's upright through the head's centre row (a gap up to a seventh of a spacing bridged), or none.
        (int Top, int Bottom)? Upright(int cx)
        {
            if (page.At(cx, cy) > level || signatures.Any(s => cx >= s - 0.5 * sp && cx <= s + 2.5 * sp)) return null;
            int End(int dir)
            {
                int end = cy, miss = 0;
                for (var k = cy + dir; Math.Abs(k - cy) <= reach; k += dir)
                {
                    if (page.At(cx, k) <= level) { end = k; miss = 0; }
                    else if (++miss > gap) return end;
                }
                return miss > 0 ? end : int.MinValue;   // still ink at the reach: a stem or bar line
            }
            int top = End(-1), bottom = End(1);
            if (top == int.MinValue || bottom == int.MinValue || bottom - top + 1 < 1.7 * sp || bottom - top + 1 > 3.4 * sp) return null;
            return (top, bottom);
        }
        var strokes = new List<(int Left, int Right, int Top, int Bottom)>();
        for (var cx = x1; cx >= x0; cx--)
        {
            if (Upright(cx) is not { } run) continue;
            if (strokes.Count > 0 && strokes[^1].Left - cx <= 1)
            {
                var s = strokes[^1];
                strokes[^1] = (cx, s.Right, Math.Min(s.Top, run.Top), Math.Max(s.Bottom, run.Bottom));
            }
            else strokes.Add((cx, cx, run.Top, run.Bottom));
        }
        // A stroke wider than a stem, or touching a head (a stem, a head's own edge), is no sign's upright.
        strokes.RemoveAll(s => s.Right - s.Left + 1 > 0.4 * sp || heads.Any(h => s.Right >= h.X - 0.8 * sp && s.Left <= h.X + 0.8 * sp
            && s.Bottom >= h.Top - 0.15 * sp && s.Top <= h.Bottom + 0.15 * sp));
        for (var i = 0; i + 1 < strokes.Count; i++)
        {
            var (right, left) = (strokes[i], strokes[i + 1]);
            if (right.Left - left.Right - 1 < 1 || right.Left - left.Right - 1 > 0.9 * sp) continue;
            int top = Math.Min(left.Top, right.Top), bottom = Math.Max(left.Bottom, right.Bottom), h = bottom - top + 1;
            if (Math.Abs((top + bottom) / 2.0 - y) > 0.5 * sp) continue;
            // Uprights closed across both ends are a ring (a fingering's 0), not a sign (a sign's grey edges may join them at the lighter level;
            // a staff line crossing near its ends closes nothing).
            bool Closed(int row) => !staff.Ys.Any(line => Math.Abs(row - line) <= page.LineThickness / 2.0 + 1)
                && Enumerable.Range(left.Right + 1, right.Left - left.Right - 1).All(cx => page.At(cx, row) <= ringLevel);
            var band = Math.Max(1, (int)(0.2 * h));
            if (Enumerable.Range(top, band).Any(Closed) && Enumerable.Range(bottom - band + 1, band).Any(Closed)) continue;
            found.Add((right.Right, right.Top - left.Top >= 0.12 * h && right.Bottom - left.Bottom >= 0.12 * h ? 'n' : '#'));
            i++;   // both uprights are this sign's
        }
        return found;
    }

    /// <summary>A key of sharps told by their uprights (<see cref="Signs"/>) between the clef and <paramref name="keyEnd"/>, on any step from
    /// a space below the staff to a space above it: the count of sharps found (none when a natural is among them), at most seven.</summary>
    private static int UprightKey(RasterPage page, RasterStaff staff, double clefRight, double keyEnd, IReadOnlyList<double> signatures)
    {
        var sp = staff.Spacing;
        var none = Array.Empty<(double, double, double)>();
        var signs = new List<(int X, char Shape)>();
        for (var k = -1; k <= 9; k++)
            foreach (var s in Signs(page, staff, clefRight, keyEnd, staff.Bottom - k * sp / 2, signatures, none, (page.GlyphLevel + page.LineLevel) / 2))
                if (!signs.Any(o => Math.Abs(o.X - s.X) < 0.5 * sp)) signs.Add(s);
        return signs.Any(s => s.Shape != '#') ? 0 : Math.Min(7, signs.Count);
    }

    /// <summary>The alteration the key gives a letter.</summary>
    private static int KeyAlter(int key, int letter) =>
        key > 0 ? (Array.IndexOf(SharpOrder(), letter) < key ? 1 : 0) : key < 0 ? (Array.IndexOf(FlatOrder(), letter) < -key ? -1 : 0) : 0;

    /// <summary>'#', 'b' or 'n' by the upright strokes of a patch (one: a flat, with its bowl at the lower right; two: a sharp, or a natural
    /// whose left stroke stands higher than its right one at both ends; 'o' when they close into a ring), else '?'.</summary>
    internal static char Shape(RasterBlobs blobs, RasterBlob b, double sp)
    {
        var strokes = new List<(int Left, int Right, int Top, int Bottom)>();
        for (var x = b.Left; x <= b.Right; x++)
        {
            int best = 0, bestTop = 0, run = 0;
            for (var y = b.Top; y <= b.Bottom + 1; y++)
            {
                if (y <= b.Bottom && blobs.LabelAt(x, y) == b.Label) { run++; continue; }
                if (run > best) { best = run; bestTop = y - run; }
                run = 0;
            }
            if (best < 0.55 * b.Height) continue;
            if (strokes.Count > 0 && x - strokes[^1].Right <= 1)
            {
                var s = strokes[^1];
                strokes[^1] = (s.Left, x, Math.Min(s.Top, bestTop), Math.Max(s.Bottom, bestTop + best - 1));
            }
            else strokes.Add((x, x, bestTop, bestTop + best - 1));
        }
        if (strokes.Count == 1)
        {
            // A flat's bowl: ink right of the stroke in the lower part, none in the upper part (a thin bowl may come apart from the stroke).
            var s = strokes[0];
            var reach = Math.Max(b.Right - s.Right, (int)(0.6 * sp));
            int Right(int y0, int y1) => Enumerable.Range(y0, Math.Max(0, y1 - y0)).Count(y => Enumerable.Range(s.Right + 2, Math.Max(0, reach - 1))
                .Any(x => blobs.LabelAt(x, y) != 0));
            int h = b.Height, lower = Right(b.Top + h / 2, b.Bottom), upper = Right(b.Top, b.Top + h / 3);
            return lower >= h / 5 && upper <= h / 10 ? 'b' : '?';
        }
        if (strokes.Count != 2) return '?';
        var (left, right) = (strokes[0], strokes[1]);
        // A ring closed across its top and its foot (a fingering's 0 on the staff) is no sign: a sharp's and a natural's uprights stand clear there.
        bool Closed(int y) => Enumerable.Range(left.Right + 1, right.Left - left.Right - 1).All(x => blobs.LabelAt(x, y) == b.Label);
        var band = Math.Max(1, (int)(0.15 * b.Height));
        if (Enumerable.Range(b.Top, band + 1).Any(Closed) && Enumerable.Range(b.Bottom - band, band + 1).Any(Closed)) return 'o';
        return right.Top - left.Top >= 0.12 * b.Height && right.Bottom - left.Bottom >= 0.12 * b.Height ? 'n' : '#';
    }

    /// <summary>A tie: glyph ink 0.3 to 1.6 spacings above or below a head at a quarter, half and three quarters of the way to the next note,
    /// which holds the same pitch, with paper just above or below it at each place (the thin curve, not a stem, bar line or beam): that pitch
    /// is tied over into the next note. A repeated note with no arc drawn is struck again.</summary>
    private static void Ties(RasterPage page, RasterLines? dark, List<RasterNote> notes, List<RasterPitched> pitched, double sp)
    {
        for (var i = 0; i + 1 < pitched.Count; i++)
        {
            var (from, to) = (pitched[i], pitched[i + 1]);
            var shared = to.Pitches.Select((p, k) => (p, k)).Where(x => from.Pitches.Contains(x.p)).ToList();
            if (shared.Count == 0 || to.X - from.X < 1.5 * sp) continue;
            var ys = notes[i].HeadSpans!.Select(h => (h.Top + h.Bottom) / 2).ToList();
            bool Curve(double y, int side) => new[] { 0.25, 0.5, 0.75 }.All(f =>
            {
                var x = (int)(from.X + f * (to.X - from.X));
                for (var dy = 0.3 * sp; dy <= 1.6 * sp; dy += 1)
                {
                    var at = (int)(y + side * dy);
                    if (at <= 0 || at >= page.Height - 1 || x <= 0 || x >= page.Width) return false;
                    var gap = (int)(0.4 * sp);
                    // A staff line as dark as the glyphs is no tie (left out where nothing crosses it).
                    bool Ink(int row) => RasterLines.Ink(page, dark, x, row);
                    if (!Ink(at) || Ink(Math.Max(0, at - gap)) || Ink(Math.Min(page.Height - 1, at + gap))) continue;
                    // A tie is a thin curve: a beam (half a spacing thick) between two notes of one pitch is none.
                    int top = at, bottom = at;
                    while (top > 0 && Ink(top - 1)) top--;
                    while (bottom < page.Height - 1 && Ink(bottom + 1)) bottom++;
                    if (bottom - top + 1 <= Math.Max(2, 0.3 * sp)) return true;
                }
                return false;
            });
            if (!ys.Any(y => Curve(y, 1) || Curve(y, -1))) continue;
            foreach (var (_, k) in shared) to.Tied[k] = true;
        }
    }
}
