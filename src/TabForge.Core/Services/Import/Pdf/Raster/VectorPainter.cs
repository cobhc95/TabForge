namespace TabForge.Services.Import;

// Owns: painting a drawn (vector) PDF page into a grey picture for the picture reader: strokes as quads, fills by their flattened outline
//   (nonzero winding), and glyphs from their embedded font programs, at a scale where a staff space is about 18 pixels, rendered at
//   twice that and averaged so edges are smooth like a scan; bounded in pixels and checked for cancellation.
// Does not own: reading the drawing (PdfContent), the glyph programs (PdfFontProgram) or reading the picture (RasterPageReader).
// Tests: VectorPainterTests.
/// <summary>Turns a vector page the drawing reader cannot read into a picture, so the picture reader can.</summary>
internal static class VectorPainter
{
    /// <summary>The staff space a painted page gets, in pixels.</summary>
    public const double TargetSpacing = 20;
    private const int Supersample = 2;
    private const long MaxPixels = 24_000_000;
    private const double Border = 12;   // points of paper kept round the drawing
    /// <summary>The grey thin horizontal lines (staff and ledger lines) are painted in: lighter than glyph ink, as a scan shows them, so the
    /// picture reader tells a head on a line from the line.</summary>
    private const int LineGrey = 150;

    /// <summary>The staff space of a page in points: the lower quartile of the gaps between long horizontal lines that are close together, so the
    /// narrower staff of notation over tab sets the scale (7 if none).</summary>
    public static double StaffSpacing(PdfPage page)
    {
        var ys = page.Lines.Where(l => l.IsHorizontal && l.MaxX - l.MinX >= 40).Select(l => Math.Round(l.Y1, 1)).Distinct().OrderBy(y => y).ToList();
        var gaps = new List<double>();
        for (var i = 1; i < ys.Count; i++) if (ys[i] - ys[i - 1] is >= 1.5 and <= 15) gaps.Add(ys[i] - ys[i - 1]);
        if (gaps.Count < 4) return 7;
        gaps.Sort();
        return gaps[gaps.Count / 4];
    }

