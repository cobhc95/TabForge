using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;
using TabForge.Avalonia.Platform;
using TabForge.Services.Import;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: pictures of typed text tab ("e|---0---3---|" in a fixed-width font, as forum posts and screenshots hold it): drawn here with
//   TabForge's own JetBrains Mono, read back by the picture import, every fret on its string; and a typed staff with nothing on it, which
//   is refused with the plain message for empty staves.
// Does not own: the dash joining (RasterDashes) or the digit reading (RasterGlyphs, DigitClassifier).
// Tests: PdfTextTabPictureTests (this file).
public sealed class PdfTextTabPictureTests
{
    private readonly ITestOutputHelper _output;

    public PdfTextTabPictureTests(ITestOutputHelper output) => _output = output;

    private static readonly string[] Tab =
    {
        "e|---0-------3-------5---|---0-------------------|",
        "B|---1-------0-------5---|-------3-------1-------|",
        "G|---0-------0-------5---|-----------2-------0---|",
        "D|---2-------0-------7---|---2-------------------|",
        "A|---3-------2-------7---|-----------------------|",
        "E|-----------3-------5---|---0-------------------|",
    };

    /// <summary>The lines drawn black on white in JetBrains Mono at <paramref name="size"/> pixels, as PNG bytes.</summary>
    private static byte[] Picture(string[] lines, float size)
    {
        var path = Path.Combine(TestRepo.CheckoutRoot(), "Source", "src", "TabForge.Avalonia", "Assets", "Fonts", "JetBrainsMono-Regular.ttf");
        using var face = SKTypeface.FromFile(path);
        using var font = new SKFont(face, size) { Edging = SKFontEdging.Antialias };
        var step = size * 1.25f;
        using var bitmap = new SKBitmap((int)(lines[0].Length * 0.65f * size + 2 * size), (int)(step * lines.Length + 2 * size));
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SKColors.White);
            for (var i = 0; i < lines.Length; i++) canvas.DrawText(lines[i], size, size + step * (i + 0.8f), font, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static PdfImportResult Read(byte[] png)
    {
        var context = new ImportContext(new ImportGuard(CancellationToken.None, TimeSpan.FromMinutes(1))) { Pictures = new SkiaPictureDecoder() };
        return PdfScoreImport.ReadPicture(png, "typed-tab.png", context);
    }

    /// <summary>The frets of each typed bar (string/fret, top string 0), from the text.</summary>
    private static List<List<string>> Expected()
    {
        var bars = new List<List<string>>();
        var columns = Tab[0].Select((c, i) => (c, i)).Where(p => p.c == '|').Select(p => p.i).ToList();
        for (var b = 0; b + 1 < columns.Count; b++)
            bars.Add(Tab.SelectMany((line, s) => Enumerable.Range(columns[b] + 1, columns[b + 1] - columns[b] - 1).Where(i => char.IsDigit(line[i]))
                .Select(i => $"{s}/{line[i]}")).OrderBy(x => x, StringComparer.Ordinal).ToList());
        return bars;
    }

    [Theory]
    [InlineData(16f)]
    [InlineData(24f)]
    public void TypedTabInAPictureReadsEveryFretOnItsString(float size)
    {
        var result = Read(Picture(Tab, size));
        var track = Assert.Single(result.Project.Tracks);
        var expected = Expected();
        // A beat the guessed rhythm holds past a beat's length goes on as tied cells, which are not frets of their own.
        var read = track.Measures.Select(m => m.Cells.SelectMany(c => c.Notes).Where(n => !n.Tied).Select(n => $"{n.StringIndex}/{n.Fret}")
            .OrderBy(s => s, StringComparer.Ordinal).ToList()).Where(f => f.Count > 0).ToList();
        _output.WriteLine(string.Join("\n", read.Select(r => string.Join(" ", r))));
        Assert.Equal(expected.Count, read.Count);
        for (var b = 0; b < expected.Count; b++) Assert.Equal(expected[b], read[b]);
    }

    [Fact]
    public void AnEmptyTypedStaffIsRefusedAsEmpty()
    {
        var empty = Tab.Select(l => new string(l.Select(c => char.IsDigit(c) ? '-' : c).ToArray())).ToArray();
        var ex = Assert.Throws<InvalidDataException>(() => Read(Picture(empty, 20f)));
        Assert.Equal(PdfScoreImport.EmptyStavesInPictures, ex.Message);
    }
}
