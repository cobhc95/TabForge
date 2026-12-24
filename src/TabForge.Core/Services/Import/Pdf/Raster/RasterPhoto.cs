namespace TabForge.Services.Import;

// Owns: a photo of a page held up against a darker background (a museum case, a desk): the page found as the largest light patch on a copy
//   about 1000 pixels across (Otsu's level, two erosions so thin light strokes and white-on-black lines do not count), its four corners
//   (the patch's extreme points along the diagonals), its perspective turned back to a rectangle, and glare evened by stretching each
//   cell of the page between its own ink and paper levels.
// Does not own: the rest of the cleanup (RasterCleanup) or decoding (PdfImageRef).
// Tests: PdfPictureRobustnessTests.
/// <summary>Finds the page in a photo and makes it a flat, evenly lit picture of the page alone. A scan or screenshot comes back as it was.</summary>
internal static class RasterPhoto
{
    private const int SmallSide = 1000;
    /// <summary>The page covers at least this share of the photo and at most the upper share (a scan fills almost all of it).</summary>
    private const double LeastShare = 0.05, MostShare = 0.8;
    /// <summary>The light patch fills at least this share of its corners' quadrilateral (a page, not a wedge of light or a lamp).</summary>
    private const double LeastFill = 0.6;
    /// <summary>The background is at least this many grey steps darker than the page.</summary>
    private const int LeastContrast = 50;
    /// <summary>At most this share of the picture around the page is as light as paper: around a page lying on a table it is the table; a
    /// scan's white margins and the paper between its staves are light.</summary>
    private const double MostLightAround = 0.3;
    /// <summary>Glare evening: the least ink-to-paper spread a cell is stretched over (more would turn the paper's grain to ink), and the grain
    /// below the paper level that still counts as paper.</summary>
    private const double LeastSpread = 100, PaperGrain = 12;
    /// <summary>A page squared to a shorter side under this many pixels (a small photo) is drawn larger, smoothly, so its staves can be measured.</summary>
    private const int ReadableSide = 1200;

    /// <summary>The page cut out of <paramref name="image"/> and squared, glare evened; <paramref name="image"/> itself when no page stands out.</summary>
    public static GreyImage Page(GreyImage image, ImportContext context)
    {
        if (Corners(image) is not { } corners) return image;
        context.Check();
        return Even(Squared(image, corners, context), context);
    }

    /// <summary>The upright part of <paramref name="image"/> the page stands in, or null when no page stands out.</summary>
    public static GreyImage? Sheet(GreyImage image)
    {
        if (Corners(image) is not { } corners) return null;
        int left = Math.Max(0, (int)corners.Min(c => c.X)), right = Math.Min(image.Width, (int)Math.Ceiling(corners.Max(c => c.X)) + 1);
        int top = Math.Max(0, (int)corners.Min(c => c.Y)), bottom = Math.Min(image.Height, (int)Math.Ceiling(corners.Max(c => c.Y)) + 1);
        var part = new byte[(right - left) * (bottom - top)];
        for (var y = top; y < bottom; y++) image.Pixels.AsSpan(y * image.Width + left, right - left).CopyTo(part.AsSpan((y - top) * (right - left)));
        return new GreyImage(right - left, bottom - top, part);
    }

