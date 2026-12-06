using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;
using TabForge.Services.Import;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: the trained note-head network's trainer and its check. Synthetic staff strips are drawn with the head shapes TabForge's notation uses
//   (a filled oval tilted up, a hollow oval, a wider whole-note ring, an x, a slash), on a stem or not, as chords, on ledger lines, beside
//   things that are no head (stems alone, beam pieces, sharps, flats, naturals, letters and digits of TabForge's own open fonts, dots, ties,
//   bar lines and bare line pieces); each head drawn a little bigger or smaller, rounder or flatter and turned its own way, the whole strip
//   bent and rippled like a hand's staff, then faded, blurred or speckled. Patches are cut where heads were drawn (a little off their
//   centre, as the reader's candidates are) and where none was (on the other shapes, beside heads, on bare staff). TABFORGE_TRAIN_HEAD_NET (an
//   output file) trains with the fixed seed and writes the weights as text lines for HeadNetWeights; without it the held-out check runs.
// Does not own: the network (HeadNet) or where the reader uses it (RasterRhythm); whole pages (PdfHandwritingTests).
// Tests: HeadNetTrainingTests (this file).
public sealed class HeadNetTrainingTests
{
    private readonly ITestOutputHelper _output;

    public HeadNetTrainingTests(ITestOutputHelper output) => _output = output;

    private const int Seed = 2026;
    private const string Letters = "ACEFHKMNRTUVWYacdefhkmnrtuvwy0123456789pf#%&*?+=";

    private enum Kind { Filled, Hollow, Whole, Cross, Slash, Stem, Beam, Sharp, Flat, Natural, Letter, Dot, Tie, BarLine, Bare }

    private static int ClassOf(Kind kind) => kind switch
    {
        Kind.Filled or Kind.Cross or Kind.Slash => HeadNet.Filled,
        Kind.Hollow or Kind.Whole => HeadNet.Hollow,
        _ => HeadNet.None,
    };

    private static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

    private static SKTypeface[] Faces()
    {
        var assets = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Avalonia", "Assets", "Fonts");
        return new[] { "Inter-Regular.ttf", "Inter-Bold.ttf", "JetBrainsMono-Regular.ttf" }.Select(n => SKTypeface.FromFile(Path.Combine(assets, n))).ToArray();
    }

