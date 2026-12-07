namespace TabForge.Services.Import;

// Owns: staff lines that are not straight rows: hand-ruled, bowed, sloping or faint lines (a manuscript, a photo of a curled page). Each
//   line is followed from seeds in a few upright strips (thin ink rows, at a lower ink level than RasterPage's so pale lines count), step by
//   step with a tolerance and its slope carried across note heads and gaps, into a polyline; lines run side by side at a roughly even
//   spacing (each gap within 0.6 to 1.6 of the mean: a hand-ruled staff is uneven) make a staff, which may end early. Every column of the page is then moved up or down
//   so each staff's lines lie on straight, evenly spaced rows, and those rows are inked, so the page reads like a printed one.
// Does not own: the straight-row staff finder (RasterPage.Lines and GroupStaves), the whole-page skew and wobble (RasterCleanup) or choosing
//   between the flattened and the plain page (RasterPageReader.Measure).
// Tests: PdfHandwritingTests.
/// <summary>Follows curved and faint staff lines and flattens the page along them.</summary>
internal static class RasterStaffTracker
{
    /// <summary>The traced lines a page may hold before it is taken for something else (a texture, a photo): no score has more.</summary>
    private const int MaxLines = 600;

    /// <summary>One traced line: its y every <see cref="Step"/> pixels from <see cref="X0"/>.</summary>
    private sealed class Line
    {
        public required int X0 { get; init; }
        public required int Step { get; init; }
        public required double[] Ys { get; init; }
        public int X1 => X0 + (Ys.Length - 1) * Step;

        /// <summary>The line's y at <paramref name="x"/>, held level past its ends.</summary>
        public double At(double x)
        {
            var t = Math.Clamp((x - X0) / Step, 0, Ys.Length - 1);
            var i = Math.Min((int)t, Ys.Length - 2);
            return i < 0 ? Ys[0] : Ys[i] + (Ys[i + 1] - Ys[i]) * (t - i);
        }
    }

    /// <summary>A staff of traced lines and the straight rows they are moved to.</summary>
    private sealed record Staff(List<Line> Lines, double[] Rows, int Left, int Right);

    /// <summary>The page flattened along its traced staves, their line ink darkened on the straight rows, and how bent the most bent staff
    /// was (the share of its lines' length off their own row by over 0.15 of a spacing); null when no staff was traced.</summary>
    public static (GreyImage Image, double Warp)? Flatten(GreyImage image, ImportContext context)
    {
        int w = image.Width, h = image.Height;
        if (w < 64 || h < 64) return null;
        var px = image.Pixels;
        var histogram = new int[256];
        foreach (var p in px) histogram[p]++;
        var paper = Array.IndexOf(histogram, histogram.Max());
        if (paper < 96) return null;   // a dark page: RasterPage inverts those
        var ink = Percentile(histogram, px.Length, 0.02);
        // Faint ink counts: a pale brown line on cream paper is only a little darker than the paper.
        var level = paper - Math.Max(10, (int)(0.15 * (paper - ink)));
        var thin = Thin(px, w, h, level, context);
        if (thin is null) return null;
        var (mask, thickness) = thin.Value;
        var spacing = Spacing(mask, w, h);
        if (spacing < 4) return null;
        context.Check();
        var lines = Trace(mask, w, h, spacing, context);
        if (lines.Count < 4 || lines.Count > MaxLines) return null;
        lines = Distinct(lines, spacing);
        var staves = Group(lines, h, Gap(lines, spacing));
        if (staves.Count == 0) return null;
        context.Check();
        // How bent the page is: per line the share of its length more than 0.15 of a spacing off the line's own median row; per staff
        // its median line; for the page its most bent staff (a clean page's traces lie on their rows, a stray stretch in a clef aside).
        var warp = staves.Max(s =>
        {
            var spacing = (s.Rows[^1] - s.Rows[0]) / (s.Rows.Length - 1);
            return s.Lines.Select(l =>
            {
                var ys = Enumerable.Range(0, (s.Right - s.Left) / 4 + 1).Select(i => l.At(s.Left + 4 * i)).ToList();
                var middle = ys.Order().ElementAt(ys.Count / 2);
                return ys.Count(y => Math.Abs(y - middle) > 0.15 * spacing) / (double)ys.Count;
            }).Order().ElementAt(s.Lines.Count / 2);
        });
        return (Remap(image, staves, paper, level, thickness, context), warp);
    }

