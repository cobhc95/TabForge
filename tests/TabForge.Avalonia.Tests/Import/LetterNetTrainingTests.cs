using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;
using TabForge.Services.Import;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: the trained tablature-letter network's trainer and its check. Synthetic sheets of old tablature are drawn from TabForge's own open
//   fonts (Inter, JetBrains Mono): the letters a-p (no j) in their plain shapes and the period-like ones the fonts hold (insular-looking d as
//   eth or partial, h-barred b, long s for f, open e, Greek alpha and iota), upright, slanted like italic, sheared and (for handwriting)
//   elastically warped, on four to six lines, either struck through by their line (Spanish) or resting on it (French), with chords, dots,
//   digits, other letters and halves of letters as "not a letter"; then shrunk, blurred, speckled and saved as JPEG like the digit sheets
//   (DigitNetTrainingTests' drawing and degrading), and found by the real reader (RasterPageReader.Measure, RasterLetterTab.Glyphs).
//   TABFORGE_TRAIN_LETTER_NET (an output file) trains with the fixed seed and writes the weights as text lines for LetterNetWeights.
// Does not own: the network (DigitNet), the letter reading (RasterLetterTab) or the digit trainer (DigitNetTrainingTests).
// Tests: LetterNetTrainingTests (this file).
public sealed class LetterNetTrainingTests
{
    private readonly ITestOutputHelper _output;

    public LetterNetTrainingTests(ITestOutputHelper output) => _output = output;

    private const int Seed = 1626;
    /// <summary>The drawing's mark for half a letter (not a letter once drawn).</summary>
    private const char Half = '~';
    private const string NotLetter = "qrstuvwxyzQRSTUVWXYZ123456789*+#%&?/";

    /// <summary>The shapes each letter class is drawn in (those a font lacks are left out for it).</summary>
    private static readonly Dictionary<char, string[]> Shapes = new()
    {
        ['a'] = new[] { "a", "a", "ɑ", "α" }, ['b'] = new[] { "b", "b", "ħ", "ƀ", "ɓ" }, ['c'] = new[] { "c", "c", "ϲ" },
        ['d'] = new[] { "d", "ð", "∂", "δ", Insular, Insular }, ['e'] = new[] { "e", "e", "ɛ", "ε" }, ['f'] = new[] { "f", "f", "ſ", "ƒ" },
        ['g'] = new[] { "g", "ɡ" }, ['h'] = new[] { "h", "h", "ɦ" }, ['i'] = new[] { "i", "ı", "ι" }, ['k'] = new[] { "k", "ĸ" },
        ['l'] = new[] { "l", "ł" }, ['m'] = new[] { "m" }, ['n'] = new[] { "n" }, ['o'] = new[] { "o" }, ['p'] = new[] { "p" },
    };

    /// <summary>The French printers' d: a c turned over with a stroke along its top to the left (drawn, as no font here holds it).</summary>
    private const string Insular = "~d";

    private sealed record Placed(char Class, double Left, double Top, double Right, double Bottom);