    /// <summary>One strip: a five-line staff with a column of shapes every two spacings or so; where each shape's centre was drawn and its class.</summary>
    private static (byte[] Pixels, int W, int H, double Sp, List<(double X, double Y, int Class, bool Head)> Marks) Strip(Random r, SKTypeface[] faces)
    {
        var sp = 7 + r.NextDouble() * 15;
        int w = (int)(34 * sp), h = (int)(14 * sp);
        double bottom = 9 * sp, line = Math.Max(1, sp * (0.08 + 0.06 * r.NextDouble()));
        var marks = new List<(double X, double Y, int Class, bool Head)>();
        using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true, StrokeCap = SKStrokeCap.Butt })
        {
            canvas.Clear(SKColors.White);
            var shade = (byte)r.Next(0, 90);
            ink.Color = new SKColor(shade, shade, shade);
            void Stroke(float width) { ink.Style = SKPaintStyle.Stroke; ink.StrokeWidth = width; }
            void Fill() => ink.Style = SKPaintStyle.Fill;
            Stroke((float)line);
            for (var k = 0; k < 5; k++) canvas.DrawLine((float)sp, (float)(bottom - 2 * k * sp), (float)(w - sp), (float)(bottom - 2 * k * sp), ink);
            for (var x = 2.5 * sp; x < w - 2.5 * sp; x += sp * (1.8 + 0.8 * r.NextDouble()))
            {
                var kind = (Kind)r.Next(Enum.GetValues<Kind>().Length);
                if (r.NextDouble() < 0.35) kind = Kind.Filled;   // heads are the commonest shape on a page
                var step = r.Next(-5, 14);
                var y = bottom - step * sp / 2;
                var cx = x;
                // Ledger lines for a head beyond the staff.
                if (ClassOf(kind) != HeadNet.None || kind == Kind.Bare)
                {
                    Stroke((float)line);
                    for (var s = 10; s <= step; s += 2) canvas.DrawLine((float)(cx - sp), (float)(bottom - s * sp / 2), (float)(cx + sp), (float)(bottom - s * sp / 2), ink);
                    for (var s = -2; s >= step; s -= 2) canvas.DrawLine((float)(cx - sp), (float)(bottom - s * sp / 2), (float)(cx + sp), (float)(bottom - s * sp / 2), ink);
                }
                var up = step < 4;
                double rx = 0.62 * sp * (0.8 + 0.45 * r.NextDouble()), ry = 0.45 * sp * (0.8 + 0.4 * r.NextDouble());
                var turn = (float)(-20 + 18 * Gauss(r) / 2);
                var chord = ClassOf(kind) != HeadNet.None && r.NextDouble() < 0.25 ? (r.Next(2) == 0 ? 2 : 3) : 0;
                var stem = kind is Kind.Filled or Kind.Hollow or Kind.Cross or Kind.Slash && r.NextDouble() < 0.85;
                var stemX = up ? cx + rx * 0.92 : cx - rx * 0.92;
                void Head(double hy)
                {
                    switch (kind)
                    {
                        case Kind.Filled:
                        case Kind.Hollow:
                            canvas.Save();
                            canvas.RotateDegrees(turn, (float)cx, (float)hy);
                            if (kind == Kind.Filled) Fill(); else Stroke((float)(sp * (0.12 + 0.1 * r.NextDouble())));
                            canvas.DrawOval((float)cx, (float)hy, (float)(kind == Kind.Filled ? rx : rx * 0.92), (float)(kind == Kind.Filled ? ry : ry * 0.88), ink);
                            canvas.Restore();
                            break;
                        case Kind.Whole:
                            Stroke((float)(sp * (0.15 + 0.12 * r.NextDouble())));
                            canvas.DrawOval((float)cx, (float)hy, (float)(rx * 1.15), (float)(ry * 0.95), ink);
                            break;
                        case Kind.Cross:
                            Stroke((float)(sp * (0.12 + 0.08 * r.NextDouble())));
                            canvas.DrawLine((float)(cx - rx * 0.85), (float)(hy - ry), (float)(cx + rx * 0.85), (float)(hy + ry), ink);
                            canvas.DrawLine((float)(cx - rx * 0.85), (float)(hy + ry), (float)(cx + rx * 0.85), (float)(hy - ry), ink);
                            break;
                        case Kind.Slash:
                            Fill();
                            using (var path = new SKPath())
                            {
                                path.MoveTo((float)(cx - rx), (float)(hy + sp * 0.5));
                                path.LineTo((float)(cx - rx + 0.45 * sp), (float)(hy + sp * 0.5));
                                path.LineTo((float)(cx + rx), (float)(hy - sp * 0.5));
                                path.LineTo((float)(cx + rx - 0.45 * sp), (float)(hy - sp * 0.5));
                                path.Close();
                                canvas.DrawPath(path, ink);
                            }
                            break;
                    }
                    marks.Add((cx, hy, ClassOf(kind), true));
                }
                switch (kind)
                {
                    case Kind.Filled or Kind.Hollow or Kind.Whole or Kind.Cross or Kind.Slash:
                        Head(y);
                        if (chord > 0) Head(y - chord * sp / 2);
                        if (stem)
                        {
                            Stroke((float)(sp * (0.09 + 0.06 * r.NextDouble())));
                            var far = up ? Math.Min(y, y - chord * sp / 2) - 3.4 * sp : y + 3.4 * sp;
                            canvas.DrawLine((float)stemX, (float)(up ? y : y - chord * sp / 2), (float)(stemX + Gauss(r) * 0.1 * sp), (float)far, ink);
                        }
                        break;
                    case Kind.Stem:
                        Stroke((float)(sp * (0.09 + 0.06 * r.NextDouble())));
                        canvas.DrawLine((float)cx, (float)(y - 1.75 * sp), (float)cx, (float)(y + 1.75 * sp), ink);
                        marks.Add((cx, y, HeadNet.None, false));
                        break;
                    case Kind.Beam:
                        Fill();
                        using (var path = new SKPath())
                        {
                            var slope = Gauss(r) * 0.3 * sp;
                            var thick = sp * (0.4 + 0.15 * r.NextDouble());
                            path.MoveTo((float)(cx - 1.2 * sp), (float)(y - slope));
                            path.LineTo((float)(cx + 1.2 * sp), (float)(y + slope));
                            path.LineTo((float)(cx + 1.2 * sp), (float)(y + slope + thick));
                            path.LineTo((float)(cx - 1.2 * sp), (float)(y - slope + thick));
                            path.Close();
                            canvas.DrawPath(path, ink);
                            Stroke((float)(sp * 0.11));
                            canvas.DrawLine((float)(cx - 1.15 * sp), (float)(y - slope), (float)(cx - 1.15 * sp), (float)(y + 2.5 * sp), ink);
                        }
                        marks.Add((cx, y + 0.25 * sp, HeadNet.None, false));
                        break;
                    case Kind.Natural:
                        // Two uprights offset, joined by two thick slanted bars.
                        Stroke((float)(sp * 0.1));
                        canvas.DrawLine((float)(cx - 0.3 * sp), (float)(y - 1.4 * sp), (float)(cx - 0.3 * sp), (float)(y + 0.6 * sp), ink);
                        canvas.DrawLine((float)(cx + 0.3 * sp), (float)(y - 0.6 * sp), (float)(cx + 0.3 * sp), (float)(y + 1.4 * sp), ink);
                        Stroke((float)(sp * 0.3));
                        canvas.DrawLine((float)(cx - 0.3 * sp), (float)(y - 0.25 * sp), (float)(cx + 0.3 * sp), (float)(y - 0.45 * sp), ink);
                        canvas.DrawLine((float)(cx - 0.3 * sp), (float)(y + 0.45 * sp), (float)(cx + 0.3 * sp), (float)(y + 0.25 * sp), ink);
                        marks.Add((cx, y, HeadNet.None, false));
                        break;
                    case Kind.Sharp or Kind.Flat or Kind.Letter:
                        {
                            var text = kind switch { Kind.Sharp => "#", Kind.Flat => "b", _ => Letters[r.Next(Letters.Length)].ToString() };
                            var face = faces[r.Next(faces.Length)];
                            using var font = new SKFont(face, (float)(sp * (kind == Kind.Letter ? 1.4 + r.NextDouble() : 2.4 + 0.6 * r.NextDouble())));
                            Fill();
                            canvas.DrawText(text, (float)(cx - font.Size * 0.3), (float)(y + font.Size * 0.35), font, ink);
                            marks.Add((cx, y, HeadNet.None, false));
                            break;
                        }
                    case Kind.Dot:
                        Fill();
                        canvas.DrawCircle((float)cx, (float)y, (float)(sp * (0.15 + 0.1 * r.NextDouble())), ink);
                        marks.Add((cx, y, HeadNet.None, false));
                        break;
                    case Kind.Tie:
                        Stroke((float)(sp * 0.12));
                        using (var path = new SKPath())
                        {
                            path.MoveTo((float)(cx - 1.3 * sp), (float)y);
                            path.QuadTo((float)cx, (float)(y + (r.Next(2) == 0 ? 0.9 : -0.9) * sp), (float)(cx + 1.3 * sp), (float)y);
                            canvas.DrawPath(path, ink);
                        }
                        marks.Add((cx, y + 0.3 * sp, HeadNet.None, false));
                        break;
                    case Kind.BarLine:
                        Stroke((float)(sp * (0.1 + 0.25 * r.NextDouble())));
                        canvas.DrawLine((float)cx, (float)(bottom - 8 * sp), (float)cx, (float)bottom, ink);
                        marks.Add((cx, y, HeadNet.None, false));
                        break;
                    default:
                        marks.Add((cx, y, HeadNet.None, false));
                        break;
                }
            }
        }
        var span = bitmap.GetPixelSpan();
        var grey = new byte[w * h];
        for (var i = 0; i < grey.Length; i++) grey[i] = span[i * 4];
        return (grey, w, h, sp, marks);
    }

    /// <summary>The strip bent like a hand's staff (slow bows and slopes, a ripple along the lines, a little sideways sway), its marks moved with
    /// it; then faded, blurred or speckled.</summary>
    private static (GreyImage Image, List<(double X, double Y, int Class, bool Head)> Marks) Degrade(Random r, byte[] src, int w, int h, double sp,
        List<(double X, double Y, int Class, bool Head)> marks)
    {
        var waves = Enumerable.Range(0, 4).Select(k => (Amp: sp * (k < 2 ? 0.5 : 0.12) * r.NextDouble(), Length: sp * (k < 2 ? 15 + 30 * r.NextDouble() : 2.5 + 8 * r.NextDouble()),
            Phase: 2 * Math.PI * r.NextDouble(), Vertical: k != 3)).ToArray();
        var slope = 0.03 * Gauss(r) / 2;
        double Dy(double x, double y) => slope * (x - w / 2.0) + waves.Where(v => v.Vertical).Sum(v => v.Amp * Math.Sin(2 * Math.PI * (x + 0.3 * y) / v.Length + v.Phase));
        double Dx(double x, double y) => waves.Where(v => !v.Vertical).Sum(v => v.Amp * Math.Sin(2 * Math.PI * y / v.Length + v.Phase));
        var px = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                double sx = x + Dx(x, y), sy = y + Dy(x, y);
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                double tx = sx - x0, ty = sy - y0;
                double At(int a, int b) => a < 0 || b < 0 || a >= w || b >= h ? 255 : src[b * w + a];
                px[y * w + x] = (byte)Math.Round((At(x0, y0) * (1 - tx) + At(x0 + 1, y0) * tx) * (1 - ty) + (At(x0, y0 + 1) * (1 - tx) + At(x0 + 1, y0 + 1) * tx) * ty);
            }
        // A drawn point c lands where p + d(p) = c.
        var moved = marks.Select(m =>
        {
            double x = m.X, y = m.Y;
            for (var k = 0; k < 3; k++) (x, y) = (m.X - Dx(x, y), m.Y - Dy(x, y));
            return (x, y, m.Class, m.Head);
        }).ToList();
        if (r.NextDouble() < 0.3)
        {
            var strength = 0.3 + 0.5 * r.NextDouble();
            for (var i = 0; i < px.Length; i++) px[i] = (byte)Math.Round(255 - (255 - px[i]) * strength);
        }
        if (r.NextDouble() < 0.4)
        {
            var blurred = new byte[px.Length];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var sum = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++) sum += px[Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1)];
                    blurred[y * w + x] = (byte)(sum / 9);
                }
            px = blurred;
        }
        if (r.NextDouble() < 0.4)
        {
            var noise = 3 + 12 * r.NextDouble();
            for (var i = 0; i < px.Length; i++) px[i] = (byte)Math.Clamp(Math.Round(px[i] + noise * Gauss(r)), 0, 255);
        }
        return (new GreyImage(w, h, px), moved);
    }

    /// <summary>Labelled patches from <paramref name="strips"/> degraded strips: each head a little off its centre, each other shape, points
    /// beside heads (a head in the patch, but not at its centre) and points on bare staff.</summary>
    private static List<(float[] X, int Y)> Patches(int seed, int strips)
    {
        var r = new Random(seed);
        var faces = Faces();
        var data = new List<(float[], int)>();
        try
        {
            for (var n = 0; n < strips; n++)
            {
                var (src, w, h, sp, drawn) = Strip(r, faces);
                var (image, marks) = Degrade(r, src, w, h, sp, drawn);
                var page = RasterPage.Analyse(image, new ImportContext(new ImportGuard(CancellationToken.None, TimeSpan.FromMinutes(1))));
                foreach (var m in marks)
                {
                    if (m.Head)
                    {
                        for (var k = 0; k < 2; k++)
                            data.Add((HeadNet.Patch(page, m.X + 0.12 * sp * Gauss(r), m.Y + 0.1 * sp * Gauss(r), sp), m.Class));
                        // Beside the head: off by most of a head's width, or by more than a step up or down.
                        var side = r.Next(2) == 0;
                        double ox = side ? (r.Next(2) == 0 ? -1 : 1) * (1.0 + 0.4 * r.NextDouble()) * sp : 0.15 * sp * Gauss(r);
                        double oy = side ? 0.15 * sp * Gauss(r) : (r.Next(2) == 0 ? -1 : 1) * (0.85 + 0.4 * r.NextDouble()) * sp;
                        if (!marks.Any(o => o.Head && Math.Abs(o.X - (m.X + ox)) < 0.5 * sp && Math.Abs(o.Y - (m.Y + oy)) < 0.45 * sp))
                            data.Add((HeadNet.Patch(page, m.X + ox, m.Y + oy, sp), HeadNet.None));
                    }
                    else data.Add((HeadNet.Patch(page, m.X + 0.12 * sp * Gauss(r), m.Y + 0.1 * sp * Gauss(r), sp), HeadNet.None));
                }
            }
        }
        finally
        {
            foreach (var face in faces) face.Dispose();
        }
        return data;
    }

    private static (float[] W1, float[] B1, float[] W2, float[] B2) Train(List<(float[] X, int Y)> data, Random r, int epochs, Action<string> log)
    {
        const int inputs = HeadNet.Inputs, hidden = HeadNet.Hidden, outputs = HeadNet.Outputs;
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
            var rate = 0.002f * MathF.Pow(0.9f, epoch);
            for (var i = order.Length - 1; i > 0; i--) { var j = r.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
            double loss = 0;
            var net = new HeadNet(parameters[0], parameters[1], parameters[2], parameters[3]);
            for (var start = 0; start < order.Length; start += 32)
            {
                foreach (var g in grads) Array.Clear(g);
                var batch = Math.Min(32, order.Length - start);
                for (var b = 0; b < batch; b++)
                {
                    var (x, y) = data[order[start + b]];
                    var p = net.Forward(x, h);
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

    /// <summary>Heads called a head of their kind with at least <paramref name="sure"/> probability, and non-head patches called a filled head that sure.</summary>
    private static (double Heads, double FalseFilled, int Count) Score(HeadNet net, List<(float[] X, int Y)> data, float sure)
    {
        int heads = 0, right = 0, others = 0, wrong = 0;
        foreach (var (x, y) in data)
        {
            var p = net.Probabilities(x);
            if (y == HeadNet.None) { others++; if (p[HeadNet.Filled] >= sure) wrong++; continue; }
            heads++;
            if (p[y] >= sure) right++;
        }
        return (right / (double)Math.Max(1, heads), wrong / (double)Math.Max(1, others), data.Count);
    }

    /// <summary>Trains the network with the fixed seed and writes its weights as the text lines of HeadNetWeights (run by hand, see HeadNet).</summary>
    [Fact]
    public void TrainTheHeadNet()
    {
        var path = Environment.GetEnvironmentVariable("TABFORGE_TRAIN_HEAD_NET");
        if (string.IsNullOrEmpty(path)) return;
        var data = Patches(Seed, 900);
        _output.WriteLine($"{data.Count} patches: {string.Join(" ", data.GroupBy(d => d.Y).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}");
        var (w1, b1, w2, b2) = Train(data, new Random(Seed), 25, _output.WriteLine);
        var lines = HeadNet.Encode(w1, b1, w2, b2).ToList();
        File.WriteAllLines(path, lines.Select((l, i) => $"        \"{l}\"{(i == lines.Count - 1 ? ");" : ",")}"));
        var net = HeadNet.Decode(string.Concat(lines))!;
        var train = Score(net, data, 0.5f);
        var held = Score(net, Patches(Seed + 1, 120), 0.5f);
        _output.WriteLine($"quantized net: training heads {train.Heads:P1} right, non-heads called filled {train.FalseFilled:P1}; held-out heads {held.Heads:P1}, "
            + $"non-heads called filled {held.FalseFilled:P1}; {lines.Count} lines, {string.Concat(lines).Length} characters");
    }

    /// <summary>On held-out warped strips (a seed the training never saw) the embedded net calls most heads a head of their kind and few other
    /// shapes a filled head.</summary>
    [Fact]
    public void TheNetTellsWarpedHeadsFromOtherShapes()
    {
        var net = HeadNet.Load();
        Assert.NotNull(net);
        var held = Score(net!, Patches(Seed + 1, 40), 0.5f);
        _output.WriteLine($"{held.Count} patches: heads {held.Heads:P1} right, non-heads called filled {held.FalseFilled:P1}");
        Assert.True(held.Heads >= 0.85, $"heads right {held.Heads:P1}");
        Assert.True(held.FalseFilled <= 0.05, $"non-heads called filled {held.FalseFilled:P1}");
    }
}