    private static int Percentile(int[] histogram, int count, double share)
    {
        long seen = 0;
        for (var v = 0; v < 256; v++)
            if ((seen += histogram[v]) >= share * count) return v;
        return 0;
    }

    /// <summary>Thin ink: dark pixels whose upright run is at most twice the commonest line thickness (heads, beams and stems are left out),
    /// and that thickness.</summary>
    private static (bool[] Mask, int Thickness)? Thin(byte[] px, int w, int h, int level, ImportContext context)
    {
        var runs = new int[64];
        for (var x = 0; x < w; x += 3)
            for (int y = 0, run = 0; y <= h; y++)
            {
                if (y < h && px[y * w + x] <= level) { run++; continue; }
                if (run > 0) runs[Math.Min(run, 63)]++;
                run = 0;
            }
        if (runs.Sum() == 0) return null;
        var thickness = Math.Max(1, Array.IndexOf(runs, runs.Skip(1).Max()));
        var most = Math.Max(2, 2 * thickness + 1);
        var mask = new bool[w * h];
        for (var x = 0; x < w; x++)
        {
            if ((x & 255) == 0) context.Check();
            for (int y = 0, run = 0; y <= h; y++)
            {
                if (y < h && px[y * w + x] <= level) { run++; continue; }
                if (run is > 0 && run <= most) for (var k = y - run; k < y; k++) mask[k * w + x] = true;
                run = 0;
            }
        }
        return (mask, thickness);
    }

    /// <summary>The commonest distance between thin-ink rows in the page's middle strip (its autocorrelation's first clear peak); 0 for none.</summary>
    private static int Spacing(bool[] mask, int w, int h)
    {
        var profile = new double[h];
        int from = w / 3, to = 2 * w / 3;
        for (var y = 0; y < h; y++)
            for (var x = from; x < to; x++)
                if (mask[y * w + x]) profile[y]++;
        var mean = profile.Average();
        var top = Math.Min(h / 6, 160);
        if (top < 6) return 0;
        var scores = new double[top + 2];
        for (var lag = 3; lag <= top + 1; lag++)
            for (var y = 0; y + lag < h; y++) scores[lag] += (profile[y] - mean) * (profile[y + lag] - mean);
        var most = scores.Max();
        if (most <= 0) return 0;
        for (var lag = 4; lag <= top; lag++)
            if (scores[lag] >= 0.4 * most && scores[lag] >= scores[lag - 1] && scores[lag] >= scores[lag + 1]) return lag;
        return 0;
    }

    /// <summary>Lines followed from seeds: rows of thin ink in five upright strips, each followed both ways.</summary>
    private static List<Line> Trace(bool[] mask, int w, int h, int spacing, ImportContext context)
    {
        var lines = new List<Line>();
        var strip = Math.Clamp(w / 20, 16, 80);
        var step = Math.Max(2, spacing / 6);
        var reach = Math.Max(2, (int)Math.Round(0.15 * spacing));
        foreach (var share in new[] { 0.5, 0.3, 0.7, 0.15, 0.85 })
        {
            context.Check();
            var cx = (int)(share * w);
            int x0 = Math.Max(0, cx - strip / 2), x1 = Math.Min(w, cx + strip / 2);
            var profile = new int[h];
            for (var y = 0; y < h; y++)
                for (var x = x0; x < x1; x++)
                    if (mask[y * w + x]) profile[y]++;
            for (var y = 1; y + 1 < h; y++)
            {
                if (profile[y] < 0.35 * (x1 - x0) || profile[y] < profile[y - 1] || profile[y] < profile[y + 1]) continue;
                if (lines.Any(l => cx >= l.X0 && cx <= l.X1 && Math.Abs(l.At(cx) - y) < Math.Max(2, 0.3 * spacing))) continue;
                if (Follow(mask, w, h, cx, y, step, reach, spacing) is { } line) lines.Add(line);
                if (lines.Count > MaxLines) return lines;
                while (y + 1 < h && profile[y + 1] >= profile[y]) y++;
            }
        }
        return lines;
    }

