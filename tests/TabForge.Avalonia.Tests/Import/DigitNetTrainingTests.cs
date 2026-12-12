using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;
using TabForge.Avalonia.Platform;
using TabForge.Services.Files;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the trained digit network's trainer and its checks. Synthetic tab sheets are drawn from TabForge's own open fonts (Inter, JetBrains
//   Mono): 0-9, X, ghost brackets and non-fret shapes (letters, signs, halves of digits) on six-line staves, each glyph turned up to 5 degrees,
//   sheared, thickened or thinned and (for handwriting) elastically warped, the sheet shrunk so digits are 4 to 32 pixels tall (some small
//   sheets made pure ink and paper, like a pixel font with its staff line through the digits), then blurred, speckled and saved as JPEG; the
//   real page reader (RasterPageReader.Measure, RasterGlyphs) finds the glyphs, so the network learns the features it will be given.
//   TABFORGE_TRAIN_DIGIT_NET (an output file) trains the 256-unit fret network with the fixed seed (about 6 minutes gathering glyphs and 16
//   training) and writes the weights as text lines for DigitNetWeights.Text; without it the held-out handwriting-warp check runs.
// Does not own: the network (DigitNet), the templates (PdfRasterTemplateTests) or whole pages (PdfPictureRobustnessTests).
// Tests: DigitNetTrainingTests (this file).
public sealed class DigitNetTrainingTests
{
    private readonly ITestOutputHelper _output;

    public DigitNetTrainingTests(ITestOutputHelper output) => _output = output;

    private const int Seed = 2026;
    private const string NotFret = "ACEFHKMNRTUVWYacdefhkmnrtuvwy#%&*@?+=";

    internal static IEnumerable<string> Fonts()
    {
        var assets = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Avalonia", "Assets", "Fonts");
        return new[] { "Inter-Regular.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf", "JetBrainsMono-Regular.ttf", "JetBrainsMono-Bold.ttf" }.Select(n => Path.Combine(assets, n));
    }

    /// <summary>A glyph drawn on a sheet: its class (<see cref="DigitNet.Reject"/> for a non-fret shape) and its ink box in sheet pixels.</summary>
    private sealed record Placed(char Class, double Left, double Top, double Right, double Bottom);

    /// <summary>One glyph's grey pixels (255 paper), drawn black at <paramref name="size"/> px on a square of side <paramref name="side"/>.</summary>
    internal static byte[] Draw(SKTypeface face, string text, float size, int side)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var font = new SKFont(face, size) { Edging = SKFontEdging.Antialias })
        using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawText(text, side / 2f - size * 0.3f, side / 2f + size * 0.36f, font, paint);   // centred later by its ink
        }
        var span = bitmap.GetPixelSpan();
        var grey = new byte[side * side];
        for (var i = 0; i < grey.Length; i++) grey[i] = span[i * 4];
        return grey;
    }

    internal static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    /// <summary>The glyph turned, sheared, stretched and warped (a 5 x 5 grid of random offsets, smoothly interpolated), then thickened or thinned.</summary>
    internal static byte[] Warp(byte[] g, int side, double height, Random r, bool hand)
    {
        var angle = (r.NextDouble() * 10 - 5) * Math.PI / 180;
        double shear = (r.NextDouble() - 0.5) * (hand ? 0.4 : 0.2), stretch = 0.85 + 0.3 * r.NextDouble(), amp = (hand ? 0.07 : 0.015) * height;
        var grid = new double[2, 5, 5];
        for (var a = 0; a < 2; a++)
            for (var i = 0; i < 5; i++)
                for (var j = 0; j < 5; j++) grid[a, i, j] = amp * Gauss(r);
        double cos = Math.Cos(angle), sin = Math.Sin(angle), c = side / 2.0;
        var output = new byte[g.Length];
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                double gx = x * 4.0 / (side - 1), gy = y * 4.0 / (side - 1);
                int i0 = Math.Min(3, (int)gx), j0 = Math.Min(3, (int)gy);
                double fx = gx - i0, fy = gy - j0;
                double Field(int a) => (grid[a, i0, j0] * (1 - fx) + grid[a, i0 + 1, j0] * fx) * (1 - fy) + (grid[a, i0, j0 + 1] * (1 - fx) + grid[a, i0 + 1, j0 + 1] * fx) * fy;
                double u = x - c + Field(0), v = y - c + Field(1);
                double ru = cos * u + sin * v, rv = -sin * u + cos * v;
                double sx = c + (ru - shear * rv) / stretch, sy = c + rv;
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                double tx = sx - x0, ty = sy - y0;
                double At(int px, int py) => px < 0 || py < 0 || px >= side || py >= side ? 255 : g[py * side + px];
                output[y * side + x] = (byte)Math.Round((At(x0, y0) * (1 - tx) + At(x0 + 1, y0) * tx) * (1 - ty) + (At(x0, y0 + 1) * (1 - tx) + At(x0 + 1, y0 + 1) * tx) * ty);
            }
        var roll = r.NextDouble();
        var radius = Math.Max(1, (int)Math.Round(height * 0.04));
        if (roll < 0.2) return Filter(output, side, radius, true);
        if (roll < 0.35) return Filter(output, side, radius, false);
        return output;
    }

    /// <summary>A square min (thicker ink) or max (thinner ink) filter.</summary>
    internal static byte[] Filter(byte[] g, int side, int radius, bool thicker)
    {
        var output = new byte[g.Length];
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var v = thicker ? 255 : 0;
                for (var dy = -radius; dy <= radius; dy++)
                    for (var dx = -radius; dx <= radius; dx++)
                    {
                        int px = Math.Clamp(x + dx, 0, side - 1), py = Math.Clamp(y + dy, 0, side - 1);
                        v = thicker ? Math.Min(v, g[py * side + px]) : Math.Max(v, g[py * side + px]);
                    }
                output[y * side + x] = (byte)v;
            }
        return output;
    }

    /// <summary>One synthetic tab sheet: six lines, glyphs on them, degraded; and where every glyph was put (in the sheet's pixels).</summary>
    private static (GreyImage Image, List<Placed> Glyphs) Sheet(Random r, SKTypeface[] faces, bool hand)
    {
        var height = r.NextDouble() < 0.55 ? 4 + r.Next(9) : 13 + r.Next(20);
        var k = height <= 12 ? 4 : 2;
        double sp = height / (0.55 + 0.15 * r.NextDouble()), step = 1.7 * sp;
        const int columns = 22;
        int w = (int)((4.5 * sp + columns * step) * k), h = (int)(10 * sp * k);
        var big = new byte[w * h];
        Array.Fill(big, (byte)255);
        double top = 2.5 * sp * k, left = 1.5 * sp * k, right = w - 1.5 * sp * k;
        var thickness = Math.Max(1, (int)Math.Round(Math.Max(1.0 / 1, 0.07 * sp) * k * (0.6 + 0.8 * r.NextDouble())));
        var lineGrey = (byte)r.Next(0, 170);
        for (var s = 0; s < 6; s++)
        {
            var y0 = (int)(top + s * sp * k - thickness / 2.0);
            for (var y = y0; y < y0 + thickness; y++)
                for (var x = (int)left; x < (int)right; x++) big[y * w + x] = lineGrey;
        }
        foreach (var bx in new[] { left, right - thickness })
            for (var y = (int)(top - thickness / 2.0); y < (int)(top + 5 * sp * k + thickness / 2.0); y++)
                for (var x = (int)bx; x < (int)bx + thickness; x++) big[y * w + x] = lineGrey;
        var gap = r.NextDouble() < 0.6;
        var face = faces[r.Next(faces.Length)];
        var placed = new List<Placed>();
        var ink = (byte)r.Next(0, 60);
        for (var s = 0; s < 6; s++)
            for (var col = 0; col < columns; col++)
            {
                if (r.NextDouble() < 0.45) continue;
                var x = left + (2.8 * sp + col * step) * k;
                var y = top + s * sp * k;
                var roll = r.NextDouble();
                var texts = new List<(string Text, char Class, double Dx, double Scale)>();
                if (roll < 0.62) texts.Add((r.Next(10).ToString(), ' ', 0, 1));
                else if (roll < 0.77) { var n = 10 + r.Next(15); texts.Add(((n / 10).ToString(), ' ', -0.33, 1)); texts.Add(((n % 10).ToString(), ' ', 0.33, 1)); }
                else if (roll < 0.82) texts.Add(("X", 'X', 0, 1));
                else if (roll < 0.87) { texts.Add(("(", '(', -0.65, 1.25)); texts.Add((r.Next(10).ToString(), ' ', 0, 1)); texts.Add((")", ')', 0.65, 1.25)); }
                else if (roll < 0.95) texts.Add((NotFret[r.Next(NotFret.Length)].ToString(), DigitNet.Reject, 0, 1));
                else texts.Add((r.Next(10).ToString(), 'h', 0, 1));   // half a digit: not a fret glyph
                foreach (var (text, cls, dx, scale) in texts)
                {
                    var size = (float)(height * k * scale / 0.72);
                    var side = (int)(size * 2.2);
                    var g = Warp(Draw(face, text, size, side), side, height * k, r, hand);
                    if (cls == 'h')
                    {
                        var vertical = r.NextDouble() < 0.5;
                        for (var i = 0; i < g.Length; i++)
                            if (vertical ? i % side > side / 2 : i / side > side / 2) g[i] = 255;
                    }
                    int gl = side, gt = side, gr = -1, gb = -1;
                    for (var i = 0; i < g.Length; i++)
                        if (g[i] < 128) { gl = Math.Min(gl, i % side); gr = Math.Max(gr, i % side); gt = Math.Min(gt, i / side); gb = Math.Max(gb, i / side); }
                    if (gr < 0) continue;
                    var ox = (int)(x + dx * height * k - (gl + gr) / 2.0);
                    var oy = (int)(y - (gt + gb) / 2.0);
                    if (gap)
                        for (var yy = oy + gt - k; yy <= oy + gb + k; yy++)
                            for (var xx = ox + gl - 2 * k; xx <= ox + gr + 2 * k; xx++)
                                if (yy >= 0 && yy < h && xx >= 0 && xx < w && Math.Abs(yy - y) <= thickness) big[yy * w + xx] = 255;
                    for (var gy = 0; gy < side; gy++)
                        for (var gx = 0; gx < side; gx++)
                        {
                            int px = ox + gx, py = oy + gy;
                            if (px < 0 || py < 0 || px >= w || py >= h) continue;
                            var v = (byte)(ink + (255 - ink) * g[gy * side + gx] / 255);
                            big[py * w + px] = Math.Min(big[py * w + px], v);
                        }
                    var label = cls == ' ' ? text[0] : cls == 'h' ? DigitNet.Reject : cls;
                    placed.Add(new Placed(label, (ox + gl) / (double)k, (oy + gt) / (double)k, (ox + gr) / (double)k, (oy + gb) / (double)k));
                }
            }
        int sw = w / k, sh = h / k;
        var small = new byte[sw * sh];
        for (var y = 0; y < sh; y++)
            for (var x = 0; x < sw; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < k; dy++)
                    for (var dx = 0; dx < k; dx++) sum += big[(y * k + dy) * w + x * k + dx];
                small[y * sw + x] = (byte)(sum / (k * k));
            }
        // A small picture drawn without smoothing (a pixel font, its staff line struck straight through the digits): ink or paper, nothing between.
        if (height <= 12 && r.NextDouble() < 0.3)
            for (var i = 0; i < small.Length; i++) small[i] = small[i] < (ink + 255) / 2 ? ink : (byte)255;
        return (Degrade(new GreyImage(sw, sh, small), r), placed);
    }

    /// <summary>A light blur (half the sheets), grain (half) and JPEG at quality 30 to 90 (a third), decoded by the app's decoder.</summary>
    internal static GreyImage Degrade(GreyImage image, Random r)
    {
        int w = image.Width, h = image.Height;
        var px = image.Pixels;
        if (r.NextDouble() < 0.5)
        {
            var sigma = 0.3 + 0.9 * r.NextDouble();
            var radius = (int)Math.Ceiling(2.5 * sigma);
            var kernel = Enumerable.Range(-radius, 2 * radius + 1).Select(i => Math.Exp(-i * i / (2 * sigma * sigma))).ToArray();
            var total = kernel.Sum();
            var pass = new double[px.Length];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    pass[y * w + x] = Enumerable.Range(-radius, 2 * radius + 1).Sum(i => kernel[i + radius] * px[y * w + Math.Clamp(x + i, 0, w - 1)]) / total;
            px = new byte[px.Length];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    px[y * w + x] = (byte)Math.Round(Enumerable.Range(-radius, 2 * radius + 1).Sum(i => kernel[i + radius] * pass[Math.Clamp(y + i, 0, h - 1) * w + x]) / total);
        }
        if (r.NextDouble() < 0.5)
        {
            var noise = 3 + 15 * r.NextDouble();
            px = px.Select(v => (byte)Math.Clamp(Math.Round(v + noise * Gauss(r)), 0, 255)).ToArray();
        }
        if (r.NextDouble() < 0.35)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Gray8, SKAlphaType.Opaque));
            System.Runtime.InteropServices.Marshal.Copy(px, 0, bitmap.GetPixels(), px.Length);
            using var encoded = SKImage.FromBitmap(bitmap).Encode(SKEncodedImageFormat.Jpeg, 30 + r.Next(61));
            return new SkiaPictureDecoder().Decode(encoded.ToArray(), InputLimits.MaxPdfImagePixels, PdfImageRef.MaxLongSide) ?? new GreyImage(w, h, px);
        }
        return new GreyImage(w, h, px);
    }

    /// <summary>The glyphs the page reader finds on synthetic sheets, each labelled with the glyph drawn where it lies (a piece of a glyph, or
    /// a patch where none was drawn, is not a fret glyph).</summary>
    private static List<(DigitFeatures Features, char Class)> Glyphs(int seed, int sheets, double handShare)
    {
        var r = new Random(seed);
        var faces = Fonts().Select(f => SKTypeface.FromFile(f)).ToArray();
        var found = new List<(DigitFeatures, char)>();
        try
        {
            for (var n = 0; n < sheets; n++)
            {
                var (image, placed) = Sheet(r, faces, r.NextDouble() < handShare);
                var context = new ImportContext(new ImportGuard(CancellationToken.None, TimeSpan.FromMinutes(1)));
                var page = RasterPageReader.Measure(image, context, denoise: null);
                foreach (var tab in page.Staves.Where(s => s.IsTab))
                {
                    var sp = tab.Spacing / page.Scale;
                    foreach (var d in RasterGlyphs.TabGlyphs(page, tab).Digits)
                    {
                        double cx = d.Blob.CentreX / page.Scale, cy = d.Blob.CentreY / page.Scale, height = d.Blob.Height / (double)page.Scale;
                        var at = placed.Where(p => cx >= p.Left - 0.15 * sp && cx <= p.Right + 0.15 * sp && cy >= p.Top - 0.15 * sp && cy <= p.Bottom + 0.15 * sp)
                            .OrderBy(p => Math.Abs((p.Left + p.Right) / 2 - cx)).FirstOrDefault();
                        var cls = at is null || height < 0.6 * (at.Bottom - at.Top + 1) ? DigitNet.Reject : at.Class;
                        found.Add((d.Features, cls));
                    }
                }
            }
        }
        finally
        {
            foreach (var face in faces) face.Dispose();
        }
        return found;
    }

    /// <summary>Fret glyphs read right, fret glyphs read wrong but called sure (what a review would miss), and non-fret patches called sure.</summary>
    private static (double Right, double SureWrong, double RejectsMissed, int Frets) Score(DigitClassifier classifier, List<(DigitFeatures Features, char Class)> glyphs)
    {
        int right = 0, sureWrong = 0, frets = 0, rejects = 0, missed = 0;
        foreach (var (f, cls) in glyphs)
        {
            var read = classifier.Classify(f);
            if (cls == DigitNet.Reject) { rejects++; if (DigitClassifier.IsSure(read)) missed++; continue; }
            frets++;
            if (read.Class == cls) right++;
            else if (DigitClassifier.IsSure(read)) sureWrong++;
        }
        return (right / (double)Math.Max(1, frets), sureWrong / (double)Math.Max(1, frets), missed / (double)Math.Max(1, rejects), frets);
    }

    internal static (float[] W1, float[] B1, float[] W2, float[] B2) Train(List<(float[] X, int Y)> data, Random r, int epochs, Action<string> log,
        string names = DigitNet.Classes, int hidden = DigitNet.Hidden)
    {
        const int inputs = DigitNet.Inputs;
        var outputs = names.Length;
        float[] Init(int n, int fanIn) => Enumerable.Range(0, n).Select(_ => (float)(Gauss(r) * Math.Sqrt(2.0 / fanIn))).ToArray();
        var parameters = new[] { Init(hidden * inputs, inputs), new float[hidden], Init(outputs * hidden, hidden), new float[outputs] };
        var m = parameters.Select(p => new float[p.Length]).ToArray();
        var v = parameters.Select(p => new float[p.Length]).ToArray();
        var grads = parameters.Select(p => new float[p.Length]).ToArray();
        var order = Enumerable.Range(0, data.Count).ToArray();
        var h = new float[hidden];
        var dh = new float[hidden];
        var t = 0;
        for (var epoch = 0; epoch < epochs; epoch++)
        {
            var rate = 0.002f * MathF.Pow(0.88f, epoch);
            for (var i = order.Length - 1; i > 0; i--) { var j = r.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
            double loss = 0;
            for (var start = 0; start < order.Length; start += 32)
            {
                foreach (var g in grads) Array.Clear(g);
                var batch = Math.Min(32, order.Length - start);
                for (var b = 0; b < batch; b++)
                {
                    var (x, y) = data[order[start + b]];
                    var p = new DigitNet(parameters[0], parameters[1], parameters[2], parameters[3], names).Forward(x, h);
                    loss -= Math.Log(Math.Max(1e-7, p[y]));
                    p[y] -= 1;
                    Array.Clear(dh);
                    for (var o = 0; o < outputs; o++)
                    {
                        grads[3][o] += p[o];
                        for (var j = 0; j < hidden; j++) { grads[2][o * hidden + j] += p[o] * h[j]; dh[j] += p[o] * parameters[2][o * hidden + j]; }
                    }
                    for (var j = 0; j < hidden; j++)
                    {
                        if (h[j] <= 0) continue;
                        grads[1][j] += dh[j];
                        for (var i = 0; i < inputs; i++) grads[0][j * inputs + i] += dh[j] * x[i];
                    }
                }
                t++;
                for (var l = 0; l < parameters.Length; l++)
                    for (var i = 0; i < parameters[l].Length; i++)
                    {
                        var g = grads[l][i] / batch + (l % 2 == 0 ? 1e-4f * parameters[l][i] : 0);
                        m[l][i] = 0.9f * m[l][i] + 0.1f * g;
                        v[l][i] = 0.999f * v[l][i] + 0.001f * g * g;
                        var mh = m[l][i] / (1 - MathF.Pow(0.9f, t));
                        var vh = v[l][i] / (1 - MathF.Pow(0.999f, t));
                        parameters[l][i] -= rate * mh / (MathF.Sqrt(vh) + 1e-8f);
                    }
            }
            log($"epoch {epoch + 1}: loss {loss / data.Count:0.000}");
        }
        return (parameters[0], parameters[1], parameters[2], parameters[3]);
    }

    /// <summary>Trains the network with the fixed seed and writes its weights as the text lines of DigitNetWeights (run by hand, see DigitNet).</summary>
    [Fact]
    public void TrainTheDigitNet()
    {
        var path = Environment.GetEnvironmentVariable("TABFORGE_TRAIN_DIGIT_NET");
        if (string.IsNullOrEmpty(path)) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var glyphs = Glyphs(Seed, 1300, 0.3);
        _output.WriteLine($"glyphs gathered in {watch.Elapsed.TotalSeconds:0} s");
        _output.WriteLine($"{glyphs.Count} glyphs: {string.Join(" ", glyphs.GroupBy(g => g.Class).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}");
        var data = glyphs.Select(g => (DigitNet.Input(g.Features), DigitNet.Classes.IndexOf(g.Class))).ToList();
        var (w1, b1, w2, b2) = Train(data, new Random(Seed), 30, _output.WriteLine, hidden: DigitNet.DigitHidden);
        _output.WriteLine($"trained in {watch.Elapsed.TotalSeconds:0} s");
        var lines = DigitNet.Encode(w1, b1, w2, b2).ToList();
        File.WriteAllLines(path, lines.Select((l, i) => $"        \"{l}\"{(i == lines.Count - 1 ? ");" : ",")}"));
        var net = DigitNet.Decode(string.Concat(lines))!;
        var right = glyphs.Count(g => DigitNet.Classes[Array.IndexOf(net.Probabilities(g.Features), net.Probabilities(g.Features).Max())] == g.Class);
        _output.WriteLine($"quantized net on its training glyphs: {right}/{glyphs.Count}; {lines.Count} lines, {string.Concat(lines).Length} characters");
        Report(Seed + 1, 0, "held-out print", net);
        Report(Seed + 2, 1, "held-out handwriting warp", net);
    }

    private void Report(int seed, double hand, string name, DigitNet net)
    {
        var glyphs = Glyphs(seed, hand > 0 ? 40 : 60, hand);
        var templates = Score(DigitClassifier.Load().With(null), glyphs);
        var both = Score(DigitClassifier.Load().With(net), glyphs);
        _output.WriteLine($"{name} ({templates.Frets} fret glyphs): templates {templates.Right:P1} right, {templates.SureWrong:P1} wrong and sure, "
            + $"{templates.RejectsMissed:P1} non-frets sure; with the net {both.Right:P1} right, {both.SureWrong:P1} wrong and sure, {both.RejectsMissed:P1} non-frets sure");
    }

    /// <summary>On held-out handwriting-warped sheets (a seed the training never saw) the net with the templates reads more fret glyphs right
    /// than the templates alone, and calls fewer wrong readings sure.</summary>
    [Fact]
    public void TheNetReadsWarpedHandwritingBetterThanTheTemplatesAlone()
    {
        Assert.NotNull(DigitNet.Load());
        var glyphs = Glyphs(Seed + 2, 12, 1);
        var templates = Score(DigitClassifier.Load().With(null), glyphs);
        var both = Score(DigitClassifier.Load(), glyphs);
        _output.WriteLine($"{templates.Frets} fret glyphs: templates {templates.Right:P1} right ({templates.SureWrong:P1} wrong and sure), "
            + $"with the net {both.Right:P1} ({both.SureWrong:P1} wrong and sure)");
        Assert.True(both.Right > templates.Right, $"right: net {both.Right:P1}, templates {templates.Right:P1}");
        Assert.True(both.SureWrong <= templates.SureWrong, $"wrong and sure: net {both.SureWrong:P1}, templates {templates.SureWrong:P1}");
    }
}
