namespace TabForge.Services.Import;

/// <summary>One glyph of a text line in pixels, with what the text classifier read and how sure it was.</summary>
internal sealed record RasterTextGlyph(int Left, int Top, int Right, int Bottom, char Class, bool Sure);

/// <summary>A row of text in a page picture: its glyphs left to right, baseline and cap height (pixels), and the text with spaces at word gaps.</summary>
internal sealed record RasterTextLine(List<RasterTextGlyph> Glyphs, double Baseline, double CapHeight, string Text)
{
    public int Top => Glyphs.Min(g => g.Top);
    public int Bottom => Glyphs.Max(g => g.Bottom);
    public int Left => Glyphs[0].Left;
}

// Owns: reading short label text in a page picture (the tuning label above the first system, string letters beside a tab staff): ink
//   patches at the line level (faint grey captions count), parts of one glyph joined (i, j, =), rows of glyphs grouped into lines with
//   their baseline and cap height, words split at gaps, and each glyph read by the text templates with its place on the line.
// Does not own: what the text means (RasterTuning) or the templates (DigitClassifier).
// Tests: PdfRasterImportTests, PdfRasterTemplateTests.
/// <summary>A small reader for label text: no dictionary, no word model; what it reads is checked by the caller against what it expects.</summary>
internal static class RasterText
{
    /// <summary>The text lines inside a rectangle of <paramref name="page"/>.</summary>
    public static List<RasterTextLine> Lines(RasterPage page, DigitClassifier classifier, int x0, int y0, int x1, int y1)
    {
        var blobs = new RasterBlobs(page, x0, y0, x1, y1, page.LineLevel);
        var parts = blobs.Blobs.Where(b => b.Height >= 4 && b.Height <= 0.06 * page.Height && b.Width <= 0.06 * page.Width).OrderBy(b => b.Left).ToList();
        // Parts over each other belong to one glyph: the dot of an i, the two bars of an =.
        var glyphs = new List<List<RasterBlob>>();
        foreach (var part in parts)
        {
            var at = glyphs.FindIndex(g => Overlap(g, part));
            if (at >= 0) glyphs[at].Add(part); else glyphs.Add(new List<RasterBlob> { part });
        }
        var rows = new List<List<List<RasterBlob>>>();
        foreach (var glyph in glyphs.OrderBy(g => g.Max(p => p.Bottom)))
        {
            double top = glyph.Min(p => p.Top), bottom = glyph.Max(p => p.Bottom);
            var row = rows.FirstOrDefault(r => Math.Min(bottom, r.Max(g => g.Max(p => p.Bottom))) - Math.Max(top, r.Min(g => g.Min(p => p.Top)))
                >= 0.5 * Math.Min(bottom - top, r.Max(g => g.Max(p => p.Bottom)) - r.Min(g => g.Min(p => p.Top))));
            if (row is not null) row.Add(glyph); else rows.Add(new List<List<RasterBlob>> { glyph });
        }
        return rows.Select(r => Line(page, blobs, classifier, r.OrderBy(g => g.Min(p => p.Left)).ToList())).OrderBy(l => l.Baseline).ToList();
    }

    private static bool Overlap(List<RasterBlob> glyph, RasterBlob part)
    {
        int left = glyph.Min(p => p.Left), right = glyph.Max(p => p.Right), top = glyph.Min(p => p.Top), bottom = glyph.Max(p => p.Bottom);
        var across = Math.Min(right, part.Right) - Math.Max(left, part.Left) + 1;
        var gap = Math.Max(part.Top - bottom, top - part.Bottom);
        int height = bottom - top + 1, tallest = Math.Max(height, part.Height);
        // A dot just over its stem (i, j), or two flat bars stacked (=); a letter of the next line is a whole gap away.
        var flat = height <= 0.4 * (right - left + 1) && part.Height <= 0.4 * part.Width;
        var dot = Math.Min(height, part.Height) <= 0.45 * tallest;   // two letters of close lines stacked are no glyph
        return across >= 0.5 * Math.Min(right - left + 1, part.Width) && ((dot && gap <= 0.35 * tallest) || (flat && gap <= 3 * tallest));
    }

    private static RasterTextLine Line(RasterPage page, RasterBlobs blobs, DigitClassifier classifier, List<List<RasterBlob>> glyphs)
    {
        var boxes = glyphs.Select(g => (Left: g.Min(p => p.Left), Top: g.Min(p => p.Top), Right: g.Max(p => p.Right), Bottom: g.Max(p => p.Bottom))).ToList();
        var bottoms = boxes.Select(b => b.Bottom).Order().ToList();
        double baseline = bottoms[bottoms.Count / 2];
        var tallest = boxes.Max(b => b.Bottom - b.Top + 1);
        var seated = boxes.Where(b => Math.Abs(b.Bottom - baseline) <= Math.Max(1, 0.08 * tallest)).Select(b => b.Bottom - b.Top + 1).Order().ToList();
        double cap = seated.Count > 0 ? seated[(int)(0.8 * (seated.Count - 1))] : tallest;
        var read = new List<RasterTextGlyph>();
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < glyphs.Count; i++)
        {
            var (left, top, right, bottom) = boxes[i];
            if (i > 0 && left - boxes[i - 1].Right > 0.3 * cap) text.Append(left - boxes[i - 1].Right > 1.2 * cap ? "  " : " ");
            var features = Features(page, blobs, glyphs[i], left, top, right, bottom)
                .At((float)((top - (baseline - cap + 1)) / cap), (float)((bottom - baseline) / cap));
            var r = classifier.Classify(features);
            read.Add(new RasterTextGlyph(left, top, right, bottom, r.Class, DigitClassifier.IsSure(r)));
            text.Append(r.Class);
        }
        return new RasterTextLine(read, baseline, cap, text.ToString());
    }

    /// <summary>The glyph's ink (its own parts only) scaled so its darkest pixel is full ink: a faint caption reads like a black one.</summary>
    private static DigitFeatures Features(RasterPage page, RasterBlobs blobs, List<RasterBlob> parts, int left, int top, int right, int bottom)
    {
        int w = right - left + 1, h = bottom - top + 1;
        var labels = parts.Select(p => p.Label).ToHashSet();
        var ink = new float[w * h];
        var max = 0f;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var label = blobs.LabelAt(left + x, top + y);
                if (label != 0 && !labels.Contains(label)) continue;
                max = Math.Max(max, ink[y * w + x] = page.InkOf(left + x, top + y));
            }
        if (max > 0) for (var i = 0; i < ink.Length; i++) ink[i] = Math.Min(1, ink[i] / max);
        return DigitFeatures.From(ink, w, h);
    }
}