    /// <summary>The page painted grey on white (y down, turned by the page's /Rotate), with its <paramref name="pictures"/> drawn in where they
    /// lie; null when it draws nothing.</summary>
    public static GreyImage? Paint(PdfPage page, PdfPageSet set, ImportContext context, IReadOnlyList<PdfImageRef>? pictures = null)
    {
        var shapes = Shapes(page, set, context);
        // Pictures and bitmap glyphs are drawn in after the shapes, each where its matrix puts its unit square.
        var stamps = new List<(PdfContent.Matrix Place, Func<GreyImage?> Image)>();
        // Pictures count against the document's one pixel budget (every page painted shares it).
        var stamped = 0;
        foreach (var picture in pictures ?? Array.Empty<PdfImageRef>())
            stamps.Add((picture.Where, () => picture.Unturned(context.Pictures, ref context.PicturePixelsLeft, context)));
        foreach (var glyph in page.Glyphs)
        {
            if ((++stamped & 255) == 0) context.Check();
            if (glyph.Font < 0 || glyph.Font >= set.Fonts.Count || set.Fonts[glyph.Font].Bitmaps?.Value is not { } bitmaps) continue;
            if (bitmaps.Glyph(glyph.Code, set.Fonts[glyph.Font].NameOf(glyph.Code)) is not { } bitmap) continue;
            var (la, lb, lc, ld) = glyph.Linear == default ? (glyph.Size, 0.0, 0.0, glyph.Size) : glyph.Linear;
            var place = bitmap.Place.Times(new PdfContent.Matrix(la, lb, lc, ld, glyph.X, glyph.Y));
            stamps.Add((place, () => bitmap.Image));
        }
        foreach (var (m, _) in stamps)
        {
            var (ax, ay) = m.Apply(0, 0);
            var (bx, by) = m.Apply(1, 0);
            var (cx, cy) = m.Apply(1, 1);
            var (dx, dy) = m.Apply(0, 1);
            shapes.Add((new List<double[]> { new[] { ax, ay, bx, by, cx, cy, dx, dy } }, true));   // its box, in the bounds only (filled with no ink)
        }
        if (shapes.Count == 0) return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (shape, _) in shapes)
            foreach (var contour in shape)
                for (var i = 0; i + 1 < contour.Length; i += 2)
                {
                    minX = Math.Min(minX, contour[i]); maxX = Math.Max(maxX, contour[i]);
                    minY = Math.Min(minY, contour[i + 1]); maxY = Math.Max(maxY, contour[i + 1]);
                }
        minX -= Border; minY -= Border; maxX += Border; maxY += Border;
        double w = maxX - minX, h = maxY - minY;
        if (!(w > 1 && h > 1) || w > 20_000 || h > 20_000) return null;
        var scale = TargetSpacing / StaffSpacing(page);
        scale = Math.Min(scale, PdfImageRef.MaxLongSide / Math.Max(w, h));
        scale = Math.Min(scale, Math.Sqrt(MaxPixels / (w * h)));
        int width = Math.Max(1, (int)Math.Ceiling(w * scale)), height = Math.Max(1, (int)Math.Ceiling(h * scale));
        var fine = Supersample * scale;
        int fineWidth = width * Supersample, fineHeight = height * Supersample;
        var ink = new byte[(long)fineWidth * fineHeight];   // 0 paper, 1 line, 2 glyph
        var edges = new List<(double X1, double Y1, double X2, double Y2)>();
        var crossings = new List<(double X, int Winding)>();
        foreach (var (shape, line) in shapes.Take(shapes.Count - stamps.Count))
        {
            context.Check();
            edges.Clear();
            foreach (var contour in shape)
            {
                var n = contour.Length / 2;
                for (var i = 0; i < n; i++)
                {
                    var j = (i + 1) % n;
                    edges.Add(((contour[2 * i] - minX) * fine, (maxY - contour[2 * i + 1]) * fine, (contour[2 * j] - minX) * fine, (maxY - contour[2 * j + 1]) * fine));
                }
            }
            Fill(ink, fineWidth, fineHeight, edges, crossings, line ? (byte)1 : (byte)2, context);
        }
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < width; x++)
            {
                int glyphs = 0, lines = 0;
                for (var dy = 0; dy < Supersample; dy++)
                    for (var dx = 0; dx < Supersample; dx++)
                    {
                        var v = ink[(long)(y * Supersample + dy) * fineWidth + x * Supersample + dx];
                        if (v == 2) glyphs++; else if (v == 1) lines++;
                    }
                pixels[y * width + x] = (byte)(255 - (255 * glyphs + (255 - LineGrey) * lines) / (Supersample * Supersample));
            }
        }
        var painted = new GreyImage(width, height, pixels);
        for (var i = 0; i < stamps.Count; i++)
        {
            if ((i & 63) == 0) context.Check();
            if (stamps[i].Image() is { } image) Composite(painted, image, stamps[i].Place, minX, maxY, scale);
        }
        return Turned(painted, page.Rotate);
    }

    /// <summary>Draws a picture into the painting where its matrix puts it, keeping the darker of the two at each pixel (nearest sample).</summary>
    private static void Composite(GreyImage canvas, GreyImage image, PdfContent.Matrix m, double minX, double maxY, double scale)
    {
        var det = m.A * m.D - m.B * m.C;
        if (Math.Abs(det) < 1e-9) return;
        double[] xs = { m.E, m.A + m.E, m.A + m.C + m.E, m.C + m.E }, ys = { m.F, m.B + m.F, m.B + m.D + m.F, m.D + m.F };
        int left = Math.Max(0, (int)((xs.Min() - minX) * scale)), right = Math.Min(canvas.Width - 1, (int)Math.Ceiling((xs.Max() - minX) * scale));
        int top = Math.Max(0, (int)((maxY - ys.Max()) * scale)), bottom = Math.Min(canvas.Height - 1, (int)Math.Ceiling((maxY - ys.Min()) * scale));
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                double px = minX + (x + 0.5) / scale - m.E, py = maxY - (y + 0.5) / scale - m.F;
                double u = (px * m.D - py * m.C) / det, v = (py * m.A - px * m.B) / det;
                if (u is < 0 or >= 1 || v is < 0 or >= 1) continue;
                var sample = image.Pixels[Math.Min(image.Height - 1, (int)((1 - v) * image.Height)) * image.Width + (int)(u * image.Width)];   // v = 0 is the last row
                var at = y * canvas.Width + x;
                if (sample < canvas.Pixels[at]) canvas.Pixels[at] = sample;
            }
    }

    /// <summary>The painting turned clockwise by the page's /Rotate (0, 90, 180 or 270 degrees), as the page is shown.</summary>
    private static GreyImage Turned(GreyImage image, int rotate)
    {
        var turns = ((rotate % 360 + 360) % 360) / 90;
        if (turns == 0) return image;
        int w = image.Width, h = image.Height, ow = turns == 2 ? w : h, oh = turns == 2 ? h : w;
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var (ox, oy) = turns switch { 1 => (h - 1 - y, x), 2 => (w - 1 - x, h - 1 - y), _ => (y, w - 1 - x) };
                pixels[oy * ow + ox] = image.Pixels[y * w + x];
            }
        return new GreyImage(ow, oh, pixels);
    }

    /// <summary>Every painted shape of the page as contours in page points: strokes, fills and glyph outlines.</summary>
    private static List<(List<double[]> Contours, bool Line)> Shapes(PdfPage page, PdfPageSet set, ImportContext context)
    {
        var shapes = new List<(List<double[]>, bool)>();
        var spacing = StaffSpacing(page);
        var minimum = 0.06 * spacing;   // the thinnest stroke still painted as a line, so hairlines stay visible
        foreach (var line in page.Lines)
        {
            double dx = line.X2 - line.X1, dy = line.Y2 - line.Y1, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            var thin = Math.Abs(dy) <= 0.05 * Math.Abs(dx) && line.Width <= 0.25 * spacing;
            // Ledger lines are left out: the reader takes a head's step from the staff, and a row of them would read as one more staff line.
            if (thin && length < 3 * spacing) continue;
            var half = Math.Max(line.Width, thin ? 0.1 * spacing : minimum) / 2;
            double nx = -dy / length * half, ny = dx / length * half, ex = dx / length * half / 2, ey = dy / length * half / 2;
            shapes.Add((new List<double[]>
            {
                new[] { line.X1 - ex + nx, line.Y1 - ey + ny, line.X2 + ex + nx, line.Y2 + ey + ny, line.X2 + ex - nx, line.Y2 + ey - ny, line.X1 - ex - nx, line.Y1 - ey - ny },
            }, thin));
        }
        foreach (var fill in page.Fills)
        {
            // A thin bar was also read as a line (PdfContent.AddFill): it is painted once, as that line.
            double w = fill.MaxX - fill.MinX, h = fill.MaxY - fill.MinY;
            if (fill.Polygon is { Length: 8 or 10 } && Math.Min(w, h) <= 1.2 && Math.Max(w, h) >= 3 * Math.Max(Math.Min(w, h), 0.01)) continue;
            if (fill.Outline is { Count: > 0 } outline) shapes.Add((outline.ToList(), false));
            else if (fill.Polygon is { Length: >= 6 } polygon) shapes.Add((new List<double[]> { polygon }, false));
            else shapes.Add((new List<double[]> { new[] { fill.MinX, fill.MinY, fill.MaxX, fill.MinY, fill.MaxX, fill.MaxY, fill.MinX, fill.MaxY } }, false));
        }
        foreach (var glyph in page.Glyphs)
        {
            if (glyph.Font < 0 || glyph.Font >= set.Fonts.Count) continue;
            if ((shapes.Count & 255) == 0) context.Check();
            var font = set.Fonts[glyph.Font];
            // A font the PDF does not embed (a standard font) still shows its digits: a tab's fret numbers are often set in Helvetica or Times.
            var contours = font.Program?.Value is { } program ? program.Outline(glyph.Code, font.NameOf(glyph.Code), context.Check)
                : font.TwoByte ? null : VectorDigits.Outline(glyph.Code);
            if (contours is not { Count: > 0 }) continue;
            shapes.Add((contours.Select(c =>
            {
                var placed = new double[c.Length];
                for (var i = 0; i + 1 < c.Length; i += 2) (placed[i], placed[i + 1]) = glyph.Place(c[i], c[i + 1]);
                return placed;
            }).ToList(), false));
        }
        return shapes;
    }

    /// <summary>Marks the pixels whose centres lie inside the edges (nonzero winding), row by row; glyph ink (2) wins over line ink (1).</summary>
    private static void Fill(byte[] ink, int width, int height, List<(double X1, double Y1, double X2, double Y2)> edges, List<(double X, int Winding)> crossings,
        byte mark, ImportContext context)
    {
        if (edges.Count == 0) return;
        double top = edges.Min(e => Math.Min(e.Y1, e.Y2)), bottom = edges.Max(e => Math.Max(e.Y1, e.Y2));
        int first = Math.Max(0, (int)Math.Floor(top)), last = Math.Min(height - 1, (int)Math.Ceiling(bottom));
        for (var row = first; row <= last; row++)
        {
            if (((row - first) & 255) == 255) context.Check();
            var y = row + 0.5;
            crossings.Clear();
            foreach (var (x1, y1, x2, y2) in edges)
            {
                if (y1 == y2 || y < Math.Min(y1, y2) || y >= Math.Max(y1, y2)) continue;
                crossings.Add((x1 + (y - y1) * (x2 - x1) / (y2 - y1), y2 > y1 ? 1 : -1));
            }
            if (crossings.Count < 2) continue;
            crossings.Sort((a, b) => a.X.CompareTo(b.X));
            var winding = 0;
            for (var i = 0; i + 1 < crossings.Count; i++)
            {
                winding += crossings[i].Winding;
                if (winding == 0) continue;
                int from = Math.Max(0, (int)Math.Ceiling(crossings[i].X - 0.5)), to = Math.Min(width - 1, (int)Math.Ceiling(crossings[i + 1].X - 0.5) - 1);
                // A sliver narrower than a pixel still marks the pixel it lies in, so hairlines and thin stems are not lost.
                if (to < from && crossings[i + 1].X - crossings[i].X > 0.25) from = to = Math.Clamp((int)((crossings[i].X + crossings[i + 1].X) / 2), 0, width - 1);
                var rowStart = (long)row * width;
                for (var x = from; x <= to; x++) ink[rowStart + x] = Math.Max(ink[rowStart + x], mark);
            }
        }
    }
}
