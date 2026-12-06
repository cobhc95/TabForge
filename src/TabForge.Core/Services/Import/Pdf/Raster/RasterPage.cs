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
//   paper), its staff lines (thin horizontal ink rows, equally spaced groups with the same ends), the kind of each staff and its vertical strokes.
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
    private List<(double Y, int Left, int Right)> Lines(ImportContext context)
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
        var lines = new List<(double, int, int)>();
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
                    if (run >= minRun) { left = Math.Min(left, start); right = Math.Max(right, start + run - 1); }
                    run = 0;
                    gap = 0;
                }
            }
            if (y - from <= 3 * thin && right > left) lines.Add((centre / weight, left, right));
        }
        return lines;
    }

    /// <summary>Runs of 4 to 8 evenly spaced lines (each gap within 20% of the mean so far: a hand-ruled or stretched staff is uneven) with the same ends
    /// make a staff. Tab staves are told apart from notation staves by spacing: any staff with other than 5 lines
    /// sets the tab spacing; with 5-line staves only, the wider of two spacings at least 1.4 apart.</summary>
    private void GroupStaves(List<(double Y, int Left, int Right)> lines)
    {
        var groups = new List<List<(double Y, int Left, int Right)>>();
        for (var i = 0; i < lines.Count;)
        {
            var group = new List<(double Y, int Left, int Right)> { lines[i] };
            var gap = 0.0;
            for (var j = i + 1; j < lines.Count; j++)
            {
                var next = lines[j];
                // One end may stray (a label or a clef's ink touching the line on its row): the other must agree.
                if (Math.Abs(next.Left - group[0].Left) > 0.03 * Width && Math.Abs(next.Right - group[0].Right) > 0.03 * Width) continue;
                var step = next.Y - group[^1].Y;
                // Lines at least twice their thickness apart (a small picture's staff is about 5 pixels a space, its lines 1 to 2 thick).
                if (gap == 0 && step >= Math.Max(3, 2 * LineThickness) && step <= Height / 4.5) gap = step;   // a cut-out of one staff is barely taller than it
                else if (gap == 0 || Math.Abs(step - gap) > 0.2 * gap) break;
                group.Add(next);
                if (group.Count > 2) gap = (next.Y - group[0].Y) / (group.Count - 1);
                if (group.Count == 8) break;
            }
            if (group.Count >= 4) { groups.Add(group); i = lines.IndexOf(group[^1]) + 1; }
            else i++;
        }
        static double Gap(List<(double Y, int Left, int Right)> g) => (g[^1].Y - g[0].Y) / (g.Count - 1);
        var tabGaps = groups.Where(g => g.Count != 5).Select(Gap).Order().ToList();
        if (tabGaps.Count == 0 && groups.Count > 0)
        {
            double narrow = groups.Min(Gap), wide = groups.Max(Gap);
            if (wide >= 1.4 * narrow) { tabGaps = groups.Select(Gap).Where(g => g >= 0.75 * wide).Order().ToList(); KindGuessed = true; }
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

    private static RasterStaff Staff(List<(double Y, int Left, int Right)> lines, bool isTab)
    {
        var lefts = lines.Select(l => l.Left).Order().ToList();
        var rights = lines.Select(l => l.Right).Order().ToList();
        return new RasterStaff(lefts[lefts.Count / 2], rights[rights.Count / 2], lines.Select(l => l.Y).ToArray(), isTab);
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
