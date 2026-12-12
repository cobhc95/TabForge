namespace TabForge.Services.Import;

// Owns: making a page picture fit to measure before its staves are looked for: a photo's page cut out (RasterPhoto), a dark page turned to dark-on-light, uneven light evened
//   (the local paper level divided out, then a Sauvola local threshold turning shading and speckle to paper), grain and speckle quietened,
//   a blur sharpened, a skew of up to 6 degrees
//   turned level (the angle whose row profile is sharpest) and a wobble or bow in the lines taken out (strips of the page shifted up or down
//   to line up with their neighbours).
// Does not own: the levels, staves and verticals measured afterwards (RasterPage) or decoding (PdfImageRef).
// Tests: PdfPictureRobustnessTests.
/// <summary>Cleans one page picture so a photo, a skewed scan or a warped copy is measured like a flat, level page. A clean page comes back as it was.</summary>
internal static class RasterCleanup
{
    private const double MaxSkewDegrees = 6;
    private const double LeastSkewDegrees = 0.08;
    /// <summary>The spread of the local paper level (grey steps between the 10th and 90th percentile of the page's cells) that counts as uneven light.</summary>
    private const int UnevenLight = 24;
    private const double SauvolaK = 0.15;

    /// <summary>A picture as the denoiser sees it: turned over when light on dark, its light evened (for training the denoiser).</summary>
    internal static GreyImage Lit(GreyImage image, ImportContext context) => EvenLight(LightOnDark(image), context);

    /// <summary><paramref name="image"/> made dark-on-light, evenly lit, level and straight (a new picture when anything changed).</summary>
    public static GreyImage Prepare(GreyImage image, ImportContext context, DenoiseNet? denoise)
    {
        if (image.Width < 32 || image.Height < 32) return image;
        // A photo's dark background would turn the whole picture over: the page is cut out first.
        image = RasterPhoto.Page(image, context);
        context.Check();
        image = LightOnDark(image);
        context.Check();
        image = EvenLight(image, context);
        context.Check();
        // A grainy page is quietened and not sharpened as well: sharpening would bring its grain back.
        var quiet = Quiet(image, context, denoise);
        context.Check();
        image = ReferenceEquals(quiet, image) ? Sharp(image, context) : quiet;
        context.Check();
        image = Level(image, context);
        context.Check();
        image = RasterDashes.Joined(image, context);
        context.Check();
        return Straight(image, context);
    }

    private static int Mode(byte[] pixels)
    {
        var histogram = new int[256];
        foreach (var p in pixels) histogram[p]++;
        return Array.IndexOf(histogram, histogram.Max());
    }

    private static GreyImage LightOnDark(GreyImage image)
    {
        if (Mode(image.Pixels) >= 128) return image;
        var pixels = new byte[image.Pixels.Length];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(255 - image.Pixels[i]);
        return image with { Pixels = pixels };
    }

    /// <summary>A grid of cells over the picture, each about a fortieth of its shorter side.</summary>
    internal static (int Cell, int Columns, int Rows) Grid(GreyImage image)
    {
        var cell = Math.Clamp(Math.Min(image.Width, image.Height) / 40, 16, 128);
        return (cell, (image.Width + cell - 1) / cell, (image.Height + cell - 1) / cell);
    }

    /// <summary>A value of the cell grid at pixel (x, y), interpolated between cell centres.</summary>
    internal static double Sample(double[] grid, int columns, int rows, int cell, int x, int y)
    {
        double gx = Math.Clamp((x + 0.5) / cell - 0.5, 0, columns - 1), gy = Math.Clamp((y + 0.5) / cell - 0.5, 0, rows - 1);
        int x0 = (int)gx, y0 = (int)gy, x1 = Math.Min(columns - 1, x0 + 1), y1 = Math.Min(rows - 1, y0 + 1);
        double fx = gx - x0, fy = gy - y0;
        var top = grid[y0 * columns + x0] * (1 - fx) + grid[y0 * columns + x1] * fx;
        var bottom = grid[y1 * columns + x0] * (1 - fx) + grid[y1 * columns + x1] * fx;
        return top * (1 - fy) + bottom * fy;
    }