    /// <summary>One line followed from (<paramref name="sx"/>, <paramref name="sy"/>) both ways: at each step the thin ink nearest the
    /// predicted row (within the reach) moves the line and its slope; a gap (a head, a beam, a break in the ink) is crossed on the slope for
    /// up to four spacings. Null when the line is shorter than eight spacings.</summary>
    private static Line? Follow(bool[] mask, int w, int h, int sx, int sy, int step, int reach, int spacing)
    {
        var right = Walk(mask, w, h, sx, sy, step, reach, spacing);
        var left = Walk(mask, w, h, sx, sy, -step, reach, spacing);
        var count = left.Count + right.Count - 1;
        if (count * step < 8 * spacing) return null;
        var ys = new double[count];
        for (var i = 0; i < left.Count; i++) ys[left.Count - 1 - i] = left[i];
        for (var i = 1; i < right.Count; i++) ys[left.Count - 1 + i] = right[i];
        // A light smoothing keeps one pixel's noise from bending the rows a glyph is moved by.
        var smooth = new double[count];
        for (var i = 0; i < count; i++)
        {
            double sum = 0;
            var n = 0;
            for (var k = Math.Max(0, i - 2); k <= Math.Min(count - 1, i + 2); k++) { sum += ys[k]; n++; }
            smooth[i] = sum / n;
        }
        return new Line { X0 = sx - (left.Count - 1) * step, Step = step, Ys = smooth };
    }

    private static List<double> Walk(bool[] mask, int w, int h, int sx, int sy, int step, int reach, int spacing)
    {
        var ys = new List<double> { Centre(mask, w, h, sx, sy) ?? sy };
        double y = ys[0], slope = 0;
        var gap = 0;
        var maxGap = Math.Max(2, 4 * spacing / Math.Abs(step));
        for (var x = sx + step; x >= 0 && x < w; x += step)
        {
            var predicted = y + slope * step;
            var found = Nearest(mask, w, h, x, predicted, reach + Math.Min(gap, 3));
            if (found is { } f)
            {
                // A ruled line bends gently: a steeper slope is a slur or a beam the line crossed, so the slope is held under 1 in 8.
                slope = Math.Clamp(0.8 * slope + 0.2 * (f - y) / step, -0.125, 0.125);
                y = f;
                gap = 0;
            }
            else
            {
                y = predicted;
                if (++gap > maxGap) break;
            }
            ys.Add(y);
        }
        // The steps past the last ink found are not the line.
        if (gap > 0) ys.RemoveRange(ys.Count - Math.Min(gap, ys.Count - 1), Math.Min(gap, ys.Count - 1));
        return ys;
    }

    /// <summary>The centre of the run of thin ink in column <paramref name="x"/> nearest <paramref name="y"/> within <paramref name="reach"/>.</summary>
    private static double? Nearest(bool[] mask, int w, int h, int x, double y, int reach)
    {
        var at = (int)Math.Round(y);
        for (var d = 0; d <= reach; d++)
            foreach (var row in d == 0 ? new[] { at } : new[] { at - d, at + d })
                if (row >= 0 && row < h && mask[row * w + x]) return Centre(mask, w, h, x, row);
        return null;
    }

    private static double? Centre(bool[] mask, int w, int h, int x, int y)
    {
        if (y < 0 || y >= h || !mask[y * w + x]) return null;
        int top = y, bottom = y;
        while (top > 0 && mask[(top - 1) * w + x]) top--;
        while (bottom + 1 < h && mask[(bottom + 1) * w + x]) bottom++;
        return (top + bottom) / 2.0;
    }