    /// <summary>The page's corners in the picture (top left, top right, bottom right, bottom left), or null when no page stands out.</summary>
    internal static (double X, double Y)[]? Corners(GreyImage image)
    {
        var k = Math.Max(1, (Math.Max(image.Width, image.Height) + SmallSide - 1) / SmallSide);
        int sw = image.Width / k, sh = image.Height / k;
        if (sw < 32 || sh < 32) return null;
        var small = new byte[sw * sh];
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < k; dy++)
                    for (var dx = 0; dx < k; dx++) sum += image.Pixels[(y * k + dy) * image.Width + x * k + dx];
                small[y * sw + x] = (byte)(sum / (k * k));
            }
        var level = Otsu(small);
        var light = new bool[small.Length];
        for (var i = 0; i < small.Length; i++) light[i] = small[i] > level;
        for (var n = 0; n < 2; n++) light = Eroded(light, sw, sh);
        var patch = Largest(light, sw, sh);
        if (patch.Count < LeastShare * small.Length || patch.Count > MostShare * small.Length) return null;
        (int X, int Y) tl = patch[0], tr = patch[0], br = patch[0], bl = patch[0];
        foreach (var p in patch)
        {
            if (p.X + p.Y < tl.X + tl.Y) tl = p;
            if (p.X - p.Y > tr.X - tr.Y) tr = p;
            if (p.X + p.Y > br.X + br.Y) br = p;
            if (p.Y - p.X > bl.Y - bl.X) bl = p;
        }
        var quad = new[] { tl, tr, br, bl };
        var area = 0.0;
        for (var i = 0; i < 4; i++) area += quad[i].X * (double)quad[(i + 1) % 4].Y - quad[(i + 1) % 4].X * (double)quad[i].Y;
        area = Math.Abs(area) / 2;
        if (area < LeastShare * small.Length || patch.Count < LeastFill * area) return null;
        double inside = patch.Average(p => (double)small[p.Y * sw + p.X]), outside = 0;
        int outsideCount = 0, outsideLight = 0;
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
                if (!Within(quad, x, y)) { outside += small[y * sw + x]; outsideCount++; if (small[y * sw + x] > level) outsideLight++; }
        if (outsideCount == 0 || outside / outsideCount > inside - LeastContrast || outsideLight > MostLightAround * outsideCount) return null;
        return quad.Select(p => ((p.X + 0.5) * k, (p.Y + 0.5) * k)).ToArray();
    }

    private static int Otsu(byte[] pixels)
    {
        var histogram = new double[256];
        foreach (var p in pixels) histogram[p]++;
        double total = pixels.Length, sum = 0, below = 0, belowSum = 0, best = -1;
        for (var v = 0; v < 256; v++) sum += v * histogram[v];
        var level = 128;
        for (var t = 0; t < 256; t++)
        {
            below += histogram[t];
            belowSum += t * histogram[t];
            if (below == 0 || below == total) continue;
            double mb = belowSum / below, mf = (sum - belowSum) / (total - below);
            var between = below * (total - below) * (mb - mf) * (mb - mf);
            if (between > best) { best = between; level = t; }
        }
        return level;
    }

    private static bool[] Eroded(bool[] mask, int w, int h)
    {
        var output = new bool[mask.Length];
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var i = y * w + x;
                output[i] = mask[i] && mask[i - 1] && mask[i + 1] && mask[i - w] && mask[i + w];
            }
        return output;
    }

    /// <summary>The pixels of the largest 4-connected patch of <paramref name="mask"/>.</summary>
    private static List<(int X, int Y)> Largest(bool[] mask, int w, int h)
    {
        var seen = new bool[mask.Length];
        var best = new List<(int X, int Y)>();
        var queue = new Queue<int>();
        for (var start = 0; start < mask.Length; start++)
        {
            if (!mask[start] || seen[start]) continue;
            var patch = new List<(int X, int Y)>();
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var i = queue.Dequeue();
                int x = i % w, y = i / w;
                patch.Add((x, y));
                if (x > 0 && mask[i - 1] && !seen[i - 1]) { seen[i - 1] = true; queue.Enqueue(i - 1); }
                if (x < w - 1 && mask[i + 1] && !seen[i + 1]) { seen[i + 1] = true; queue.Enqueue(i + 1); }
                if (y > 0 && mask[i - w] && !seen[i - w]) { seen[i - w] = true; queue.Enqueue(i - w); }
                if (y < h - 1 && mask[i + w] && !seen[i + w]) { seen[i + w] = true; queue.Enqueue(i + w); }
            }
            if (patch.Count > best.Count) best = patch;
        }
        return best;
    }

    /// <summary>Whether (x, y) lies inside the convex quadrilateral (corners in clockwise order on screen).</summary>
    private static bool Within((int X, int Y)[] quad, int x, int y)
    {
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (quad[i], quad[(i + 1) % 4]);
            if ((b.X - a.X) * (double)(y - a.Y) - (b.Y - a.Y) * (double)(x - a.X) < 0) return false;
        }
        return true;
    }

    /// <summary>The quadrilateral drawn out to a rectangle as wide as its longer top or bottom side and as tall as its longer left or right
    /// side (up to four times that when the page is small), each pixel taken through the perspective that maps the rectangle onto the quadrilateral.</summary>
    private static GreyImage Squared(GreyImage image, (double X, double Y)[] q, ImportContext context)
    {
        static double Length((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        double across = Math.Max(Length(q[0], q[1]), Length(q[3], q[2])), down = Math.Max(Length(q[0], q[3]), Length(q[1], q[2]));
        var grow = Math.Clamp(Math.Ceiling(ReadableSide / Math.Min(across, down)), 1, 4);
        int w = (int)Math.Round(across * grow), h = (int)Math.Round(down * grow);
        // The square-to-quadrilateral perspective (Heckbert): x = (a u + b v + c) / (g u + h v + 1), y likewise with d, e, f.
        double dx1 = q[1].X - q[2].X, dx2 = q[3].X - q[2].X, dx3 = q[0].X - q[1].X + q[2].X - q[3].X;
        double dy1 = q[1].Y - q[2].Y, dy2 = q[3].Y - q[2].Y, dy3 = q[0].Y - q[1].Y + q[2].Y - q[3].Y;
        var det = dx1 * dy2 - dx2 * dy1;
        double g = det == 0 ? 0 : (dx3 * dy2 - dx2 * dy3) / det, hh = det == 0 ? 0 : (dx1 * dy3 - dx3 * dy1) / det;
        double a = q[1].X - q[0].X + g * q[1].X, b = q[3].X - q[0].X + hh * q[3].X, c = q[0].X;
        double d = q[1].Y - q[0].Y + g * q[1].Y, e = q[3].Y - q[0].Y + hh * q[3].Y, f = q[0].Y;
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            var v = (y + 0.5) / h;
            for (var x = 0; x < w; x++)
            {
                var u = (x + 0.5) / w;
                var z = g * u + hh * v + 1;
                pixels[y * w + x] = RasterCleanup.Bilinear(image.Pixels, image.Width, image.Height, (a * u + b * v + c) / z - 0.5, (d * u + e * v + f) / z - 0.5, 255);
            }
        }
        return new GreyImage(w, h, pixels);
    }

    /// <summary>Glare evened: every pixel stretched between its neighbourhood's ink (2nd percentile) and paper (90th percentile) levels, so
    /// washed-out ink under a reflection is as dark as the rest; a cell with no ink of its own is not stretched more than a fixed amount.</summary>
    private static GreyImage Even(GreyImage image, ImportContext context)
    {
        var (cell, columns, rows) = RasterCleanup.Grid(image);
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        var paper = new double[columns * rows];
        var ink = new double[columns * rows];
        var histogram = new int[256];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                Array.Clear(histogram);
                int x0 = c * cell, y0 = r * cell, x1 = Math.Min(w, x0 + cell), y1 = Math.Min(h, y0 + cell), count = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++) { histogram[src[y * w + x]]++; count++; }
                int seen = 0, high = 255, low = 0;
                for (; high > 0; high--) { seen += histogram[high]; if (seen >= count / 10) break; }
                for (seen = 0; low < 255; low++) { seen += histogram[low]; if (seen >= count / 50) break; }
                (paper[r * columns + c], ink[r * columns + c]) = (high, low);
            }
        // Each cell takes the brightest paper and darkest ink of its neighbours: a cell all ink or all paper has no level of its own.
        var topPaper = new double[paper.Length];
        var topInk = new double[ink.Length];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                double p = 0, i = 255;
                for (var dr = -1; dr <= 1; dr++)
                    for (var dc = -1; dc <= 1; dc++)
                        if (r + dr >= 0 && r + dr < rows && c + dc >= 0 && c + dc < columns)
                            (p, i) = (Math.Max(p, paper[(r + dr) * columns + c + dc]), Math.Min(i, ink[(r + dr) * columns + c + dc]));
                (topPaper[r * columns + c], topInk[r * columns + c]) = (p, i);
            }
        var pixels = new byte[src.Length];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                double p = RasterCleanup.Sample(topPaper, columns, rows, cell, x, y), i = RasterCleanup.Sample(topInk, columns, rows, cell, x, y);
                var spread = Math.Max(LeastSpread, p - i);
                pixels[y * w + x] = (byte)Math.Clamp(Math.Round(255 - Math.Max(0, p - src[y * w + x] - PaperGrain) * 255 / spread), 0, 255);
            }
        }
        return image with { Pixels = pixels };
    }
}
