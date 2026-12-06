namespace TabForge.Services.Import;

/// <summary>A connected patch of glyph ink in pixels: its box (inclusive), its pixel count and its label in the <see cref="RasterBlobs"/> it came from.</summary>
internal readonly record struct RasterBlob(int Left, int Top, int Right, int Bottom, int Pixels, int Label)
{
    public int Width => Right - Left + 1;
    public int Height => Bottom - Top + 1;
    public double CentreX => (Left + Right) / 2.0;
    public double CentreY => (Top + Bottom) / 2.0;
}

/// <summary>A digit-sized patch on a tab staff waiting for its class: where it is, the string it sits on and its features.</summary>
internal sealed record RasterDigit(RasterBlob Blob, int String, DigitFeatures Features)
{
    /// <summary>For a patch read with the staff lines left out: its features with the line ink kept (a digit's foot or bar can lie on its line;
    /// the reader keeps whichever of the two reads surer).</summary>
    public DigitFeatures? WithLines { get; init; }

    /// <summary>Its features read again at a fainter level, taking in thin strokes left lighter than the glyph level (null when that patch is
    /// no longer digit-sized); the reader turns to them when the patch gives no sure fret.</summary>
    public DigitFeatures? Fainter { get; init; }
}

/// <summary>The glyph-ink patches (8-connected) of one rectangle of a page picture, and the label of every pixel; with a
/// <c>level</c>, every pixel at or below it is ink (faint text too). With a <c>staff</c>, its lines are left out where no stroke crosses them,
/// so a digit that a blur or a thick line has joined to its string is still a patch of its own.</summary>
internal sealed class RasterBlobs
{
    public RasterBlobs(RasterPage page, int x0, int y0, int x1, int y1, int? level = null, RasterStaff? staff = null)
    {
        var ink = level ?? page.GlyphLevel;
        var half = page.LineThickness / 2.0 + 0.5;   // a 1-pixel line is its own row only
        // A line pixel is ink only when the pixels just outside the line's band, above or below, are ink too: a stroke crossing it.
        bool Ink(int x, int y)
        {
            if (page.At(x, y) > ink) return false;
            if (staff is null) return true;
            foreach (var line in staff.Ys)
            {
                if (Math.Abs(y - line) >= half) continue;
                int above = (int)Math.Floor(line - half), below = (int)Math.Ceiling(line + half);
                return above >= 0 && page.At(x, above) <= ink || below < page.Height && page.At(x, below) <= ink;
            }
            return true;
        }
        X0 = Math.Max(0, x0);
        Y0 = Math.Max(0, y0);
        W = Math.Max(0, Math.Min(page.Width, x1) - X0);
        H = Math.Max(0, Math.Min(page.Height, y1) - Y0);
        Labels = new int[W * H];
        if (staff is not null)
        {
            _lineInk = new bool[W * H];
            for (var i = 0; i < _lineInk.Length; i++) _lineInk[i] = page.At(X0 + i % W, Y0 + i / W) <= ink && !Ink(X0 + i % W, Y0 + i / W);
        }
        var stack = new Stack<int>();
        for (var i = 0; i < Labels.Length; i++)
        {
            if (Labels[i] != 0 || !Ink(X0 + i % W, Y0 + i / W)) continue;
            var label = Blobs.Count + 1;
            int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1, count = 0;
            Labels[i] = label;
            stack.Push(i);
            while (stack.Count > 0)
            {
                var at = stack.Pop();
                int x = at % W, y = at / W;
                count++;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                        var n = ny * W + nx;
                        if (Labels[n] != 0 || !Ink(X0 + nx, Y0 + ny)) continue;
                        Labels[n] = label;
                        stack.Push(n);
                    }
            }
            Blobs.Add(new RasterBlob(X0 + left, Y0 + top, X0 + right, Y0 + bottom, count, label));
        }
    }

    public int X0 { get; }
    public int Y0 { get; }
    public int W { get; }
    public int H { get; }
    public int[] Labels { get; }
    public List<RasterBlob> Blobs { get; } = new();

    private readonly bool[]? _lineInk;

    /// <summary>Whether the staff lines were left out of these patches.</summary>
    public bool LeavesLinesOut => _lineInk is not null;

    /// <summary>Whether this pixel is staff-line ink left out of the patches (a glyph's features count it as paper).</summary>
    public bool IsLineInk(int x, int y) => _lineInk is not null && x >= X0 && y >= Y0 && x < X0 + W && y < Y0 + H && _lineInk[(y - Y0) * W + x - X0];

    public int LabelAt(int x, int y) => x < X0 || y < Y0 || x >= X0 + W || y >= Y0 + H ? 0 : Labels[(y - Y0) * W + x - X0];
}

