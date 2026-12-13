namespace TabForge.Services.Import;

/// <summary>A staff found in a page picture, in pixels (y down): its ends and line rows, top line first, and whether it is a tab staff.</summary>
internal sealed record RasterStaff(double Left, double Right, double[] Ys, bool IsTab)
{
    public double Spacing => (Ys[^1] - Ys[0]) / (Ys.Length - 1);
    public double Top => Ys[0];
    public double Bottom => Ys[^1];
}

/// <summary>A vertical stroke at least a short tab staff tall (bar lines, the system's left line), in pixels.</summary>
internal readonly record struct RasterVertical(double X, int Top, int Bottom, int Width);

// Owns: the levels of one page picture (paper, ink, the glyph threshold by Otsu on non-paper pixels, the line threshold at 0.8 of
//   paper), its staff lines (thin horizontal ink rows, equally spaced groups with the same ends; a scan's dark page edge, a ledger-line
//   row or a pale frame line is no staff line), the kind of each staff and its vertical strokes (one per double or repeat bar).
// Does not own: decoding (PdfImageRef), glyphs (RasterGlyphs) or rhythm (RasterRhythm).
// Tests: PdfRasterImportTests.
/// <summary>The geometry of one page picture that everything else is measured against. Every distance is relative to the staff spacing.</summary>
internal sealed class RasterPage
{
    private readonly byte[] _px;

    private RasterPage(GreyImage image)
    {
        Image = image;
        _px = image.Pixels;
    }

    public GreyImage Image { get; }
    public int Width => Image.Width;
    public int Height => Image.Height;
    public int Paper { get; private set; }
    /// <summary>The page was flattened along traced staff lines (RasterStaffTracker): a hand-ruled or bent page, whose heads sit less exactly.</summary>
    public bool Tracked { get; set; }
    /// <summary>The page's ink was pale and was darkened before it was measured: thin strokes may have broken into pieces.</summary>
    public bool Faint { get; set; }
    public int Ink { get; private set; }
    /// <summary>Pixels at or below this are glyph ink (digits, heads, stems, beams); grey staff lines usually lie above it.</summary>
    public int GlyphLevel { get; private set; }
    /// <summary>Pixels at or below this are line ink (staff and bar lines included).</summary>
    public int LineLevel { get; private set; }
    /// <summary>Pixels at or below this may be part of a staff line: a thin grey line that falls between two pixel rows paints both of them pale.</summary>
    public int FaintLevel { get; private set; }
    public int LineThickness { get; private set; }
    public List<RasterStaff> Staves { get; } = new();
    public List<RasterVertical> Verticals { get; } = new();
    /// <summary>The median tab line spacing (0 when the page has no tab staff).</summary>
    public double TabSpacing { get; private set; }
    /// <summary>A 5-line staff was taken for a tab staff from its spacing alone.</summary>
    public bool KindGuessed { get; private set; }

    /// <summary>The line spacing, in pixels, below which a picture is enlarged before its glyphs are read (small screenshots and low-resolution scans).</summary>
    public const double ReadableSpacing = 14;
    /// <summary>Below this line spacing (a 150 dpi scan) a picture is still doubled: its digits are only nine pixels tall.</summary>
    private const double DoubledSpacing = 18;
    private const long MaxEnlargedPixels = 30_000_000;

    /// <summary>The median line spacing of every staff found (0 when there is none).</summary>
    public double StaffSpacing
    {
        get
        {
            var all = Staves.Select(s => s.Spacing).Order().ToList();
            return all.Count == 0 ? 0 : all[all.Count / 2];
        }
    }

    /// <summary>How many times larger a picture whose staves are <paramref name="spacing"/> pixels apart is read (1 = as it is).</summary>
    public static int EnlargeFactor(GreyImage image, double spacing)
    {
        if (spacing <= 0 || spacing >= DoubledSpacing) return 1;
        var factor = Math.Clamp((int)Math.Ceiling(ReadableSpacing / spacing), 2, 4);
        while (factor > 1 && (long)image.Width * image.Height * factor * factor > MaxEnlargedPixels) factor--;
        return factor;
    }