    /// <summary>One synthetic sheet of letter tablature and where every glyph was put (sheet pixels).</summary>
    private static (GreyImage Image, List<Placed> Glyphs) Sheet(Random r, SKTypeface[] faces, bool hand)
    {
        var xHeight = r.NextDouble() < 0.5 ? 5 + r.Next(8) : 13 + r.Next(16);
        var k = xHeight <= 12 ? 4 : 2;
        double sp = xHeight / (0.42 + 0.2 * r.NextDouble()), step = 1.6 * sp;
        var lines = 4 + r.Next(3);
        var struck = r.NextDouble() < 0.4;
        const int columns = 20;
        int w = (int)((4 * sp + columns * step) * k), h = (int)((lines + 5) * sp * k);
        var big = new byte[w * h];
        Array.Fill(big, (byte)255);
        double top = 3 * sp * k, left = 1.5 * sp * k, right = w - 1.5 * sp * k;
        var thickness = Math.Max(1, (int)Math.Round(0.07 * sp * k * (0.6 + 0.8 * r.NextDouble())));
        var lineGrey = (byte)r.Next(0, 150);
        for (var s = 0; s < lines; s++)
        {
            var y0 = (int)(top + s * sp * k - thickness / 2.0);
            for (var y = y0; y < y0 + thickness; y++)
                for (var x = (int)left; x < (int)right; x++) big[y * w + x] = lineGrey;
        }
        foreach (var bx in new[] { left, right - thickness })
            for (var y = (int)(top - thickness / 2.0); y < (int)(top + (lines - 1) * sp * k + thickness / 2.0); y++)
                for (var x = (int)bx; x < (int)bx + thickness; x++) big[y * w + x] = lineGrey;
        var face = faces[r.Next(faces.Length)];
        var italic = r.NextDouble() < 0.4;
        var bold = r.NextDouble() < 0.3;   // the heavy, ink-filled type of an old print
        var ink = (byte)r.Next(0, 70);
        var placed = new List<Placed>();
        var size = (float)(xHeight * k / 0.55);
        var side = (int)(size * 2.4);
        using var font = new SKFont(face, size);
        for (var col = 0; col < columns; col++)
            for (var s = 0; s < lines; s++)
            {
                if (r.NextDouble() < 0.6) continue;
                var x = left + (2.5 * sp + col * step) * k;
                var lineY = top + s * sp * k;
                var roll = r.NextDouble();
                char cls;
                string text;
                if (roll < 0.8)
                {
                    cls = DigitNet.LetterClasses[r.Next(DigitNet.LetterClasses.Length - 1)];
                    var forms = Shapes[cls].Where(f => f == Insular || font.ContainsGlyphs(f)).ToArray();
                    text = forms[r.Next(forms.Length)];
                }
                else if (roll < 0.95) { cls = DigitNet.Reject; text = NotLetter[r.Next(NotLetter.Length)].ToString(); }
                else { cls = Half; text = DigitNet.LetterClasses[r.Next(15)].ToString(); }
                var g = DigitNetTrainingTests.Warp(text == Insular ? InsularD(face, size, side, r) : DigitNetTrainingTests.Draw(face, text, size, side),
                    side, xHeight * k, r, hand);
                if (italic) g = Slanted(g, side, 0.2 + 0.1 * r.NextDouble());
                if (bold) g = DigitNetTrainingTests.Filter(g, side, Math.Max(1, (int)Math.Round(0.08 * xHeight * k)), true);
                if (cls == Half)
                {
                    var vertical = r.NextDouble() < 0.5;
                    for (var i = 0; i < g.Length; i++)
                        if (vertical ? i % side > side / 2 : i / side > side / 2) g[i] = 255;
                    cls = DigitNet.Reject;
                }
                int gl = side, gt = side, gr = -1, gb = -1;
                for (var i = 0; i < g.Length; i++)
                    if (g[i] < 128) { gl = Math.Min(gl, i % side); gr = Math.Max(gr, i % side); gt = Math.Min(gt, i / side); gb = Math.Max(gb, i / side); }
                if (gr < 0) continue;
                // Draw puts the baseline at side / 2 + 0.36 size; a struck letter's x-height is centred on its line, a resting one stands on it.
                var baseline = side / 2.0 + 0.36 * size;
                var target = struck ? lineY + xHeight * k / 2.0 : lineY - thickness / 2.0 - r.NextDouble() * 0.06 * sp * k;
                var ox = (int)(x - (gl + gr) / 2.0);
                var oy = (int)(target - baseline);
                for (var gy = 0; gy < side; gy++)
                    for (var gx = 0; gx < side; gx++)
                    {
                        int px = ox + gx, py = oy + gy;
                        if (px < 0 || py < 0 || px >= w || py >= h) continue;
                        var v = (byte)(ink + (255 - ink) * g[gy * side + gx] / 255);
                        big[py * w + px] = Math.Min(big[py * w + px], v);
                    }
                placed.Add(new Placed(cls, (ox + gl) / (double)k, (oy + gt) / (double)k, (ox + gr) / (double)k, (oy + gb) / (double)k));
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
        return (DigitNetTrainingTests.Degrade(new GreyImage(sw, sh, small), r), placed);
    }

    /// <summary>A c turned over (its bowl opening left) with a stroke as thick as the c's along its top, reaching left past the bowl.</summary>
    private static byte[] InsularD(SKTypeface face, float size, int side, Random r)
    {
        var c = DigitNetTrainingTests.Draw(face, "c", size, side);
        var g = new byte[c.Length];
        int left = side, right = -1, top = side, stroke = 0;
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var v = g[y * side + x] = c[y * side + side - 1 - x];
                if (v < 128) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); }
            }
        if (right < 0) return g;
        for (var y = top; y < side && g[y * side + (left + right) / 2] < 128; y++) stroke++;
        var from = (int)(left - (0.1 + 0.3 * r.NextDouble()) * (right - left));
        for (var y = top; y < top + Math.Max(1, stroke); y++)
            for (var x = Math.Max(0, from); x <= right; x++) g[y * side + x] = 0;
        return g;
    }

    /// <summary>The glyph slanted to the right like italic (rows shifted by <paramref name="slant"/> of their height over the centre).</summary>
    private static byte[] Slanted(byte[] g, int side, double slant)
    {
        var output = new byte[g.Length];
        for (var y = 0; y < side; y++)
        {
            var shift = slant * (side / 2.0 - y);
            for (var x = 0; x < side; x++)
            {
                var sx = (int)Math.Round(x - shift);
                output[y * side + x] = sx < 0 || sx >= side ? (byte)255 : g[y * side + sx];
            }
        }
        return output;
    }

    /// <summary>The patches the letter reader finds on synthetic sheets, each labelled with the glyph drawn where it lies (none, or a piece: not a letter).</summary>
    private static List<(DigitFeatures Features, char Class)> Glyphs(int seed, int sheets, double handShare)
    {
        var r = new Random(seed);
        var seeds = Enumerable.Range(0, sheets).Select(_ => (Seed: r.Next(), Hand: r.NextDouble() < handShare)).ToArray();
        var faces = DigitNetTrainingTests.Fonts().Select(f => SKTypeface.FromFile(f)).ToArray();
        var found = new List<(DigitFeatures, char)>[sheets];
        try
        {
            Parallel.For(0, sheets, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, n =>
            {
                var (image, placed) = Sheet(new Random(seeds[n].Seed), faces, seeds[n].Hand);
                var context = new ImportContext(new ImportGuard(CancellationToken.None, TimeSpan.FromMinutes(1)));
                var page = RasterPageReader.Measure(image, context);
                var list = found[n] = new List<(DigitFeatures, char)>();
                foreach (var tab in page.Staves.Where(s => s.IsTab))
                {
                    var sp = tab.Spacing / page.Scale;
                    foreach (var (blob, features) in RasterLetterTab.Glyphs(page, tab))
                    {
                        double cx = blob.CentreX / page.Scale, cy = blob.CentreY / page.Scale, height = blob.Height / (double)page.Scale;
                        var at = placed.Where(p => cx >= p.Left - 0.15 * sp && cx <= p.Right + 0.15 * sp && cy >= p.Top - 0.15 * sp && cy <= p.Bottom + 0.15 * sp)
                            .OrderBy(p => Math.Abs((p.Left + p.Right) / 2 - cx)).FirstOrDefault();
                        list.Add((features, at is null || height < 0.6 * (at.Bottom - at.Top + 1) ? DigitNet.Reject : at.Class));
                    }
                }
            });
        }
        finally
        {
            foreach (var face in faces) face.Dispose();
        }
        return found.SelectMany(f => f).ToList();
    }

    /// <summary>Letters read right, letters read wrong but called sure, and non-letters called sure letters.</summary>
    private static (double Right, double SureWrong, double RejectsSure, int Letters) Score(DigitNet net, List<(DigitFeatures Features, char Class)> glyphs)
    {
        int right = 0, sureWrong = 0, letters = 0, rejects = 0, rejectsSure = 0;
        foreach (var (f, cls) in glyphs)
        {
            var p = net.Probabilities(f);
            var top = Array.IndexOf(p, p.Max());
            var read = net.Names[top];
            var sure = read != DigitNet.Reject && p[top] >= 0.9f;
            if (cls == DigitNet.Reject) { rejects++; if (sure) rejectsSure++; continue; }
            letters++;
            if (read == cls) right++;
            else if (sure) sureWrong++;
        }
        return (right / (double)Math.Max(1, letters), sureWrong / (double)Math.Max(1, letters), rejectsSure / (double)Math.Max(1, rejects), letters);
    }

    private static string Confusions(DigitNet net, List<(DigitFeatures Features, char Class)> glyphs) => string.Join(" ", glyphs
        .Select(g => (g.Class, Read: net.Names[Array.IndexOf(net.Probabilities(g.Features), net.Probabilities(g.Features).Max())]))
        .Where(g => g.Class != g.Read).GroupBy(g => $"{g.Class}>{g.Read}").OrderByDescending(g => g.Count()).Take(20).Select(g => $"{g.Key}:{g.Count()}"));

    /// <summary>Trains the letter network with the fixed seed and writes its weights as the text lines of LetterNetWeights (run by hand, see DigitNet).</summary>
    [Fact]
    public void TrainTheLetterNet()
    {
        var path = Environment.GetEnvironmentVariable("TABFORGE_TRAIN_LETTER_NET");
        if (string.IsNullOrEmpty(path)) return;
        var glyphs = Glyphs(Seed, 2000, 0.3);
        _output.WriteLine($"{glyphs.Count} glyphs: {string.Join(" ", glyphs.GroupBy(g => g.Class).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}");
        var data = glyphs.Select(g => (DigitNet.Input(g.Features), DigitNet.LetterClasses.IndexOf(g.Class))).ToList();
        var (w1, b1, w2, b2) = DigitNetTrainingTests.Train(data, new Random(Seed), 30, _output.WriteLine, DigitNet.LetterClasses);
        var lines = DigitNet.Encode(w1, b1, w2, b2).ToList();
        File.WriteAllLines(path, lines.Select((l, i) => $"        \"{l}\"{(i == lines.Count - 1 ? ");" : ",")}"));
        var net = DigitNet.Decode(string.Concat(lines), DigitNet.LetterClasses)!;
        var training = Score(net, glyphs);
        _output.WriteLine($"quantized net on its training glyphs: {training.Right:P1} right; {Convert.FromBase64String(string.Concat(lines)).Length} bytes");
        foreach (var (seed, hand, name) in new[] { (Seed + 1, 0.0, "held-out print"), (Seed + 2, 1.0, "held-out handwriting warp") })
        {
            var s = Score(net, Glyphs(seed, 60, hand));
            _output.WriteLine($"{name} ({s.Letters} letters): {s.Right:P1} right, {s.SureWrong:P1} wrong and sure, {s.RejectsSure:P1} non-letters sure");
            if (hand == 0) _output.WriteLine(Confusions(net, Glyphs(seed, 30, hand)));
        }
    }

    /// <summary>On held-out warped sheets (a seed the training never saw) the embedded letter network reads most letters right and calls few
    /// wrong readings, or non-letters, sure.</summary>
    [Fact]
    public void TheLetterNetReadsHeldOutWarpedLetters()
    {
        var net = DigitNet.LoadLetters();
        Assert.NotNull(net);
        var s = Score(net!, Glyphs(Seed + 3, 16, 0.5));
        _output.WriteLine($"{s.Letters} letters: {s.Right:P1} right, {s.SureWrong:P1} wrong and sure, {s.RejectsSure:P1} non-letters sure");
        Assert.True(s.Right >= 0.75, $"right {s.Right:P1}");
        Assert.True(s.SureWrong <= 0.03, $"wrong and sure {s.SureWrong:P1}");
    }
}