    /// <summary>Staves: 4 to 6 lines that overlap along most of their length, one under the other at gaps within 0.6 to 1.6 of the staff's mean gap so far
    /// and within half to twice the page's commonest spacing; every line runs along at least 60% of the staff (a short trace of a slur or a
    /// text line is no staff line).</summary>
    private static List<Staff> Group(List<Line> lines, int h, int pageSpacing)
    {
        var sorted = lines.OrderBy(l => l.At((l.X0 + l.X1) / 2.0)).ToList();
        var used = new HashSet<Line>();
        var staves = new List<Staff>();
        foreach (var first in sorted)
        {
            if (used.Contains(first)) continue;
            var group = new List<Line> { first };
            var gap = 0.0;
            foreach (var next in sorted)
            {
                if (used.Contains(next) || group.Contains(next)) continue;
                // A staff's lines are about as long as each other (a short trace of a slur or a text line beside a long line is not its neighbour).
                var ratio = (next.X1 - next.X0) / (double)Math.Max(1, first.X1 - first.X0);
                if (ratio < 0.6 || ratio > 1 / 0.6) continue;
                var last = group[^1];
                int from = Math.Max(last.X0, next.X0), to = Math.Min(last.X1, next.X1);
                if (to - from < 0.5 * Math.Min(last.X1 - last.X0, next.X1 - next.X0)) continue;
                var step = (next.At((from + to) / 2.0) - last.At((from + to) / 2.0));
                if (step <= 2) continue;
                if (gap == 0)
                {
                    if (step > Math.Min(h / 6.0, 2 * pageSpacing)) break;
                    if (step < 0.5 * pageSpacing) continue;
                    gap = step;
                }
                else if (step > 1.6 * gap) break;
                else if (step < 0.6 * gap) continue;
                group.Add(next);
                gap = (next.At((from + to) / 2.0) - group[0].At((from + to) / 2.0)) / (group.Count - 1);
                if (group.Count == 6) break;
            }
            if (group.Count < 4) continue;
            // Each line kept where it steadily lies; when that leaves the staff uneven (a trace that slid off its line), fitted evenly.
            var traced = group.Select(l => (double[])l.Ys.Clone()).ToList();
            Repair(group, true);
            if (!Even(group))
            {
                for (var k = 0; k < group.Count; k++) Array.Copy(traced[k], group[k].Ys, traced[k].Length);
                Repair(group, false);
            }
            if (!Even(group)) continue;
            var span = group.Max(l => l.X1) - group.Min(l => l.X0);
            if (group.Any(l => l.X1 - l.X0 < 0.6 * span)) continue;
            foreach (var line in group) used.Add(line);
            int left = (int)group.Select(l => (double)l.X0).Order().ElementAt(group.Count / 2), right = (int)group.Select(l => (double)l.X1).Order().ElementAt(group.Count / 2);
            var xs = Enumerable.Range(0, 9).Select(i => left + (right - left) * i / 8.0).ToList();
            var top = xs.Select(x => group[0].At(x)).Order().ElementAt(xs.Count / 2);
            var spacing = xs.Select(x => (group[^1].At(x) - group[0].At(x)) / (group.Count - 1)).Order().ElementAt(xs.Count / 2);
            staves.Add(new Staff(group, group.Select((_, k) => top + k * spacing).ToArray(), left, right));
        }
        // Rows in page order, staves never overlapping: a staff that would cross the one above it is left as it is.
        var kept = new List<Staff>();
        foreach (var staff in staves.OrderBy(s => s.Rows[0]))
            if (kept.Count == 0 || staff.Rows[0] > kept[^1].Rows[^1] + 1) kept.Add(staff);
        return kept;
    }