// Owns: the glyphs of a tab staff in a page picture: digit-sized patches on a string line (0.4 to 1.1 line spacings tall, centred within
//   0.35 of the line) with their features (also with the lines kept, and read at a fainter level; a staff whose grey digits fall apart is
//   read again at a lighter level), and the larger patches on the strings that are reported as unknown symbols. Also whether a staff
//   starts with a G clef.
// Does not own: telling digits apart (DigitClassifier) or joining them into frets (RasterPageReader).
// Tests: PdfRasterImportTests.
/// <summary>Finds the fret glyphs on one tab staff; the TAB clef at the staff's start is left out.</summary>
internal static class RasterGlyphs
{
    /// <summary>The tallest a fret digit stands, in line spacings: a bold font's digits fill the whole gap between their neighbours' lines.</summary>
    private const double Tallest = 1.1;

    public static (List<RasterDigit> Digits, List<double> Unknown) TabGlyphs(RasterPage page, RasterStaff tab, double? from = null)
    {
        var read = TabGlyphs(page, tab, from, page.GlyphLevel);
        // Digits drawn in grey anti-aliased strokes (a small JPEG) fall apart at a glyph level set by black lines: the staff is read again
        // between the glyph and the line level, and that reading kept when it finds more digits.
        var lighter = (page.GlyphLevel + page.LineLevel) / 2;
        if (lighter <= page.GlyphLevel + 8) return read;
        var again = TabGlyphs(page, tab, from, lighter);
        return again.Digits.Count > read.Digits.Count + Math.Max(1, read.Digits.Count / 10) ? again : read;
    }

    private static (List<RasterDigit> Digits, List<double> Unknown) TabGlyphs(RasterPage page, RasterStaff tab, double? from, int level)
    {
        var sp = tab.Spacing;
        int x0 = (int)(from ?? tab.Left + 1.5 * sp), y0 = (int)(tab.Top - 0.7 * sp), x1 = (int)tab.Right, y1 = (int)(tab.Bottom + 0.7 * sp) + 1;
        var blobs = new RasterBlobs(page, x0, y0, x1, y1, level);
        // Lines as dark as the digits (no gap left for them) join every digit to its string: read again with the lines left out.
        if (blobs.Blobs.Any(b => b.Width > 4 * sp && b.Height > 2 * sp)) blobs = new RasterBlobs(page, x0, y0, x1, y1, level, tab);
        var digits = new List<RasterDigit>();
        var unknown = new List<double>();
        var patches = blobs.Blobs.SelectMany(b => Stacked(blobs, tab, b)).Select(b => (Blobs: blobs, Blob: b)).ToList();
        // A patch longer than a digit lying along a string is a digit a blur or a thick line has joined to its line: read again with the lines left out.
        foreach (var (_, b) in patches.Where(p => p.Blob.Width > 1.1 * sp && p.Blob.Height <= 1.6 * sp).ToList())
        {
            var apart = new RasterBlobs(page, b.Left, b.Top, b.Right + 1, b.Bottom + 1, level, tab);
            patches.RemoveAll(p => p.Blob == b);
            patches.AddRange(apart.Blobs.SelectMany(a => Dashes(apart, tab, a)).Where(a => a.Width <= 1.1 * sp).Select(a => (apart, a)));
        }
        // Hyphens drawn between frets ("7-12-7") touch the digits beside them: their columns are cut out of the patch.
        patches = patches.SelectMany(p => Dashes(p.Blobs, tab, p.Blob).Select(b => (p.Blobs, b))).ToList();
        var unjoined = Rejoin(page, tab, patches);
        patches = patches.SelectMany(p => Touching(p.Blobs, p.Blob).Select(b => (p.Blobs, b))).ToList();
        patches = Mended(page, tab, patches, level);
        foreach (var (owner, b) in patches)
        {
            var line = Nearest(tab.Ys, b.CentreY);
            var onLine = Math.Abs(tab.Ys[line] - b.CentreY) <= 0.35 * sp;
            if (b.Height >= 0.4 * sp && b.Height <= Tallest * sp && b.Width >= 0.1 * sp && b.Width <= 1.1 * sp && onLine)
                digits.Add(new RasterDigit(b, line, Features(page, owner, b))
                {
                    WithLines = owner.LeavesLinesOut ? Features(page, owner, b, false) : null,
                    Fainter = Fainter(page, tab, b),
                });
            else if (onLine && b.Height >= 0.4 * sp && b.Height <= 3 * sp && b.Width <= 4 * sp) unknown.Add(b.CentreX);
        }
        unknown.AddRange(unjoined);
        return (digits, unknown);
    }

