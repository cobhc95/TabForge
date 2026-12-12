namespace TabForge.Services.Import;

// Owns: the technique marks drawn over a tab staff picture: dashed spans "P.M. - - - |" (palm mute) and "let ring - - - |" told apart by
//   their lane, tapping "T" labels and bend arrows.
// Does not own: putting the marks on beats and frets (PdfScoreImport, RasterPageReader) or the staff (RasterPage).
// Tests: none of its own; measured by the PDF round-trip harness.
/// <summary>Finds palm-mute and let-ring spans, tapping marks and bends drawn over a tab staff.</summary>
internal static class RasterSpans
{
    /// <summary>The spans over <paramref name="staff"/> in pixels: from just before the first dash (let ring: its label) to just after the last. Palm mute keeps the
    /// lane just over the strings (under 1.1 spacings up); let ring stacks above it. Rows from <paramref name="above"/> (under the staff
    /// over this one) down are read.</summary>
    public static List<(double From, double To, bool LetRing)> Find(RasterPage page, RasterStaff staff, double above)
    {
        var s = staff.Spacing;
        int w = page.Image.Width, h = page.Image.Height;
        // Half-strength ink: the line level of a page with grey staff lines is light enough to take the gaps between dashes.
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && page.InkOf(x, y) >= 0.5f;
        // A dash two rows thick may sit a row lower in places (anti-aliasing): a row and the one under it read as one.
        bool Dash(int x, int y) => Ink(x, y) || Ink(x, y + 1);
        // Chains found so far; a longer chain a row or two away (the label's letters alone, a row above the dashes) replaces a shorter one.
        var found = new List<(int Y, int From, int To, (double From, double To, bool LetRing) Span)>();
        int left = Math.Max(0, (int)staff.Left), right = Math.Min(w - 1, (int)staff.Right);
        for (var y = Math.Max(1, (int)Math.Max(staff.Top - 3.5 * s, above)); y <= staff.Top - 0.3 * s; y++)
        {
            // Thin runs along this row: dashes, or a solid line where the cleanup joined a long run of them (RasterDashes).
            var dashes = new List<(int From, int To)>();
            for (int x = left, start = -1; x <= right + 1; x++)
            {
                if (x <= right && Dash(x, y)) { if (start < 0) start = x; continue; }
                if (start < 0) continue;
                var mid = (start + x - 1) / 2;
                bool Thin(int at) => !Ink(at, y - 1 - (int)(0.08 * s)) && !Ink(at, y + 2 + (int)(0.08 * s));
                if (x - start >= 0.12 * s && Thin(mid) && Thin((start + mid) / 2) && Thin((mid + x - 1) / 2)) dashes.Add((start, x - 1));
                start = -1;
            }
            for (var i = 0; i < dashes.Count;)
            {
                var j = i;
                while (j + 1 < dashes.Count && dashes[j + 1].From - dashes[j].To - 1 is var gap && gap >= 0.04 * s && gap <= 0.3 * s) j++;
                var near = found.Where(t => Math.Abs(t.Y - y) <= 0.2 * s && t.From < dashes[j].To && dashes[i].From < t.To).ToList();
                // A span ends in an upright tick or runs on to the next system; else it is three dashes or more of a dash's length (ledger lines
                // under a staff are longer and end in neither).
                var tick = Enumerable.Range(dashes[j].To - 3, 7).Any(x => Enumerable.Range((int)(y - 0.17 * s), (int)(0.34 * s) + 2).All(r => Ink(x, r)))
                    || dashes[j].To >= staff.Right - 0.3 * s;
                var dashed = j - i >= 2 && Enumerable.Range(i, j - i + 1).All(k => dashes[k].To - dashes[k].From <= 0.45 * s);
                // A long solid run is a run of eight dashes or more the cleanup joined (RasterDashes); ledger lines are shorter.
                var joined = dashes[j].To - dashes[i].From >= 2 * s;
                // A solid run with another as long a little above it is a line of a staff the staves list missed, not joined dashes.
                var staffLine = false;
                if (joined && j == i)
                {
                    int a0 = dashes[i].From, a1 = dashes[i].To;
                    var xs = Enumerable.Range(0, 9).Select(k => a0 + (a1 - a0) * k / 8).ToList();
                    staffLine = Enumerable.Range((int)(0.4 * s), (int)(0.9 * s)).Any(d => xs.All(x => Ink(x, y - d) || Ink(x, y - d - 1)));
                }
                if (!staffLine && (tick && (j > i || dashes[i].To - dashes[i].From >= 0.8 * s) || dashed || joined) && near.All(t => t.To - t.From < dashes[j].To - dashes[i].From))
                {
                    int from = dashes[i].From, to = dashes[j].To;
                    found.RemoveAll(near.Contains);
                    // Let ring's label starts over its first note and the dashes follow it; the label "P.M." stands before its first note.
                    var ring = staff.Top - y > 1.1 * s;
                    int labelLeft = from;
                    for (int x = from - 1, lastInk = from; ring && x >= Math.Max(left, from - 3 * s) && lastInk - x <= 0.45 * s; x--)
                        for (var r = (int)(y - 0.5 * s); r <= y + 0.25 * s; r++)
                            if (Ink(x, r)) { lastInk = labelLeft = x; break; }
                    found.Add((y, from, to, (labelLeft - 0.25 * s, to + 0.25 * s, ring)));
                }
                i = j + 1;
            }
        }
        var spans = found.Select(f => f.Span).ToList();
        spans.AddRange(Labels(page, staff, above, spans));
        return spans;
    }