    /// <summary>Puts back where it belongs each point of a staff line that strayed (into a clef's curve or onto its neighbour where the line was
    /// hidden): at each point the staff's lines are fitted as evenly spaced (the median of their pairwise steps, so one stray line does not
    /// move the fit), and a point more than 0.4 of a step off the fit is moved onto it; with <paramref name="keepRuled"/>, a point is judged
    /// instead from where its line steadily lies nearby (a hand-ruled staff's gaps are uneven all along) and moved there.</summary>
    private static void Repair(List<Line> group, bool keepRuled)
    {
        var at = new double[group.Count];
        var steps = new List<double>();
        var offsets = new double[group.Count];
        foreach (var line in group)
        {
            var k = group.IndexOf(line);
            // Each point's distance from the fit and the step there, before any point is moved.
            var off = new (double Off, double Step)[line.Ys.Length];
            for (var i = 0; i < line.Ys.Length; i++)
            {
                var x = line.X0 + i * line.Step;
                for (var j = 0; j < group.Count; j++) at[j] = j == k ? line.Ys[i] : group[j].At(x);
                steps.Clear();
                for (var a = 0; a < group.Count; a++)
                    for (var c = a + 1; c < group.Count; c++) steps.Add((at[c] - at[a]) / (c - a));
                steps.Sort();
                var step = steps[steps.Count / 2];
                if (step <= 0) { off[i] = (double.NaN, 0); continue; }
                for (var j = 0; j < group.Count; j++) offsets[j] = at[j] - j * step;
                Array.Sort(offsets);
                off[i] = (line.Ys[i] - (offsets[group.Count / 2] + k * step), step);
            }
            if (off.All(o => double.IsNaN(o.Off))) continue;
            var mean = off.Where(o => !double.IsNaN(o.Off)).Average(o => o.Step);
            // A line ruled off the even spacing lies the same way off it for eight gaps either side (four fifths of the points within 0.15 of
            // a gap, under half a gap off): there it is judged from where it lies; a line whose distance wanders, from the even fit itself.
            var reach = Math.Max(4, (int)(8 * mean / line.Step));
            var near = new List<double>();
            var moved = (double[])line.Ys.Clone();
            for (var i = 0; i < line.Ys.Length; i++)
            {
                if (double.IsNaN(off[i].Off)) continue;
                near.Clear();
                for (var j = Math.Max(0, i - reach); j <= Math.Min(line.Ys.Length - 1, i + reach); j++) if (!double.IsNaN(off[j].Off)) near.Add(off[j].Off);
                near.Sort();
                var median = near[near.Count / 2];
                var steady = Math.Abs(median) < 0.45 * mean && near.Count(o => Math.Abs(o - median) <= 0.15 * mean) >= 0.8 * near.Count;
                var usual = keepRuled && steady ? median : 0;
                if (Math.Abs(off[i].Off - usual) > 0.4 * off[i].Step) moved[i] += usual - off[i].Off;
            }
            Array.Copy(moved, line.Ys, moved.Length);
        }
    }

    /// <summary>The commonest gap between neighbouring traced lines (a closer measure than the strip's profile on an unevenly ruled page);
    /// <paramref name="spacing"/> when there are too few.</summary>
    private static int Gap(List<Line> lines, int spacing)
    {
        var sorted = lines.Select(l => l.At((l.X0 + l.X1) / 2.0)).Order().ToList();
        var gaps = sorted.Zip(sorted.Skip(1), (a, b) => b - a).Where(g => g >= 0.5 * spacing && g <= 2.5 * spacing).Order().ToList();
        return gaps.Count < 3 ? spacing : (int)Math.Round(gaps[gaps.Count / 2]);
    }

    /// <summary>One trace per line: of two traces that keep within a third of a spacing of each other along most of their shared length (seeds
    /// from two strips that followed the same line), the longer.</summary>
    private static List<Line> Distinct(List<Line> lines, int spacing)
    {
        var kept = new List<Line>();
        foreach (var line in lines.OrderByDescending(l => l.X1 - l.X0))
        {
            var same = kept.Any(k =>
            {
                int from = Math.Max(k.X0, line.X0), to = Math.Min(k.X1, line.X1);
                if (to - from < 0.5 * (line.X1 - line.X0)) return false;
                var near = Enumerable.Range(0, 9).Count(i => Math.Abs(k.At(from + (to - from) * i / 8.0) - line.At(from + (to - from) * i / 8.0)) < spacing / 3.0);
                return near >= 6;
            });
            if (!same) kept.Add(line);
        }
        return kept;
    }