    /// <summary>A patch at the staff's start (within five spacings of its left end) over 1.5 times the staff's height: a G clef's sweep.</summary>
    public static bool HasClef(RasterPage page, RasterStaff s)
    {
        var sp = s.Spacing;
        var height = s.Bottom - s.Top;
        var blobs = new RasterBlobs(page, (int)s.Left, (int)(s.Top - 2 * sp), (int)(s.Left + 5 * sp), (int)(s.Bottom + 2 * sp) + 1, staff: s);
        return blobs.Blobs.Any(b => b.Height >= 1.5 * height && b.Width <= 3 * sp && b.Width >= 0.5 * sp);
    }

    /// <summary>Two digits a small or blurred picture has run together (a 16 at 150 dpi): a patch wider than 0.85 of its height whose thinnest
    /// column in its middle half holds at most a quarter of the ink of its fullest is cut there, when both sides are most of its height.</summary>
    private static IEnumerable<RasterBlob> Touching(RasterBlobs blobs, RasterBlob b)
    {
        if (b.Width < 0.85 * b.Height || b.Width < 6) return new[] { b };
        var counts = Enumerable.Range(b.Left, b.Width).Select(x => Enumerable.Range(b.Top, b.Height).Count(y => blobs.LabelAt(x, y) == b.Label)).ToArray();
        int from = b.Width / 4, to = 3 * b.Width / 4;
        var cut = Enumerable.Range(from, Math.Max(1, to - from + 1)).MinBy(i => counts[i]);
        if (counts[cut] > 0.25 * counts.Max()) return new[] { b };
        RasterBlob first = Columns(blobs, b, b.Left, b.Left + cut - 1), second = Columns(blobs, b, b.Left + cut + 1, b.Right);
        if (first.Pixels == 0 || second.Pixels == 0 || first.Height < 0.6 * b.Height || second.Height < 0.6 * b.Height) return new[] { b };
        return new[] { first, second };
    }

    /// <summary>Digits a line left out has cut (a 2 whose foot lies on its string, a 9 split where its bowl meets the line): patches on one
    /// string whose columns overlap or touch, or a patch reaching much further to one side of its line than the other (digits are centred on their
    /// string), are read again as one patch, the lines kept, over their box made even about the line.</summary>
    private static List<(RasterBlobs Blobs, RasterBlob Blob)> Mended(RasterPage page, RasterStaff tab, List<(RasterBlobs Blobs, RasterBlob Blob)> patches, int level)
    {
        var sp = tab.Spacing;
        var mended = new List<(RasterBlobs Blobs, RasterBlob Blob)>();
        var cut = patches.Where(p => p.Blobs.LeavesLinesOut && p.Blob.Height <= 1.0 * sp && p.Blob.Width <= 1.1 * sp
            && Math.Abs(tab.Ys[Nearest(tab.Ys, p.Blob.CentreY)] - p.Blob.CentreY) <= 0.45 * sp).ToList();
        foreach (var line in cut.GroupBy(p => Nearest(tab.Ys, p.Blob.CentreY)))
        {
            var y = tab.Ys[line.Key];
            var row = line.OrderBy(p => p.Blob.Left).ToList();
            for (var i = 0; i < row.Count;)
            {
                var group = new List<RasterBlob> { row[i].Blob };
                int left = row[i].Blob.Left, right = row[i].Blob.Right, top = row[i].Blob.Top, bottom = row[i].Blob.Bottom;
                for (i++; i < row.Count && row[i].Blob.Left <= right + 1 && Math.Max(right, row[i].Blob.Right) - left + 1 <= 0.8 * sp; i++)
                {
                    group.Add(row[i].Blob);
                    (right, top, bottom) = (Math.Max(right, row[i].Blob.Right), Math.Min(top, row[i].Blob.Top), Math.Max(bottom, row[i].Blob.Bottom));
                }
                double above = y - top, below = bottom - y, reach = Math.Min(0.5 * sp, Math.Max(above, below));
                if (group.Count == 1 && Math.Min(above, below) >= 0.6 * Math.Max(above, below)) continue;
                var again = new RasterBlobs(page, left, (int)Math.Floor(y - reach), right + 1, (int)Math.Ceiling(y + reach) + 1, level);
                if (again.Blobs.Count == 0) continue;
                var whole = again.Blobs.MaxBy(b => b.Pixels);
                patches.RemoveAll(p => group.Contains(p.Blob));
                mended.Add((again, whole));
            }
        }
        patches.AddRange(mended);
        return patches;
    }