    /// <summary>"let ring" printed with no dashes after it: two words of small text in the label rows (0.6 to 1.8 spacings above the
    /// strings), a short one and a longer one, with no span already there. Each comes back as a let-ring span over its own width, so it
    /// holds only the note under it.</summary>
    private static IEnumerable<(double From, double To, bool LetRing)> Labels(RasterPage page, RasterStaff staff, double above,
        List<(double From, double To, bool LetRing)> spans)
    {
        var s = staff.Spacing;
        int w = page.Image.Width, h = page.Image.Height;
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && page.InkOf(x, y) >= 0.5f;
        int top = (int)Math.Max(1, Math.Max(staff.Top - 1.8 * s, above)), bottom = (int)(staff.Top - 0.6 * s);
        if (bottom - top < 0.6 * s) yield break;
        int left = Math.Max(0, (int)staff.Left), right = Math.Min(w - 1, (int)staff.Right);
        // Inked columns in the lane joined into words (gaps under a fifth of a spacing are letters of one word).
        var words = new List<(int From, int To, int Top, int Bottom)>();
        int start = -1, last = -1, wTop = 0, wBottom = 0;
        for (var x = left; x <= right + 1; x++)
        {
            int lo = -1, hi = -1;
            if (x <= right) for (var y = top; y <= bottom; y++) if (Ink(x, y)) { if (lo < 0) lo = y; hi = y; }
            if (lo >= 0)
            {
                if (start >= 0 && x - last > 0.2 * s) { words.Add((start, last, wTop, wBottom)); start = -1; }
                if (start < 0) { start = x; wTop = lo; wBottom = hi; }
                wTop = Math.Min(wTop, lo); wBottom = Math.Max(wBottom, hi); last = x;
            }
        }
        if (start >= 0) words.Add((start, last, wTop, wBottom));
        bool Text((int From, int To, int Top, int Bottom) t) => t.Bottom - t.Top >= 0.35 * s && t.Bottom - t.Top <= 1.0 * s;
        for (var i = 0; i + 1 < words.Count; i++)
        {
            var (a, b) = (words[i], words[i + 1]);
            int wa = a.To - a.From, wb = b.To - b.From, gap = b.From - a.To;
            if (!Text(a) || !Text(b) || gap > 0.5 * s || wa < 0.3 * s || wa > 0.9 * s || wb < 0.6 * s || wb > 1.4 * s || wb <= wa) continue;
            // Lone words, not part of a longer line of text.
            if (i > 0 && a.From - words[i - 1].To < 0.6 * s || i + 2 < words.Count && words[i + 2].From - b.To < 0.6 * s) continue;
            if (spans.Any(p => p.From < b.To && a.From < p.To)) continue;
            yield return (a.From - 0.25 * s, b.To + 0.25 * s, true);
            i++;
        }
    }