    /// <summary>Uneven light evened: each pixel divided by its local paper level (the 90th percentile of its cell), then a Sauvola threshold
    /// over the evened cells turns what is lighter than its neighbourhood's ink to paper. An evenly lit page is left alone.</summary>
    private static GreyImage EvenLight(GreyImage image, ImportContext context)
    {
        var (cell, columns, rows) = Grid(image);
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        var paper = new double[columns * rows];
        var histogram = new int[256];
        for (var r = 0; r < rows; r++)
        {
            context.Check();
            for (var c = 0; c < columns; c++)
            {
                Array.Clear(histogram);
                int x0 = c * cell, y0 = r * cell, x1 = Math.Min(w, x0 + cell), y1 = Math.Min(h, y0 + cell), count = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++) { histogram[src[y * w + x]]++; count++; }
                int seen = 0, level = 255;
                for (; level > 0; level--) { seen += histogram[level]; if (seen >= count / 10) break; }
                paper[r * columns + c] = Math.Max(1, level);
            }
        }
        var order = paper.Order().ToArray();
        if (order[order.Length * 9 / 10] - order[order.Length / 10] < UnevenLight && order[order.Length / 2] >= 160) return image;

        // A cell all ink (a dark beam, a thick title) has no paper of its own: it takes the brightest paper of its neighbours.
        var smooth = new double[paper.Length];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                var best = paper[r * columns + c];
                for (var dr = -1; dr <= 1; dr++)
                    for (var dc = -1; dc <= 1; dc++)
                        if (r + dr >= 0 && r + dr < rows && c + dc >= 0 && c + dc < columns) best = Math.Max(best, paper[(r + dr) * columns + c + dc]);
                smooth[r * columns + c] = best;
            }
        var even = new byte[src.Length];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
                even[y * w + x] = (byte)Math.Min(255, src[y * w + x] * 255.0 / Sample(smooth, columns, rows, cell, x, y));
        }
        var mean = new double[columns * rows];
        var spread = new double[columns * rows];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                int x0 = c * cell, y0 = r * cell, x1 = Math.Min(w, x0 + cell), y1 = Math.Min(h, y0 + cell);
                double sum = 0, squares = 0, count = 0;
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++) { double v = even[y * w + x]; sum += v; squares += v * v; count++; }
                var m = sum / count;
                mean[r * columns + c] = m;
                spread[r * columns + c] = Math.Sqrt(Math.Max(0, squares / count - m * m));
            }
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                double m = Sample(mean, columns, rows, cell, x, y), s = Sample(spread, columns, rows, cell, x, y);
                var threshold = m * (1 + SauvolaK * (s / 128 - 1));
                if (even[y * w + x] > Math.Max(threshold, 0.6 * 255)) even[y * w + x] = 255;
            }
        }
        return image with { Pixels = even };
    }

    /// <summary>Speckle and grain taken out when the paper is grainy (fewer than 80% of its light pixels within 10 steps of the paper level):
    /// each pixel, after a 3 x 3 mean, takes the darkest of the medians of five pixels across, down and along both diagonals, so a lone dot goes and a
    /// thin line in any of those directions stays.</summary>
    private static GreyImage Quiet(GreyImage image, ImportContext context, DenoiseNet? denoise)
    {
        var src = image.Pixels;
        var paper = Mode(src);
        long light = 0, near = 0;
        for (var i = 0; i < src.Length; i += 3)
        {
            if (src[i] < 0.7 * paper) continue;
            light++;
            if (Math.Abs(src[i] - paper) <= 10) near++;
        }
        if (light == 0 || near >= 0.8 * light) return image;
        // The trained denoiser, when there is one, cleans a grainy page in place of the mean and medians below.
        if (denoise is not null) return denoise.Apply(image, context);
        int w = image.Width, h = image.Height;
        // The mean of each 3 x 3 block first takes the grain down to a third; the medians then remove what is left of the speckle. Staff lines
        // under 8 pixels apart (a small photo of a manuscript) leave a gap of a row or two, which the mean would fill: there the medians work alone.
        var rows = new double[h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++) if (src[y * w + x] <= 0.8 * paper) rows[y]++;
        if (Period(rows, h) is not (>= 4 and < 8)) src = Mean(src, w, h, context);
        var pixels = new byte[src.Length];
        Span<byte> across = stackalloc byte[5], down = stackalloc byte[5], fall = stackalloc byte[5], rise = stackalloc byte[5];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                for (var k = 0; k < 5; k++)
                {
                    int cx = Math.Clamp(x + k - 2, 0, w - 1), cy = Math.Clamp(y + k - 2, 0, h - 1), cy2 = Math.Clamp(y + 2 - k, 0, h - 1);
                    across[k] = src[y * w + cx];
                    down[k] = src[cy * w + x];
                    fall[k] = src[cy * w + cx];
                    rise[k] = src[cy2 * w + cx];
                }
                across.Sort();
                down.Sort();
                fall.Sort();
                rise.Sort();
                // The diagonals keep the slanted strokes of thin digits (a 2, a 7, the sides of a 0) that both straight medians would remove.
                pixels[y * w + x] = Math.Min(Math.Min(across[2], down[2]), Math.Min(fall[2], rise[2]));
            }
        }
        return image with { Pixels = pixels };
    }

    private static byte[] Mean(byte[] src, int w, int h, ImportContext context)
    {
        var mean = new byte[src.Length];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                var sum = 0;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++) sum += src[Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1)];
                mean[y * w + x] = (byte)((sum + 4) / 9);
            }
        }
        return mean;
    }

    /// <summary>How many pixels the edges of dark shapes take to reach the paper (the median over rows, from 35% to 90% of the paper level);
    /// about 1 on a sharp page.</summary>
    internal static double EdgeWidth(GreyImage image)
    {
        int w = image.Width, h = image.Height, paper = Mode(image.Pixels);
        double dark = 0.35 * paper, light = 0.9 * paper;
        var widths = new List<int>();
        for (var y = 0; y < h; y += 3)
            for (var x = 1; x < w - 1; x++)
            {
                if (image.Pixels[y * w + x] > dark || image.Pixels[y * w + x + 1] <= dark) continue;
                var end = x + 1;
                while (end < w && end - x <= 12 && image.Pixels[y * w + end] < light) end++;
                if (end < w && end - x <= 12) widths.Add(end - x);
            }
        if (widths.Count < 50) return 0;
        widths.Sort();
        return widths[widths.Count / 2];
    }

    /// <summary>A blurred page (edges wider than 2.5 pixels) sharpened by an unsharp mask of the blur's own width, so thin digit strokes
    /// regain the darkness a blur took from them.</summary>
    private static GreyImage Sharp(GreyImage image, ImportContext context)
    {
        var edge = EdgeWidth(image);
        if (edge < 2.5) return image;
        var sigma = Math.Min(4, edge / 1.67);
        int w = image.Width, h = image.Height, radius = (int)Math.Ceiling(2.5 * sigma);
        var kernel = new double[2 * radius + 1];
        for (var k = -radius; k <= radius; k++) kernel[k + radius] = Math.Exp(-k * k / (2 * sigma * sigma));
        var total = kernel.Sum();
        for (var k = 0; k < kernel.Length; k++) kernel[k] /= total;
        var src = image.Pixels;
        var across = new byte[src.Length];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                double sum = 0;
                for (var k = -radius; k <= radius; k++) sum += kernel[k + radius] * src[y * w + Math.Clamp(x + k, 0, w - 1)];
                across[y * w + x] = (byte)Math.Round(sum);
            }
        }
        var pixels = new byte[src.Length];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                double sum = 0;
                for (var k = -radius; k <= radius; k++) sum += kernel[k + radius] * across[Math.Clamp(y + k, 0, h - 1) * w + x];
                pixels[y * w + x] = (byte)Math.Clamp(Math.Round(src[y * w + x] + 2 * (src[y * w + x] - sum)), 0, 255);
            }
        }
        return image with { Pixels = pixels };
    }

    /// <summary>The picture turned level: the skew is the angle (within 6 degrees) along which the dark pixels' row profile is sharpest.</summary>
    private static GreyImage Level(GreyImage image, ImportContext context)
    {
        var degrees = Skew(image, context);
        if (Math.Abs(degrees) < LeastSkewDegrees) return image;
        int w = image.Width, h = image.Height, paper = Mode(image.Pixels);
        double a = degrees * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), cx = w / 2.0, cy = h / 2.0;
        var src = image.Pixels;
        var pixels = new byte[src.Length];
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                double sx = cx + (x - cx) * cos - (y - cy) * sin, sy = cy + (x - cx) * sin + (y - cy) * cos;
                pixels[y * w + x] = Bilinear(src, w, h, sx, sy, paper);
            }
        }
        return image with { Pixels = pixels };
    }

    internal static byte Bilinear(byte[] src, int w, int h, double x, double y, int outside)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        double fx = x - x0, fy = y - y0;
        double At(int px, int py) => px < 0 || py < 0 || px >= w || py >= h ? outside : src[py * w + px];
        var top = At(x0, y0) * (1 - fx) + At(x0 + 1, y0) * fx;
        var bottom = At(x0, y0 + 1) * (1 - fx) + At(x0 + 1, y0 + 1) * fx;
        return (byte)Math.Clamp(Math.Round(top * (1 - fy) + bottom * fy), 0, 255);
    }

    /// <summary>The skew in degrees (positive: lines fall to the right), found on a copy shrunk by keeping each block's darkest pixel.</summary>
    internal static double Skew(GreyImage image, ImportContext context)
    {
        var f = Math.Max(1, (Math.Max(image.Width, image.Height) + 1199) / 1200);
        int w = image.Width, sw = (image.Width + f - 1) / f, sh = (image.Height + f - 1) / f;
        var dark = 0.75 * Mode(image.Pixels);
        var points = new List<(int X, int Y)>();
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
            {
                var least = 255;
                for (var dy = 0; dy < f && y * f + dy < image.Height; dy++)
                    for (var dx = 0; dx < f && x * f + dx < w; dx++) least = Math.Min(least, image.Pixels[(y * f + dy) * w + x * f + dx]);
                if (least <= dark) points.Add((x, y));
            }
        if (points.Count < 200) return 0;
        var stride = Math.Max(1, points.Count / 250_000);
        if (stride > 1) points = points.Where((_, i) => i % stride == 0).ToList();
        var reach = (int)Math.Ceiling(sw * Math.Tan(MaxSkewDegrees * Math.PI / 180)) + 2;
        var rows = new int[sh + 2 * reach + 2];
        double Sharpness(double degrees)
        {
            Array.Clear(rows);
            var t = Math.Tan(degrees * Math.PI / 180);
            foreach (var (x, y) in points) rows[(int)Math.Round(y - x * t) + reach]++;
            double sum = 0;
            foreach (var n in rows) sum += (double)n * n;
            return sum;
        }
        double best = 0, bestScore = Sharpness(0);
        for (var d = -MaxSkewDegrees; d <= MaxSkewDegrees + 1e-9; d += 0.25)
        {
            context.Check();
            var s = Sharpness(d);
            if (s > bestScore) { best = d; bestScore = s; }
        }
        var centre = best;
        for (var d = centre - 0.25; d <= centre + 0.25 + 1e-9; d += 0.02)
        {
            var s = Sharpness(d);
            if (s > bestScore * 1.0005) { best = d; bestScore = s; }
        }
        return best;
    }

    /// <summary>The lines' wobble taken out: the page cut into upright strips, each strip's dark-row profile matched to its left neighbour's
    /// (within 0.4 of the line spacing, so a strip never slips a whole line), and every column shifted by its interpolated offset.</summary>
    private static GreyImage Straight(GreyImage image, ImportContext context)
    {
        int w = image.Width, h = image.Height;
        var strips = Math.Clamp(w / 120, 4, 24);
        var stripWidth = w / strips;
        if (stripWidth < 16) return image;
        var src = image.Pixels;
        var level = 0.75 * Mode(src);
        var profiles = new double[strips][];
        for (var s = 0; s < strips; s++)
        {
            context.Check();
            var profile = profiles[s] = new double[h];
            for (var y = 0; y < h; y++)
                for (var x = s * stripWidth; x < (s + 1) * stripWidth; x++)
                    if (src[y * w + x] <= level) profile[y]++;
        }
        var spacing = Period(profiles[strips / 2], h);
        if (spacing < 4) return image;
        var reach = Math.Max(1, (int)(0.4 * spacing));
        var offsets = new double[strips];
        for (var s = strips / 2 + 1; s < strips; s++) offsets[s] = offsets[s - 1] + Shift(profiles[s - 1], profiles[s], reach);
        for (var s = strips / 2 - 1; s >= 0; s--) offsets[s] = offsets[s + 1] - Shift(profiles[s], profiles[s + 1], reach);
        if (offsets.All(o => Math.Abs(o) < 1)) return image;
        var paper = Mode(src);
        var pixels = new byte[src.Length];
        for (var x = 0; x < w; x++)
        {
            if ((x & 255) == 0) context.Check();
            var at = Math.Clamp((x + 0.5) / stripWidth - 0.5, 0, strips - 1);
            int s0 = (int)at, s1 = Math.Min(strips - 1, s0 + 1);
            var offset = offsets[s0] + (offsets[s1] - offsets[s0]) * (at - s0);
            for (var y = 0; y < h; y++) pixels[y * w + x] = Bilinear(src, w, h, x, y + offset, paper);
        }
        return image with { Pixels = pixels };
    }

    /// <summary>The rows <paramref name="right"/> lies below <paramref name="left"/> (sub-pixel), where their profiles agree best; 0 when the
    /// strips hold too little ink to say, or when no shift agrees clearly better than none.</summary>
    private static double Shift(double[] left, double[] right, int reach)
    {
        if (left.Sum() < 50 || right.Sum() < 50) return 0;
        var scores = new double[2 * reach + 1];
        for (var d = -reach; d <= reach; d++)
        {
            double sum = 0;
            for (var y = Math.Max(0, -d); y < left.Length && y + d < right.Length; y++) sum += left[y] * right[y + d];
            scores[d + reach] = sum;
        }
        var best = Array.IndexOf(scores, scores.Max());
        if (best == reach || scores[best] < 1.03 * scores[reach]) return 0;
        // A parabola through the peak and its neighbours places the shift between rows.
        if (best > 0 && best < scores.Length - 1)
        {
            double a = scores[best - 1], b = scores[best], c = scores[best + 1], denominator = a - 2 * b + c;
            if (denominator < 0) return best - reach + 0.5 * (a - c) / denominator;
        }
        return best - reach;
    }

    /// <summary>The commonest distance between dark rows (the line spacing) from the profile's autocorrelation; 0 when there is none.</summary>
    private static int Period(double[] profile, int h)
    {
        var mean = profile.Average();
        var top = Math.Min(h / 8, 120);
        if (top < 6) return 0;
        var scores = new double[top + 2];
        for (var lag = 3; lag <= top + 1; lag++)
            for (var y = 0; y + lag < h; y++) scores[lag] += (profile[y] - mean) * (profile[y + lag] - mean);
        var most = scores.Max();
        if (most <= 0) return 0;
        // The first clear peak: a multiple of the spacing correlates almost as well, a fraction of it does not.
        for (var lag = 4; lag <= top; lag++)
            if (scores[lag] >= 0.5 * most && scores[lag] >= scores[lag - 1] && scores[lag] >= scores[lag + 1]) return lag;
        return 0;
    }
}
