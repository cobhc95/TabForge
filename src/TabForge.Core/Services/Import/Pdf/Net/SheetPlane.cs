namespace TabForge.Services.Import;

// Owns: the picture arithmetic of the sheet reader, on planes of numbers: shrinking by area, enlarging, blurring, spreading and thinning ink,
//   sampling at any place, and "ink" (paper to 0 and ink to 1 whatever the light). The same steps, sizes and edges as in training, so the
//   networks see here what they learned from.
// Does not own: decoding pictures (PdfImageRef) or what the pixels mean (SheetSnap, SheetPageFinder, SheetDecoder).
// Tests: SheetReaderTests.
/// <summary>A plane of numbers, rows top first.</summary>
internal sealed class SheetPlane(int width, int height, float[]? values = null)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public float[] Values { get; } = values ?? new float[(long)width * height];
    public ref float this[int y, int x] => ref Values[y * Width + x];

    public static SheetPlane From(GreyImage image)
    {
        var plane = new SheetPlane(image.Width, image.Height);
        for (var i = 0; i < plane.Values.Length; i++) plane.Values[i] = image.Pixels[i];
        return plane;
    }

    /// <summary>The value below which a share <paramref name="share"/> of <paramref name="values"/> lies (sorts them).</summary>
    public static float Quantile(float[] values, double share)
    {
        if (values.Length == 0) return 0;
        Array.Sort(values);
        var at = share * (values.Length - 1);
        var low = (int)at;
        return low + 1 >= values.Length ? values[^1] : (float)(values[low] + (at - low) * (values[low + 1] - values[low]));
    }

    public static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToArray();
        return v.Length == 0 ? 0 : (v[(v.Length - 1) / 2] + v[v.Length / 2]) / 2;
    }

    /// <summary>The value at (x, y) between pixels. Outside: <paramref name="outside"/>, or the nearest edge when it is not a number.</summary>
    public float At(double x, double y, float outside)
    {
        if (float.IsNaN(outside)) { x = Math.Clamp(x, 0, Width - 1); y = Math.Clamp(y, 0, Height - 1); }
        if (!(x > -1 && y > -1 && x < Width && y < Height)) return outside;
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        if (x0 >= 0 && y0 >= 0 && x0 + 1 < Width && y0 + 1 < Height)
        {
            var i = y0 * Width + x0;
            var top = Values[i] + fx * (Values[i + 1] - Values[i]);
            var low = Values[i + Width] + fx * (Values[i + Width + 1] - Values[i + Width]);
            return top + fy * (low - top);
        }
        float Pick(int r, int c) => r >= 0 && c >= 0 && r < Height && c < Width ? Values[r * Width + c]
            : float.IsNaN(outside) ? Values[Math.Clamp(r, 0, Height - 1) * Width + Math.Clamp(c, 0, Width - 1)] : outside;
        var a = Pick(y0, x0) + fx * (Pick(y0, x0 + 1) - Pick(y0, x0));
        var b = Pick(y0 + 1, x0) + fx * (Pick(y0 + 1, x0 + 1) - Pick(y0 + 1, x0));
        return a + fy * (b - a);
    }

    /// <summary>The plane at another size: averaged over each new pixel's area when shrinking, else smooth between pixels.</summary>
    public SheetPlane Resize(int width, int height, bool cubic = false)
    {
        if (width == Width && height == Height) return this;
        var across = Weights(Width, width, cubic);
        var down = Weights(Height, height, cubic);
        var half = new SheetPlane(width, Height);
        Parallel.For(0, Height, y =>
        {
            var from = Values.AsSpan(y * Width, Width);
            var to = half.Values.AsSpan(y * width, width);
            for (var x = 0; x < width; x++)
            {
                var (start, w) = across[x];
                float sum = 0;
                for (var k = 0; k < w.Length; k++) sum += w[k] * from[Math.Clamp(start + k, 0, from.Length - 1)];
                to[x] = sum;
            }
        });
        var done = new SheetPlane(width, height);
        Parallel.For(0, height, y =>
        {
            var (start, w) = down[y];
            var to = done.Values.AsSpan(y * width, width);
            for (var k = 0; k < w.Length; k++)
            {
                var from = half.Values.AsSpan(Math.Clamp(start + k, 0, Height - 1) * width, width);
                for (var x = 0; x < width; x++) to[x] += w[k] * from[x];
            }
        });
        return done;
    }

    private static (int Start, float[] W)[] Weights(int from, int to, bool cubic)
    {
        var step = (double)from / to;
        var all = new (int, float[])[to];
        for (var i = 0; i < to; i++)
        {
            if (step > 1)
            {
                double a = i * step, b = Math.Min(from, a + step);
                int first = (int)Math.Floor(a), last = Math.Min(from, (int)Math.Ceiling(b - 1e-9));
                var w = new float[Math.Max(1, last - first)];
                for (var k = 0; k < w.Length; k++) w[k] = (float)((Math.Min(b, first + k + 1) - Math.Max(a, first + k)) / (b - a));
                all[i] = (first, w);
                continue;
            }
            var at = (i + .5) * step - .5;
            var low = (int)Math.Floor(at);
            var t = at - low;
            if (!cubic) { all[i] = (low, new[] { (float)(1 - t), (float)t }); continue; }
            static double Near(double d) => ((1.25 * d - 2.25) * d) * d + 1;            // the cubic with a = -0.75
            static double Far(double d) => ((-.75 * d + 3.75) * d - 6) * d + 3;
            all[i] = (low - 1, new[] { (float)Far(1 + t), (float)Near(t), (float)Near(1 - t), (float)Far(2 - t) });
        }
        return all;
    }

    /// <summary>The largest (or smallest) value within a box of <paramref name="w"/> by <paramref name="h"/> (odd) round every pixel; outside the plane does not count.</summary>
    public SheetPlane Extreme(int w, int h, bool largest)
    {
        var a = w > 1 ? new SheetPlane(Width, Height) : this;
        if (w > 1) Parallel.For(0, Height, y => Slide(Values, y * Width, 1, Width, a.Values, w / 2, largest));
        if (h <= 1) return a;
        var b = new SheetPlane(Width, Height);
        Parallel.For(0, Width, x => Slide(a.Values, x, Width, Height, b.Values, h / 2, largest));
        return b;
    }

    public SheetPlane Open(int w, int h) => Extreme(w, h, false).Extreme(w, h, true);
    public SheetPlane Close(int w, int h) => Extreme(w, h, true).Extreme(w, h, false);

    private static void Slide(float[] from, int start, int step, int n, float[] to, int reach, bool largest)
    {
        // The best value so far, kept in a queue whose values only fall: one pass whatever the reach.
        var queue = new int[n];
        int head = 0, tail = 0, next = 0;
        for (var i = 0; i < n; i++)
        {
            for (; next < n && next <= i + reach; next++)
            {
                var v = from[start + next * step];
                while (tail > head && (largest ? from[start + queue[tail - 1] * step] <= v : from[start + queue[tail - 1] * step] >= v)) tail--;
                queue[tail++] = next;
            }
            while (queue[head] < i - reach) head++;
            to[start + i * step] = from[start + queue[head] * step];
        }
    }

    /// <summary>Weighted by <paramref name="kernel"/> (odd length) in both directions; the plane is mirrored at its edges.</summary>
    public SheetPlane Smooth(float[] across, float[] down)
    {
        var a = across.Length == 1 ? this : new SheetPlane(Width, Height);
        if (across.Length > 1)
            Parallel.For(0, Height, y =>
            {
                for (var x = 0; x < Width; x++)
                {
                    float sum = 0;
                    for (var k = 0; k < across.Length; k++) sum += across[k] * Values[y * Width + Mirror(x + k - across.Length / 2, Width)];
                    a.Values[y * Width + x] = sum;
                }
            });
        if (down.Length == 1) return a;
        var b = new SheetPlane(Width, Height);
        Parallel.For(0, Height, y =>
        {
            var to = b.Values.AsSpan(y * Width, Width);
            for (var k = 0; k < down.Length; k++)
            {
                var from = a.Values.AsSpan(Mirror(y + k - down.Length / 2, Height) * Width, Width);
                for (var x = 0; x < Width; x++) to[x] += down[k] * from[x];
            }
        });
        return b;
    }

    private static int Mirror(int i, int n)
    {
        if (n == 1) return 0;
        while (i < 0 || i >= n) i = i < 0 ? -i : 2 * n - 2 - i;
        return i;
    }

    public static float[] Even(int n) => Enumerable.Repeat(1f / n, n).ToArray();

    public static float[] Bell(double sigma)
    {
        var n = (int)Math.Round(sigma * 6 + 1) | 1;
        var k = Enumerable.Range(0, n).Select(i => Math.Exp(-(i - n / 2) * (i - n / 2) / (2 * sigma * sigma))).ToArray();
        var sum = k.Sum();
        return k.Select(v => (float)(v / sum)).ToArray();
    }

    /// <summary>Paper to 0 and ink to 1, whatever the light: divided by the brightness of the paper nearby.</summary>
    public SheetPlane Ink()
    {
        var paper = Resize(Math.Max(1, Width / 8), Math.Max(1, Height / 8)).Extreme(5, 5, true).Smooth(Even(7), Even(7)).Resize(Width, Height);
        var ink = new SheetPlane(Width, Height);
        for (var i = 0; i < ink.Values.Length; i++) ink.Values[i] = Math.Clamp(1 - Values[i] / Math.Max(paper.Values[i], 8), 0, 1);
        var some = new float[((Height + 1) / 2) * ((Width + 1) / 2)];
        var n = 0;
        for (var y = 0; y < Height; y += 2) for (var x = 0; x < Width; x += 2) some[n++] = ink[y, x];
        var dark = Math.Max(.12f, some.Length == 0 ? 1 : Quantile(some, .985));
        for (var i = 0; i < ink.Values.Length; i++) ink.Values[i] = Math.Min(1, ink.Values[i] / dark);
        return ink;
    }
}