    /// <summary>The tapping marks over <paramref name="staff"/>: a lone capital T in the label rows (a thin bar with a stem down its middle
    /// and nothing beside it), as the x of its stem in pixels.</summary>
    public static List<double> Taps(RasterPage page, RasterStaff staff, double above)
    {
        var s = staff.Spacing;
        int w = page.Image.Width, h = page.Image.Height;
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && page.InkOf(x, y) >= 0.5f;
        bool Clear(int x0, int x1, int y0, int y1)
        {
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                    if (Ink(x, y)) return false;
            return true;
        }
        var taps = new List<double>();
        int left = Math.Max(0, (int)staff.Left), right = Math.Min(w - 1, (int)staff.Right);
        for (var y = Math.Max(1, (int)Math.Max(staff.Top - 2.2 * s, above)); y <= staff.Top - 0.3 * s; y++)
            for (int x = left, start = -1; x <= right + 1; x++)
            {
                if (x <= right && Ink(x, y)) { if (start < 0) start = x; continue; }
                if (start < 0) continue;
                int from = start, to = x - 1, mid = (from + to) / 2, stem = (int)(0.3 * s), side = (int)(0.15 * s);
                start = -1;
                if (to - from < 0.15 * s || to - from > 0.5 * s || Ink(mid, y - 1) || taps.Any(t => Math.Abs(t - mid) < 0.5 * s)) continue;
                // A stem under the bar's middle, nothing under its ends, nothing either side.
                var stemmed = Enumerable.Range(y + 2, stem).All(r => Ink(mid - 1, r) || Ink(mid, r) || Ink(mid + 1, r));
                if (stemmed && Clear(from, from + 1, y + side, y + stem) && Clear(to - 1, to, y + side, y + stem)
                    && Clear(from - side, from - 2, y - 2, y + stem) && Clear(to + 2, to + side, y - 2, y + stem))
                    taps.Add(mid);
            }
        return taps;
    }

    /// <summary>Bends over <paramref name="staff"/>: an upward arrowhead (a filled triangle widening downward, a stroke on under it) traced
    /// down its curve to the string it leaves; each comes back as that string and the x where the curve ends (just right of its fret).</summary>
    public static List<(int String, int X)> Bends(RasterPage page, RasterStaff staff, double above)
    {
        var s = staff.Spacing;
        int w = page.Image.Width, h = page.Image.Height;
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && page.InkOf(x, y) >= 0.5f;
        int Width(int x, int y)
        {
            if (!Ink(x, y)) return 0;
            int a = x, b = x;
            while (Ink(a - 1, y) && x - a < s) a--;
            while (Ink(b + 1, y) && b - x < s) b++;
            return b - a + 1;
        }
        var bends = new List<(int String, int X)>();
        var seen = new List<int>();
        int left = Math.Max(1, (int)staff.Left), right = Math.Min(w - 2, (int)staff.Right);
        int tri = Math.Max(3, (int)(0.2 * s));
        for (var y = Math.Max(1, (int)Math.Max(staff.Top - 1.8 * s, above)); y <= staff.Top + 0.2 * s; y++)
            for (var x = left; x <= right; x++)
            {
                // The tip: nothing over it (a string line it touches aside).
                bool Open(int c, int r) => !Ink(c, r) || Width(c, r) >= s;
                if (!Ink(x, y) || Width(x, y) > 3 || !Open(x, y - 1) || !Open(x - 1, y - 1) || !Open(x + 1, y - 1)
                    || Ink(x, y - 1) && Ink(x, y - 3) && Width(x, y - 3) < s || seen.Any(v => Math.Abs(v - x) < s)) continue;
                // The head widens to about a quarter spacing at its base, then the stroke under it is thin.
                var basis = Width(x, y + tri);
                if (basis < 0.18 * s || basis > 0.45 * s || Width(x, y + tri / 2) >= basis) continue;
                int cx = x, r = y + tri + 1;
                while (r < y + tri + 4 && Width(cx, r) is var wd && wd > 0.15 * s && wd < s) r++;
                if (!Ink(cx, r) || Width(cx, r) > 0.15 * s && Width(cx, r) < s) continue;
                // Follow the stroke down (it bends left towards its fret) until it stops, and take the string line it reached.
                var length = 0;
                while (r < staff.Bottom + 0.5 * s && length < 6 * s)
                {
                    var next = new[] { cx, cx - 1, cx + 1, cx - 2, cx - 3 }.FirstOrDefault(c => Ink(c, r + 1), -1);
                    if (next >= 0) { cx = next; r++; length++; continue; }
                    // A flat stretch: the curve runs left along a row.
                    if (Ink(cx - 1, r)) { cx--; length++; continue; }
                    // A gap where a string line was taken out of the picture: jump it.
                    var jump = Enumerable.Range(2, Math.Max(2, (int)(0.15 * s))).Select(d => (D: d, C: Enumerable.Range(0, 8).Select(o => cx - o).FirstOrDefault(c => Ink(c, r + d), -1)))
                        .FirstOrDefault(j => j.C >= 0);
                    if (jump.D > 0) { cx = jump.C; r += jump.D; length += jump.D; continue; }
                    break;
                }
                if (r - y < 0.8 * s) continue;
                var line = Enumerable.Range(0, staff.Ys.Length).MinBy(i => Math.Abs(staff.Ys[i] - r));
                if (Math.Abs(staff.Ys[line] - r) > 0.4 * s) continue;
                seen.Add(x);
                bends.Add((line, cx));
            }
        return bends;
    }
}