    /// <summary>A patch read again between the glyph and the line level (the lines left out, as <see cref="Rejoin"/> reads a broken digit) over its
    /// rows and a fifth of a spacing either side: a thin stroke a resampling or a pale print left lighter than the glyph level (a 1's flag on a
    /// turned and straightened page) is taken in. The features of the patch holding the patch's ink; null when it is no longer digit-sized.</summary>
    private static DigitFeatures? Fainter(RasterPage page, RasterStaff tab, RasterBlob b)
    {
        var sp = tab.Spacing;
        var reach = (int)Math.Ceiling(0.2 * sp);
        var again = new RasterBlobs(page, b.Left - reach, b.Top - 1, b.Right + reach + 1, b.Bottom + 2, (page.GlyphLevel + page.LineLevel) / 2, tab);
        var whole = again.Blobs.Where(a => a.Left <= b.Right && a.Right >= b.Left && a.Top <= b.Bottom && a.Bottom >= b.Top).DefaultIfEmpty().MaxBy(a => a.Pixels);
        return whole.Pixels == 0 || whole.Height > Tallest * sp || whole.Width > 1.1 * sp ? null : Features(page, again, whole);
    }

    /// <summary>The columns <paramref name="x0"/> to <paramref name="x1"/> of a patch, its box shrunk to the ink there (no pixels: none).</summary>
    private static RasterBlob Columns(RasterBlobs blobs, RasterBlob b, int x0, int x1)
    {
        int left = int.MaxValue, right = -1, top = int.MaxValue, bottom = -1, count = 0;
        for (var x = x0; x <= x1; x++)
            for (var y = b.Top; y <= b.Bottom; y++)
            {
                if (blobs.LabelAt(x, y) != b.Label) continue;
                count++;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        return count == 0 ? b with { Pixels = 0 } : new RasterBlob(left, top, right, bottom, count, b.Label);
    }

    /// <summary>A patch wider than a digit with a hyphen on its string: runs of at least a quarter spacing of columns whose ink is no taller than 0.3 of a spacing
    /// and centred within 0.3 of the line are a dash; they are cut out and the columns between them are patches of their own.</summary>
    private static IEnumerable<RasterBlob> Dashes(RasterBlobs blobs, RasterStaff tab, RasterBlob b)
    {
        var sp = tab.Spacing;
        if (b.Width <= 0.8 * sp || b.Height > 1.6 * sp) return new[] { b };   // one digit (a 4's bar, a 2's foot) is never cut
        var line = tab.Ys[Nearest(tab.Ys, b.CentreY)];
        var dash = new bool[b.Width];
        for (var i = 0; i < b.Width; i++)
        {
            int top = int.MaxValue, bottom = -1;
            for (var y = b.Top; y <= b.Bottom; y++)
                if (blobs.LabelAt(b.Left + i, y) == b.Label) { top = Math.Min(top, y); bottom = y; }
            dash[i] = bottom >= 0 && bottom - top + 1 <= Math.Max(2, 0.3 * sp) && Math.Abs((top + bottom) / 2.0 - line) <= 0.3 * sp;
        }
        var cut = new bool[b.Width];
        for (int i = 0, start = 0; i <= b.Width; i++)
        {
            if (i < b.Width && dash[i]) continue;
            if (i - start >= 0.25 * sp) for (var k = start; k < i; k++) cut[k] = true;
            start = i + 1;
        }
        if (!cut.Contains(true)) return new[] { b };
        var parts = new List<RasterBlob>();
        for (int i = 0, start = 0; i <= b.Width; i++)
        {
            if (i < b.Width && !cut[i]) continue;
            if (i > start && Columns(blobs, b, b.Left + start, b.Left + i - 1) is { Pixels: > 0 } part) parts.Add(part);
            start = i + 1;
        }
        return parts;
    }

    /// <summary>A digit broken into pieces (thin strokes a blur or a pale print left lighter than the glyph level): pieces shorter than a
    /// digit lying within a fifth of a spacing of each other on one string, whose box together is digit-sized, are read again as one patch
    /// at a lighter level (the lines left out).</summary>
    /// Returns where pieces that could not be joined lie (unknown symbols, so their bar is flagged).
    private static List<double> Rejoin(RasterPage page, RasterStaff tab, List<(RasterBlobs Blobs, RasterBlob Blob)> patches)
    {
        var lost = new List<double>();
        var sp = tab.Spacing;
        var gap = 0.2 * sp;
        bool Piece(RasterBlob b) => b.Height < 0.4 * sp && b.Width <= 1.1 * sp && b.Pixels >= 3;
        var pieces = patches.Where(p => Piece(p.Blob)).Select(p => p.Blob).ToList();
        var used = new HashSet<RasterBlob>();
        foreach (var seed in pieces)
        {
            if (used.Contains(seed)) continue;
            var line = Nearest(tab.Ys, seed.CentreY);
            var group = new List<RasterBlob> { seed };
            int left = seed.Left, top = seed.Top, right = seed.Right, bottom = seed.Bottom;
            for (var grown = true; grown;)
            {
                grown = false;
                foreach (var b in pieces.Where(b => !used.Contains(b) && !group.Contains(b) && Nearest(tab.Ys, b.CentreY) == line))
                {
                    if (b.Left > right + gap || b.Right < left - gap || b.Top > bottom + gap || b.Bottom < top - gap) continue;
                    if (Math.Max(right, b.Right) - Math.Min(left, b.Left) + 1 > 1.1 * sp || Math.Max(bottom, b.Bottom) - Math.Min(top, b.Top) + 1 > 1.0 * sp) continue;
                    group.Add(b);
                    (left, top, right, bottom) = (Math.Min(left, b.Left), Math.Min(top, b.Top), Math.Max(right, b.Right), Math.Max(bottom, b.Bottom));
                    grown = true;
                }
            }
            if (group.Count < 2 || bottom - top + 1 < 0.4 * sp) continue;
            var lighter = (page.GlyphLevel + page.LineLevel) / 2;
            var again = new RasterBlobs(page, left - 1, top - 1, right + 2, bottom + 2, lighter, tab);
            var whole = again.Blobs.Count == 0 ? default : again.Blobs.MaxBy(b => b.Pixels);
            if (whole.Height < 0.4 * sp || whole.Height > 1.0 * sp || whole.Width > 1.1 * sp)
            {
                lost.Add((left + right) / 2.0);
                used.UnionWith(group);
                continue;
            }
            used.UnionWith(group);
            patches.RemoveAll(p => group.Contains(p.Blob));
            patches.Add((again, whole));
        }
        return lost;
    }

    /// <summary>A patch as tall as digits on two or more neighbouring strings and no wider than one (a chord's digits touching in a small picture)
    /// is cut into one patch per string at the row with the least ink between each two lines; any other patch stays whole.</summary>
    private static IEnumerable<RasterBlob> Stacked(RasterBlobs blobs, RasterStaff tab, RasterBlob b)
    {
        var sp = tab.Spacing;
        var inside = Enumerable.Range(0, tab.Ys.Length).Where(k => tab.Ys[k] >= b.Top - 0.2 * sp && tab.Ys[k] <= b.Bottom + 0.2 * sp).ToList();
        if (b.Height <= 1.1 * sp || b.Width > 1.1 * sp || b.Width < 0.25 * sp || inside.Count < 2 || b.Height > (inside.Count + 0.2) * sp
            || b.Top <= tab.Top + 0.2 * sp && b.Bottom >= tab.Bottom - 0.2 * sp) return new[] { b };   // a bar line spans the staff
        var parts = new List<RasterBlob>();
        var top = b.Top;
        for (var i = 0; i + 1 < inside.Count; i++)
        {
            int from = (int)(tab.Ys[inside[i]] + 0.25 * sp), to = (int)(tab.Ys[inside[i + 1]] - 0.25 * sp);
            var cut = Enumerable.Range(from, Math.Max(1, to - from + 1)).MinBy(y => Enumerable.Range(b.Left, b.Width).Count(x => blobs.LabelAt(x, y) == b.Label));
            parts.Add(Part(blobs, b, top, cut - 1));
            top = cut + 1;
        }
        parts.Add(Part(blobs, b, top, b.Bottom));
        return parts.Where(p => p.Pixels > 0);
    }

    /// <summary>The rows <paramref name="top"/> to <paramref name="bottom"/> of a patch, its box shrunk to the ink there.</summary>
    private static RasterBlob Part(RasterBlobs blobs, RasterBlob b, int top, int bottom)
    {
        int left = int.MaxValue, right = -1, t = int.MaxValue, bt = -1, count = 0;
        for (var y = top; y <= bottom; y++)
            for (var x = b.Left; x <= b.Right; x++)
            {
                if (blobs.LabelAt(x, y) != b.Label) continue;
                count++;
                left = Math.Min(left, x); right = Math.Max(right, x); t = Math.Min(t, y); bt = Math.Max(bt, y);
            }
        return count == 0 ? b with { Pixels = 0 } : new RasterBlob(left, t, right, bt, count, b.Label);
    }

    public static int Nearest(double[] ys, double y)
    {
        var best = 0;
        for (var k = 1; k < ys.Length; k++) if (Math.Abs(ys[k] - y) < Math.Abs(ys[best] - y)) best = k;
        return best;
    }

    /// <summary>The features of one patch: its ink (other patches masked out) cut to the pixels darker than a quarter of the ink level. In an
    /// enlarged picture the cut is a little darker than the glyph level (a small glyph's grey fringe would fill its gaps) and the glyph keeps its own size.</summary>
    public static DigitFeatures Features(RasterPage page, RasterBlobs blobs, RasterBlob b, bool linesAsPaper = true)
    {
        var edge = page.Scale > 1 ? page.InkOfLevel(page.GlyphLevel + (page.Paper - page.GlyphLevel) / 5) : 0.25f;
        int x0 = Math.Max(0, b.Left - 1), y0 = Math.Max(0, b.Top - 1), x1 = Math.Min(page.Width - 1, b.Right + 1), y1 = Math.Min(page.Height - 1, b.Bottom + 1);
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var ink = new float[w * h];
        int left = w, right = -1, top = h, bottom = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var label = blobs.LabelAt(x0 + x, y0 + y);
                if (label != 0 && label != b.Label || label == b.Label && (y0 + y < b.Top || y0 + y > b.Bottom)) continue;   // a cut chord keeps its own rows
                var v = linesAsPaper && label == 0 && blobs.IsLineInk(x0 + x, y0 + y) ? 0 : page.InkOf(x0 + x, y0 + y);
                ink[y * w + x] = v;
                if (v <= edge) continue;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        if (right < left) return DigitFeatures.From(new float[] { 1 }, 1, 1);
        int cw = right - left + 1, ch = bottom - top + 1;
        var cut = new float[cw * ch];
        for (var y = 0; y < ch; y++) Array.Copy(ink, (top + y) * w + left, cut, y * cw, cw);
        var features = DigitFeatures.From(cut, cw, ch, page.Scale);
        return page.Scale > 1 ? features.FromSource(Math.Max(1, cw / page.Scale), Math.Max(1, ch / page.Scale)) : features;
    }
}