    /// <summary>A copy <paramref name="factor"/> times larger each way, every pixel repeated (no smoothing: the holes and gaps of small glyphs stay
    /// as they were, and shrinking a glyph back gives exactly its own pixels).</summary>
    public static GreyImage Enlarged(GreyImage image, int factor, ImportContext context, bool smooth = false)
    {
        if (smooth) return Smoothly(image, factor, context);
        int w = image.Width * factor, h = image.Height * factor, sw = image.Width;
        var src = image.Pixels;
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            var row = (y / factor) * sw;
            for (var x = 0; x < w; x++) pixels[y * w + x] = src[row + x / factor];
        }
        return new GreyImage(w, h, pixels);
    }

    /// <summary>A copy <paramref name="factor"/> times larger, interpolated between pixel centres: for a scan whose small glyphs are drawn
    /// in anti-aliased grey one pixel wide, so their strokes stay joined where a threshold would break them.</summary>
    private static GreyImage Smoothly(GreyImage image, int factor, ImportContext context)
    {
        int sw = image.Width, sh = image.Height, w = sw * factor, h = sh * factor;
        var src = image.Pixels;
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            var fy = Math.Clamp((y + 0.5) / factor - 0.5, 0, sh - 1);
            int y0 = (int)fy, y1 = Math.Min(sh - 1, y0 + 1);
            var ty = fy - y0;
            for (var x = 0; x < w; x++)
            {
                var fx = Math.Clamp((x + 0.5) / factor - 0.5, 0, sw - 1);
                int x0 = (int)fx, x1 = Math.Min(sw - 1, x0 + 1);
                var tx = fx - x0;
                var top = src[y0 * sw + x0] * (1 - tx) + src[y0 * sw + x1] * tx;
                var bottom = src[y1 * sw + x0] * (1 - tx) + src[y1 * sw + x1] * tx;
                pixels[y * w + x] = (byte)Math.Round(top * (1 - ty) + bottom * ty);
            }
        }
        return new GreyImage(w, h, pixels);
    }

    /// <summary>How many times the picture was enlarged before it was read (1 = as it came).</summary>
    public int Scale { get; private init; } = 1;

    public byte At(int x, int y) => _px[y * Image.Width + x];
    public bool IsGlyph(int x, int y) => _px[y * Image.Width + x] <= GlyphLevel;
    /// <summary>Ink strength 0..1 of a pixel (paper 0, the page's ink level 1).</summary>
    public float InkOf(int x, int y) => InkOfLevel(_px[y * Image.Width + x]);

    /// <summary>Ink strength 0..1 of a grey level.</summary>
    public float InkOfLevel(int level) => Math.Clamp((Paper - level) / (float)Math.Max(1, Paper - Ink), 0, 1);

    /// <summary>Levels, staves and verticals of <paramref name="image"/> (a dark page is inverted first).</summary>
    public static RasterPage Analyse(GreyImage image, ImportContext context, int scale = 1)
    {
        var page = new RasterPage(image) { Scale = scale };
        page.Levels();
        context.Check();
        var lines = page.Lines(context);
        page.GroupStaves(lines);
        context.Check();
        // Textured or stained paper as dark as a pale line fills the gaps of a small staff, which then reads as one thick band (or not at all):
        // the lines are looked for again at the line level, and that reading kept when it finds staves.
        if (page.Staves.Count == 0 || page.LineThickness >= 0.35 * page.StaffSpacing)
        {
            var again = new RasterPage(image) { Scale = scale };
            again.Levels();   // the pixels are black on white by now: they are not turned again
            again.FaintLevel = again.LineLevel;
            again.GroupStaves(again.Lines(context));
            if (again.Staves.Count > 0 && again.LineThickness < 0.35 * again.StaffSpacing) page = again;
            context.Check();
        }
        if (page.Staves.Count > 0) page.FindVerticals(context);
        return page;
    }

    private void Levels()
    {
        var histogram = new long[256];
        foreach (var p in _px) histogram[p]++;
        var mode = Array.IndexOf(histogram, histogram.Max());
        if (mode < 128)
        {
            for (var i = 0; i < _px.Length; i++) _px[i] = (byte)(255 - _px[i]);   // white on black: read as black on white
            Array.Reverse(histogram);
            mode = 255 - mode;
        }
        Paper = mode;
        LineLevel = (int)(0.8 * Paper);
        FaintLevel = (int)(0.9 * Paper);
        // Otsu over the pixels that are clearly not paper: it separates black glyphs from grey lines and anti-aliasing.
        var limit = (int)(0.9 * Paper);
        double total = 0, sum = 0;
        for (var v = 0; v < limit; v++) { total += histogram[v]; sum += v * (double)histogram[v]; }
        double best = -1, below = 0, belowSum = 0;
        var threshold = limit / 2;
        for (var t = 0; t < limit; t++)
        {
            below += histogram[t];
            belowSum += t * (double)histogram[t];
            if (below == 0 || below == total) continue;
            double mb = belowSum / below, mf = (sum - belowSum) / (total - below);
            var between = below * (total - below) * (mb - mf) * (mb - mf);
            if (between > best) { best = between; threshold = t; }
        }
        double inkCount = 0, inkSum = 0;
        for (var v = 0; v <= threshold; v++) { inkCount += histogram[v]; inkSum += v * (double)histogram[v]; }
        Ink = inkCount > 0 ? (int)(inkSum / inkCount) : 0;
        GlyphLevel = Math.Clamp(threshold, Ink + (Paper - Ink) / 4, Ink + 3 * (Paper - Ink) / 5);
    }

    /// <summary>Rows where thin runs of line ink (at most twice the most common line thickness tall) cover a quarter of the width, as
    /// lines: centre row, thickness and ends. Beams and note heads are thick, so they do not join the lines they cross.</summary>
    private List<RasterLine> Lines(ImportContext context)
    {
        int w = Width, h = Height;
        var runs = new int[64];
        // Only runs whose middle lies on 13 pixels of ink across count: speckle and a text page's thin strokes would otherwise set the thickness to 1.
        bool Across(int x, int y)
        {
            for (var dx = -6; dx <= 6; dx++) if (_px[y * w + x + dx] > FaintLevel) return false;
            return true;
        }
        for (var x = 6; x < w - 6; x += 4)
            for (int y = 0, run = 0; y <= h; y++)
            {
                if (y < h && _px[y * w + x] <= FaintLevel) { run++; continue; }
                if (run > 0 && Across(x, y - (run + 1) / 2)) runs[Math.Min(run, 63)]++;
                run = 0;
            }
        LineThickness = Math.Max(1, Array.IndexOf(runs, runs.Skip(1).Max()));
        var thin = Math.Max(2, 2 * LineThickness);
        var score = new int[h];
        for (var x = 0; x < w; x++)
        {
            if ((x & 255) == 0) context.Check();
            for (int y = 0, run = 0; y <= h; y++)
            {
                if (y < h && _px[y * w + x] <= FaintLevel) { run++; continue; }
                if (run is > 0 && run <= thin) for (var k = y - run; k < y; k++) score[k]++;
                run = 0;
            }
        }
        var lines = new List<RasterLine>();
        var minRun = Math.Max(8, w / 100);
        var joinGap = LineThickness + 2;
        for (var y = 0; y < h; y++)
        {
            if (score[y] < w / 4) continue;
            int from = y, left = w, right = 0;
            double weight = 0, centre = 0;
            for (; y < h && score[y] >= w / 4; y++)
            {
                weight += score[y];
                centre += score[y] * (double)y;
                // A broken line (a worn copy, a faint scan) is joined across gaps of up to a line thickness and two pixels.
                for (int x = 0, run = 0, start = 0, gap = 0; x <= w; x++)
                {
                    if (x < w && _px[y * w + x] <= FaintLevel) { if (run == 0) start = x; run = x - start + 1; gap = 0; continue; }
                    if (x < w && run > 0 && ++gap <= joinGap) continue;
                    if (run >= minRun && !Upright(start, start + run - 1, y, 3 * thin)) { left = Math.Min(left, start); right = Math.Max(right, start + run - 1); }
                    run = 0;
                    gap = 0;
                }
            }
            if (y - from <= 3 * thin && right > left) lines.Add(Measured(centre / weight, left, right, from, y));
        }
        return lines;
    }

    /// <summary>Whether most columns of a run on row <paramref name="y"/> are solid ink from <paramref name="reach"/> rows above to as far below: the dark
    /// band a scan's page edge leaves, which crosses every row and would stretch each staff line out to the edge.</summary>
    private bool Upright(int x0, int x1, int y, int reach)
    {
        if (y - reach < 0 || y + reach >= Height) return false;
        var inked = 0;
        for (var x = x0; x <= x1; x++)
        {
            var solid = true;
            for (var r = y - reach; r <= y + reach && solid; r++) solid = _px[r * Width + x] <= FaintLevel;
            if (solid) inked++;
        }
        return inked > (x1 - x0 + 1) / 2;
    }

    /// <summary>A line found on rows <paramref name="from"/> to <paramref name="to"/> (exclusive) with how much of its length holds ink and how dark.</summary>
    private RasterLine Measured(double y, int left, int right, int from, int to)
    {
        int covered = 0, w = Width;
        long dark = 0;
        for (var x = left; x <= right; x++)
        {
            var least = 255;
            for (var r = Math.Max(0, from - 1); r <= Math.Min(Height - 1, to); r++) least = Math.Min(least, _px[r * w + x]);
            if (least > FaintLevel) continue;
            covered++;
            dark += Paper - least;
        }
        var cover = covered / (double)(right - left + 1);
        return new RasterLine(y, left, right, cover, covered == 0 ? 0 : dark / (double)covered / Math.Max(1, Paper));
    }

    /// <summary>A staff line: its centre row, ends, the share of its length that holds ink and its mean darkness (0 paper, 1 black).</summary>
    private readonly record struct RasterLine(double Y, int Left, int Right, double Cover, double Dark);

    /// <summary>A group's end lines that are not staff lines of it: a ledger-line row over chords or a beam (much of its length bare) or a pale
    /// frame or page edge just past the last line (far paler than the staff's lines). They are dropped while more than five lines are left (a faint top line of a notation staff
    /// must not leave a 4-line group, which would pass for tab).</summary>
    private static List<RasterLine> Trimmed(List<RasterLine> group)
    {
        bool Stray(RasterLine line, List<RasterLine> others)
        {
            var cover = others.Select(l => l.Cover).Order().ElementAt(others.Count / 2);
            var dark = others.Select(l => l.Dark).Order().ElementAt(others.Count / 2);
            // A thin line between two pixel rows paints both half grey, so only a line under 0.4 of the others' darkness is pale.
            return line.Cover < 0.7 * cover || line.Dark < 0.4 * dark;
        }
        while (group.Count > 5)
        {
            if (Stray(group[0], group.Skip(1).ToList())) group = group.Skip(1).ToList();
            else if (Stray(group[^1], group.Take(group.Count - 1).ToList())) group = group.Take(group.Count - 1).ToList();
            else break;
        }
        return group;
    }

    /// <summary>Runs of 4 to 8 evenly spaced lines (each gap within 20% of the mean so far: a hand-ruled or stretched staff is uneven) with the same ends
    /// make a staff. Tab staves are told apart from notation staves by spacing: any staff with other than 5 lines
    /// sets the tab spacing; with 5-line staves only, the wider of two spacings at least 1.4 apart.</summary>
    private void GroupStaves(List<RasterLine> lines)
    {
        var groups = new List<List<RasterLine>>();
        for (var i = 0; i < lines.Count;)
        {
            var group = new List<RasterLine> { lines[i] };
            var gap = 0.0;
            var skipped = false;
            for (var j = i + 1; j < lines.Count; j++)
            {
                var next = lines[j];
                // One end may stray (a label or a clef's ink touching the line on its row): the other must agree.
                if (Math.Abs(next.Left - group[0].Left) > 0.03 * Width && Math.Abs(next.Right - group[0].Right) > 0.03 * Width) { skipped = true; continue; }
                // A staff's first two lines have no other line between them: lines of evenly spaced systems are no staff.
                if (gap == 0 && skipped) break;
                var step = next.Y - group[^1].Y;
                // Lines at least 1.5 times their thickness apart (a small picture's staff is about 5 pixels a space, its lines 1 to 3 thick).
                if (gap == 0 && step >= Math.Max(3, 1.5 * LineThickness) && step <= Height / 4.5) gap = step;   // a cut-out of one staff is barely taller than it
                else if (gap == 0 || Math.Abs(step - gap) > (Scale >= 3 && gap <= 5.3 * Scale ? Math.Max(Scale, 0.2 * gap) : 0.2 * gap)) break;
                group.Add(next);
                if (group.Count > 2) gap = (next.Y - group[0].Y) / (group.Count - 1);
                if (group.Count == 8) break;
            }
            if (group.Count >= 4) { groups.Add(Trimmed(group)); i = lines.IndexOf(group[^1]) + 1; }
            else i++;
        }
        static double Gap(List<RasterLine> g) => (g[^1].Y - g[0].Y) / (g.Count - 1);
        // Low notes under a notation staff put a row of ledger lines one gap below it: a 6-line group much narrower than the tab staves
        // of the page is that staff, without its weaker outer line.
        if (groups.Count > 1)
        {
            var wide = groups.Max(Gap);
            for (var i = 0; i < groups.Count; i++)
                if (groups[i] is { Count: 6 } g && Gap(g) < 0.7 * wide)
                    groups[i] = g[0].Cover < g[^1].Cover ? g.Skip(1).ToList() : g.Take(5).ToList();
        }
        // A 4-line group among 5-line staves of its own spacing that mostly start with a G clef, with no group of another count, is a notation
        // staff whose faint first or last line was missed (a worn scan, a manuscript): it gets that line back rather than turning every staff
        // on the page into tab. Without clefs the 5-line staves may be number tablature (Italian, Spanish), and the 4-line group says tab.
        var fives = groups.Where(g => g.Count == 5).Select(Gap).Order().ToList();
        if (fives.Count >= 1 && groups.All(g => g.Count is 4 or 5) && groups.Any(g => g.Count == 4)
            && 2 * groups.Count(g => g.Count == 5 && RasterGlyphs.HasClef(this, Staff(g, false))) > fives.Count)
        {
            var usual = fives[fives.Count / 2];
            for (var i = 0; i < groups.Count; i++)
                if (groups[i].Count == 4 && Math.Abs(Gap(groups[i]) - usual) <= 0.12 * usual) groups[i] = Completed(groups[i], Gap(groups[i]));
        }
        var tabGaps = groups.Where(g => g.Count != 5).Select(Gap).Order().ToList();
        if (tabGaps.Count == 0 && groups.Count > 0)
        {
            double narrow = groups.Min(Gap), wide = groups.Max(Gap);
            // Tab under notation comes in pairs: one odd staff of another spacing (a smaller last system, a misread scan) is no tab.
            var wides = groups.Count(g => Gap(g) >= 0.75 * wide);
            if (wide >= 1.4 * narrow && 2 * Math.Min(wides, groups.Count - wides) >= Math.Max(wides, groups.Count - wides))
            {
                tabGaps = groups.Select(Gap).Where(g => g >= 0.75 * wide).Order().ToList();
                KindGuessed = true;
            }
        }
        if (tabGaps.Count == 0)
        {
            // Notation only: every 5-line staff is read for its notes.
            foreach (var g in groups.Where(g => g.Count == 5)) Staves.Add(Staff(g, false));
            return;
        }
        TabSpacing = tabGaps[tabGaps.Count / 2];
        foreach (var g in groups)
        {
            // A 5-line staff is a tab only near the tab spacing: notation drawn 0.8 as wide as the tab under it is still notation.
            var isTab = Gap(g) >= (g.Count == 5 && !KindGuessed ? 0.85 : 0.75) * TabSpacing;
            if (!isTab && g.Count != 5) continue;   // a staff cut by the page edge, or another kind of ruling
            Staves.Add(Staff(g, isTab));
        }
    }

    /// <summary>A 4-line group with a fifth line one gap above or below, on the side whose row holds more ink.</summary>
    private List<RasterLine> Completed(List<RasterLine> group, double gap)
    {
        int left = group.Min(l => l.Left), right = group.Max(l => l.Right);
        int Ink(double y)
        {
            var count = 0;
            for (var r = (int)Math.Round(y) - 1; r <= (int)Math.Round(y) + 1; r++)
                if (r >= 0 && r < Height)
                    for (var x = left; x <= right; x++) if (_px[r * Width + x] <= FaintLevel) count++;
            return count;
        }
        double above = group[0].Y - gap, below = group[^1].Y + gap;
        var line = group[0] with { Y = Ink(above) >= Ink(below) ? above : below };
        return line.Y < group[0].Y ? group.Prepend(line).ToList() : group.Append(line).ToList();
    }

    private static RasterStaff Staff(List<RasterLine> lines, bool isTab)
    {
        var lefts = lines.Select(l => l.Left).Order().ToList();
        var rights = lines.Select(l => l.Right).Order().ToList();
        return new RasterStaff(lefts[lefts.Count / 2], rights[rights.Count / 2], lines.Select(l => l.Y).ToArray(), isTab);
    }

    /// <summary>The strokes of one double, final or repeat bar (":||:" draws four strokes over two spacings) kept as its first stroke: strokes that overlap
    /// in height, each within 1.5 tab spacings of the one before, are one bar line; otherwise the bar finder, which joins only strokes within 1.5 spacings
    /// of a bar's first stroke, makes an empty bar between the two halves of a repeat sign. A page with no tab keeps every stroke.</summary>
    public static List<RasterVertical> OneStrokePerBar(List<RasterVertical> verticals, double tabSpacing)
    {
        if (tabSpacing <= 0) return verticals;
        var kept = new List<RasterVertical>();
        var last = new Dictionary<int, RasterVertical>();   // the latest stroke of each kept bar, by its index in kept
        foreach (var v in verticals.OrderBy(v => v.X))
        {
            var bar = last.Where(p => v.X - p.Value.X <= 1.5 * tabSpacing && Math.Min(v.Bottom, p.Value.Bottom) - Math.Max(v.Top, p.Value.Top) > tabSpacing)
                .Select(p => p.Key).DefaultIfEmpty(-1).Max();
            if (bar >= 0)
            {
                // A short stroke just before a bar line (a digit's upright, a stem in a coarse picture) gives way to the bar line itself.
                if (kept[bar].Bottom - kept[bar].Top < 0.8 * (v.Bottom - v.Top)) kept[bar] = v;
                last[bar] = v;
                continue;
            }
            kept.Add(v);
            last[kept.Count - 1] = v;
        }
        return kept;
    }

    /// <summary>Vertical runs of line ink at least 0.9 of a 4-line tab staff tall, adjacent columns joined; wider than half a tab spacing is no line.</summary>
    private void FindVerticals(ImportContext context)
    {
        var sp = TabSpacing > 0 ? TabSpacing : StaffSpacing;
        int w = Width, h = Height, minLength = (int)(0.9 * 3 * sp);
        var open = new List<(int X0, int X1, int Top, int Bottom, double SumX, int Columns)>();
        var done = new List<(int X0, int X1, int Top, int Bottom, double SumX, int Columns)>();
        for (var x = 0; x <= w; x++)
        {
            if ((x & 255) == 0) context.Check();
            var next = new List<(int X0, int X1, int Top, int Bottom, double SumX, int Columns)>();
            if (x < w)
                for (int y = 0, run = 0; y <= h; y++)
                {
                    if (y < h && _px[y * w + x] <= LineLevel) { run++; continue; }
                    if (run >= minLength)
                    {
                        int top = y - run, bottom = y - 1;
                        var at = open.FindIndex(o => o.X1 == x - 1 && Math.Min(o.Bottom, bottom) - Math.Max(o.Top, top) > run / 2);
                        if (at >= 0) { var o = open[at]; open.RemoveAt(at); next.Add((o.X0, x, Math.Min(o.Top, top), Math.Max(o.Bottom, bottom), o.SumX + x, o.Columns + 1)); }
                        else next.Add((x, x, top, bottom, x, 1));
                    }
                    run = 0;
                }
            done.AddRange(open);
            open = next;
        }
        foreach (var v in done.Where(v => v.Columns <= Math.Max(3, 0.5 * sp)).OrderBy(v => v.SumX / v.Columns))
            Verticals.Add(new RasterVertical(v.SumX / v.Columns, v.Top, v.Bottom, v.Columns));
    }
}
