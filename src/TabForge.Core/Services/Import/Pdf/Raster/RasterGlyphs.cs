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
internal sealed record RasterDigit(RasterBlob Blob, int String, DigitFeatures Features);

/// <summary>The glyph-ink patches (8-connected) of one rectangle of a page picture, and the label of every pixel; with a
/// <c>level</c>, every pixel at or below it is ink (faint text too).</summary>
internal sealed class RasterBlobs
{
    public RasterBlobs(RasterPage page, int x0, int y0, int x1, int y1, int? level = null)
    {
        var ink = level ?? page.GlyphLevel;
        X0 = Math.Max(0, x0);
        Y0 = Math.Max(0, y0);
        W = Math.Max(0, Math.Min(page.Width, x1) - X0);
        H = Math.Max(0, Math.Min(page.Height, y1) - Y0);
        Labels = new int[W * H];
        var stack = new Stack<int>();
        for (var i = 0; i < Labels.Length; i++)
        {
            if (Labels[i] != 0 || page.At(X0 + i % W, Y0 + i / W) > ink) continue;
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
                        if (Labels[n] != 0 || page.At(X0 + nx, Y0 + ny) > ink) continue;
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

    public int LabelAt(int x, int y) => x < X0 || y < Y0 || x >= X0 + W || y >= Y0 + H ? 0 : Labels[(y - Y0) * W + x - X0];
}

// Owns: the glyphs of a tab staff in a page picture: digit-sized patches on a string line (0.4 to 1.0 line spacings tall, centred within
//   0.35 of the line) with their features, and the larger patches on the strings that are reported as unknown symbols.
// Does not own: telling digits apart (DigitClassifier) or joining them into frets (RasterPageReader).
// Tests: PdfRasterImportTests.
/// <summary>Finds the fret glyphs on one tab staff; the TAB clef at the staff's start is left out.</summary>
internal static class RasterGlyphs
{
    public static (List<RasterDigit> Digits, List<double> Unknown) TabGlyphs(RasterPage page, RasterStaff tab, double? from = null)
    {
        var sp = tab.Spacing;
        var blobs = new RasterBlobs(page, (int)(from ?? tab.Left + 1.5 * sp), (int)(tab.Top - 0.7 * sp), (int)tab.Right, (int)(tab.Bottom + 0.7 * sp) + 1);
        var digits = new List<RasterDigit>();
        var unknown = new List<double>();
        foreach (var b in blobs.Blobs.SelectMany(b => Stacked(blobs, tab, b)))
        {
            var line = Nearest(tab.Ys, b.CentreY);
            var onLine = Math.Abs(tab.Ys[line] - b.CentreY) <= 0.35 * sp;
            if (b.Height >= 0.4 * sp && b.Height <= 1.0 * sp && b.Width >= 0.1 * sp && b.Width <= 1.1 * sp && onLine)
                digits.Add(new RasterDigit(b, line, Features(page, blobs, b)));
            else if (onLine && b.Height >= 0.4 * sp && b.Height <= 3 * sp && b.Width <= 4 * sp) unknown.Add(b.CentreX);
        }
        return (digits, unknown);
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
    public static DigitFeatures Features(RasterPage page, RasterBlobs blobs, RasterBlob b)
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
                var v = page.InkOf(x0 + x, y0 + y);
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
