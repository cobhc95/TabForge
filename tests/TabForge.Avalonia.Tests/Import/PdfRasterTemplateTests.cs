using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkiaSharp;
using TabForge.Services.Import;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: the open-font templates of the PDF picture import: their generator (TABFORGE_WRITE_RASTER_DIGITS=1 renders 0-9, X and the ghost
//   brackets in the open fonts of the repo and of the machine into RasterDigits.bin, and the label letters, digits and signs in the
//   proportional ones into RasterLetters.bin) and the check that the Core carries them and reads its own renders back.
// Does not own: reading pictures (PdfRasterImportTests).
// Tests: PdfRasterTemplateTests (this file).
public sealed class PdfRasterTemplateTests
{
    private readonly ITestOutputHelper _output;

    public PdfRasterTemplateTests(ITestOutputHelper output) => _output = output;

    /// <summary>Open fonts only (SIL OFL): the repo's Inter and JetBrains Mono, and Cascadia and Source Sans when the machine has them.</summary>
    private static IEnumerable<string> FontFiles()
    {
        var assets = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Avalonia", "Assets", "Fonts");
        foreach (var name in new[] { "Inter-Regular.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf", "JetBrainsMono-Regular.ttf", "JetBrainsMono-Bold.ttf" })
            yield return Path.Combine(assets, name);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        foreach (var name in new[] { "CascadiaMono.ttf", "CascadiaCode.ttf", "SourceSansPro-Regular.otf", "SourceSansPro-Semibold.otf", "SourceSansPro-Bold.otf" })
            if (!string.IsNullOrEmpty(windows) && File.Exists(Path.Combine(windows, name))) yield return Path.Combine(windows, name);
    }

    /// <summary>One glyph drawn black on white at <paramref name="size"/> px, cut to its ink like the reader cuts a page glyph.</summary>
    internal static DigitFeatures Render(SKTypeface typeface, char glyph, float size, float shift = 0) => Draw(typeface, glyph, size, shift).Features;

    /// <summary>A text glyph with its place on the line: top below the cap height and bottom below the baseline, in cap heights (an H's ink).</summary>
    internal static DigitFeatures RenderText(SKTypeface typeface, char glyph, float size)
    {
        var h = Draw(typeface, 'H', size, 0);
        var g = Draw(typeface, glyph, size, 0);
        float cap = h.Bottom - h.Top + 1;
        return g.Features.At((g.Top - h.Top) / cap, (g.Bottom - h.Bottom) / cap);
    }

    private static (DigitFeatures Features, int Top, int Bottom) Draw(SKTypeface typeface, char glyph, float size, float shift)
    {
        var side = (int)(size * 2);
        using var bitmap = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var font = new SKFont(typeface, size) { Edging = SKFontEdging.Antialias })
        using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawText(glyph.ToString(), size / 3 + shift, size * 1.4f, font, paint);
        }
        var ink = new float[side * side];
        int left = side, right = -1, top = side, bottom = -1;
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var c = bitmap.GetPixel(x, y);
                var v = ink[y * side + x] = (255 - PdfImageRef.Grey(c.Red, c.Green, c.Blue)) / 255f;
                if (v <= 0.25f) continue;
                left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        Assert.True(right >= left, $"'{glyph}' drew nothing in {typeface.FamilyName}");
        int w = right - left + 1, h = bottom - top + 1;
        var cut = new float[w * h];
        for (var y = 0; y < h; y++) Array.Copy(ink, (top + y) * side + left, cut, y * w, w);
        return (DigitFeatures.From(cut, w, h), top, bottom);
    }

    [Fact]
    public void WriteTheOpenFontTemplates()
    {
        if (Environment.GetEnvironmentVariable("TABFORGE_WRITE_RASTER_DIGITS") != "1") return;   // a generator, run by hand when the fonts change
        var templates = new List<(char, DigitFeatures)>();
        foreach (var file in FontFiles())
        {
            using var typeface = SKTypeface.FromFile(file);
            Assert.NotNull(typeface);
            foreach (var size in new[] { 20f, 28f })
                foreach (var glyph in DigitClassifier.Classes) templates.Add((glyph, Render(typeface, glyph, size)));
        }
        var path = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Core", "Services", "Import", "Pdf", "Raster", "RasterDigits.bin");
        using (var stream = File.Create(path)) DigitClassifier.Write(stream, templates);
        _output.WriteLine($"{templates.Count} templates from {FontFiles().Count()} fonts, {new FileInfo(path).Length:N0} bytes: {path}");
    }

    /// <summary>The label-text templates: the regular and bold weights of the proportional open fonts (labels are set in the UI font, never in a
    /// monospaced one; a semibold adds little between the two), at 4-bit grey.</summary>
    [Fact]
    public void WriteTheOpenFontTextTemplates()
    {
        if (Environment.GetEnvironmentVariable("TABFORGE_WRITE_RASTER_DIGITS") != "1") return;
        var templates = new List<(char, DigitFeatures)>();
        foreach (var file in FontFiles().Where(f => !Path.GetFileName(f).Contains("Mono", StringComparison.Ordinal) && !Path.GetFileName(f).Contains("Code", StringComparison.Ordinal)
            && !Path.GetFileName(f).Contains("semibold", StringComparison.OrdinalIgnoreCase)))
        {
            using var typeface = SKTypeface.FromFile(file);
            foreach (var glyph in DigitClassifier.TextClasses) templates.Add((glyph, RenderText(typeface, glyph, 28)));
        }
        var path = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Core", "Services", "Import", "Pdf", "Raster", "RasterLetters.bin");
        using (var stream = File.Create(path)) DigitClassifier.Write(stream, templates);
        _output.WriteLine($"{templates.Count} text templates, {new FileInfo(path).Length:N0} bytes: {path}");
    }

    [Fact]
    public void TheCoreCarriesTheTextTemplatesAndReadsALabelBack()
    {
        var classifier = DigitClassifier.LoadText();
        Assert.True(classifier.TemplateCount >= DigitClassifier.TextClasses.Length * 4, "text templates: " + classifier.TemplateCount);
        var inter = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Avalonia", "Assets", "Fonts", "Inter-Regular.ttf");
        using var typeface = SKTypeface.FromFile(inter);
        // An l and a capital I are one bar in Inter: either reading is right (RasterTuning compares names loosely).
        var wrong = "ABCDEFG#bdstandropwhlTuning".Where(c => classifier.Classify(RenderText(typeface, c, 21)).Class is var r && r != c && !(c == 'l' && r == 'I'))
            .ToList();
        Assert.True(wrong.Count == 0, "misread: " + string.Concat(wrong));
    }

    [Fact]
    public void TheCoreCarriesTheTemplatesAndReadsAnOpenFontBack()
    {
        var classifier = DigitClassifier.Load();
        Assert.True(classifier.TemplateCount >= DigitClassifier.Classes.Length * 10, "templates: " + classifier.TemplateCount);
        var inter = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Avalonia", "Assets", "Fonts", "Inter-Regular.ttf");
        using var typeface = SKTypeface.FromFile(inter);
        foreach (var glyph in "0123456789")
        {
            var read = classifier.Classify(Render(typeface, glyph, 24, 0.4f));
            Assert.True(read.Class == glyph, $"'{glyph}' read as '{read.Class}' (score {read.Score:0.00}, margin {read.Margin:0.00})");
        }
    }
}