    /// <summary>Whether the lines keep a steady spacing along their shared length: at nine points every gap is within 0.5 to 1.7 of the
    /// staff's gap there (a line that slipped onto its neighbour, or two traces of one line, are not a staff).</summary>
    private static bool Even(List<Line> group)
    {
        int from = group.Max(l => l.X0), to = group.Min(l => l.X1);
        if (to <= from) return false;
        for (var i = 0; i <= 8; i++)
        {
            var x = from + (to - from) * i / 8.0;
            var mean = (group[^1].At(x) - group[0].At(x)) / (group.Count - 1);
            if (mean <= 2) return false;
            for (var k = 1; k < group.Count; k++)
            {
                var gap = group[k].At(x) - group[k - 1].At(x);
                if (gap < 0.5 * mean || gap > 1.7 * mean) return false;
            }
        }
        return true;
    }

    /// <summary>Every column moved so each staff's lines lie on its rows (between and beyond them in proportion), and the line ink on the rows darkened.</summary>
    private static GreyImage Remap(GreyImage image, List<Staff> staves, int paper, int level, int thickness, ImportContext context)
    {
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        var pixels = new byte[src.Length];
        var from = new List<double>();
        var to = new List<double>();
        for (var x = 0; x < w; x++)
        {
            if ((x & 127) == 0) context.Check();
            from.Clear();
            to.Clear();
            foreach (var staff in staves)
                for (var k = 0; k < staff.Lines.Count; k++)
                {
                    var y = staff.Lines[k].At(x);
                    if (from.Count > 0 && (y <= from[^1] || staff.Rows[k] <= to[^1])) continue;   // never fold the page over
                    from.Add(y);
                    to.Add(staff.Rows[k]);
                }
            var i = 0;
            for (var y = 0; y < h; y++)
            {
                while (i < to.Count && to[i] < y) i++;
                double source;
                if (to.Count == 0) source = y;
                else if (i == 0) source = from[0] + (y - to[0]);
                else if (i == to.Count) source = from[^1] + (y - to[^1]);
                else source = from[i - 1] + (from[i] - from[i - 1]) * (y - to[i - 1]) / Math.Max(1e-6, to[i] - to[i - 1]);
                pixels[y * w + x] = Sample(src, w, h, x, source, paper);
            }
        }
        // Each straight row is inked where the moved line has ink within a line's thickness and a pixel of it (a bent line lands a pixel or
        // two off its row), so a pale or wavering line is found like a printed one; where the page has no line ink, none is drawn.
        var line = (byte)Math.Clamp((int)(0.7 * paper), 0, 255);
        var half = Math.Max(0, thickness / 2);
        var near = thickness + 1;
        foreach (var staff in staves)
            foreach (var row in staff.Rows)
            {
                var centre = (int)Math.Round(row);
                for (var x = Math.Max(0, staff.Left); x <= Math.Min(w - 1, staff.Right); x++)
                {
                    var inked = false;
                    for (var y = Math.Max(0, centre - near); y <= Math.Min(h - 1, centre + near) && !inked; y++) inked = pixels[y * w + x] <= level;
                    if (!inked) continue;
                    for (var y = Math.Max(0, centre - half); y <= Math.Min(h - 1, centre + half); y++) pixels[y * w + x] = Math.Min(pixels[y * w + x], line);
                }
            }
        return image with { Pixels = pixels };
    }

    private static byte Sample(byte[] src, int w, int h, int x, double y, int paper)
    {
        if (y < 0 || y > h - 1) return (byte)paper;
        var y0 = (int)y;
        var y1 = Math.Min(h - 1, y0 + 1);
        var t = y - y0;
        return (byte)Math.Round(src[y0 * w + x] * (1 - t) + src[y1 * w + x] * t);
    }
}
