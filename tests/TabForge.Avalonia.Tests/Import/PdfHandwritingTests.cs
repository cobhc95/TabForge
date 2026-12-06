using System;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless.XUnit;
using SkiaSharp;
using TabForge.Avalonia.Platform;
using TabForge.Services.Import;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: handwriting-like copies of a notation page (TabForge's own notation-only export of the demo's first twelve bars, drawn at 4x)
//   read back by the picture import: staves bowed by different amounts down the page, spacing that swells and shrinks inside a staff,
//   staves sloping their own ways, faint ink, and all of these with a pen's wobble at once. Each copy has a floor for the pitches read
//   right, and every bar holding a wrong or missing pitch must be flagged. The warps are fixed (no random seed changes between runs).
// Does not own: the clean notation page (PdfNotationOnlyImportTests), the tab-page copies (PdfPictureRobustnessTests) or the line
//   tracking itself (RasterStaffTracker).
// Tests: PdfHandwritingTests (this file).
public sealed class PdfHandwritingTests
{
    private readonly ITestOutputHelper _output;

    public PdfHandwritingTests(ITestOutputHelper output) => _output = output;

    /// <summary>The page's grey pixels.</summary>
    private static (byte[] Pixels, int Width, int Height) Grey(string path)
    {
        using var bitmap = SKBitmap.Decode(path);
        var colours = bitmap.Pixels;
        var grey = new byte[colours.Length];
        for (var i = 0; i < colours.Length; i++)
        {
            var c = colours[i];
            var a = c.Alpha / 255.0;
            grey[i] = (byte)Math.Round(255 - a * (255 - PdfImageRef.Grey(c.Red, c.Green, c.Blue)));
        }
        return (grey, bitmap.Width, bitmap.Height);
    }

    private static byte[] Png(byte[] grey, int width, int height)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque));
        System.Runtime.InteropServices.Marshal.Copy(grey, 0, bitmap.GetPixels(), grey.Length);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Every column's pixels moved: the pixel at (x, y) is taken from (x, y + <paramref name="shift"/>(x, y)), between rows.</summary>
    private static byte[] Moved(byte[] src, int w, int h, Func<int, int, double> shift)
    {
        var pixels = new byte[src.Length];
        for (var x = 0; x < w; x++)
            for (var y = 0; y < h; y++)
            {
                var from = y + shift(x, y);
                var y0 = (int)Math.Floor(from);
                var t = from - y0;
                double At(int row) => row < 0 || row >= h ? 255 : src[row * w + x];
                pixels[y * w + x] = (byte)Math.Clamp(Math.Round(At(y0) * (1 - t) + At(y0 + 1) * t), 0, 255);
            }
        return pixels;
    }

    private static byte[] Faint(byte[] src, double strength) => src.Select(g => (byte)Math.Round(255 - (255 - g) * strength)).ToArray();

    /// <summary>The copy named <paramref name="copy"/> of a page whose staff spacing is <paramref name="sp"/> pixels.</summary>
    private static byte[] Copy(byte[] src, int w, int h, double sp, string copy)
    {
        // Each staff bows its own way: the bow's size and sign change slowly down the page.
        double Bow(int x, int y, double size) => size * sp * Math.Sin(Math.PI * x / w) * Math.Cos(2 * Math.PI * y / (0.45 * h));
        // The spacing swells and shrinks inside a staff (a hand-ruled staff), gaps up to 28% wider or narrower than the mean.
        double Uneven(int y) => 0.2 * sp * Math.Sin(2 * Math.PI * y / (4.5 * sp));
        // Staves slope up or down by up to 1 in 50, each its own way.
        double Slope(int x, int y) => (x - w / 2.0) * 0.02 * Math.Sin(2 * Math.PI * y / (0.3 * h));
        // A pen's wobble: a slow wave along the line, an eighth of a space high, with a faster ripple on it.
        double Wobble(int x) => 0.12 * sp * Math.Sin(2 * Math.PI * x / (9 * sp)) + 0.04 * sp * Math.Sin(2 * Math.PI * x / (3.1 * sp));
        return copy switch
        {
            "bowed" => Moved(src, w, h, (x, y) => Bow(x, y, 1.2)),
            "uneven spacing" => Moved(src, w, h, (_, y) => Uneven(y)),
            "sloped" => Moved(src, w, h, Slope),
            "faint" => Faint(src, 0.3),
            "hand" => Faint(Moved(src, w, h, (x, y) => Bow(x, y, 0.9) + Uneven(y) + Slope(x, y) / 2 + Wobble(x)), 0.5),
            _ => throw new ArgumentOutOfRangeException(nameof(copy)),
        };
    }

    /// <summary>A handwriting-like copy of a notation page reads back with at least its floor of the pitches right, and every bar it got wrong is flagged.</summary>
    [AvaloniaTheory]
    [InlineData("bowed", 0.95)]
    [InlineData("uneven spacing", 0.85)]
    [InlineData("sloped", 0.95)]
    [InlineData("faint", 0.9)]
    [InlineData("hand", 0.72)]
    public void AHandwritingLikeCopyOfANotationPageReadsAboveItsFloorWithItsWrongBarsFlagged(string copy, double floor)
    {
        var song = PdfNotationOnlyImportTests.Short(12);
        var source = PdfNotationOnlyImportTests.NotationPage(song, 4);
        var path = Path.Combine(Path.GetTempPath(), $"tf-hand-{Guid.NewGuid():N}.png");
        try
        {
            var (grey, w, h) = Grey(source);
            var context = new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(source)));
            var sp = RasterPage.Analyse(new GreyImage(w, h, grey.ToArray()), context).StaffSpacing;
            Assert.True(sp > 0);
            var bytes = Png(Copy(grey, w, h, sp, copy), w, h);
            File.WriteAllBytes(path, bytes);
            if (Environment.GetEnvironmentVariable("TABFORGE_KEEP_HAND_COPIES") is { Length: > 0 } keep) File.WriteAllBytes(Path.Combine(keep, copy.Replace(' ', '-') + ".png"), bytes);
            var result = PdfScoreImport.ReadPicture(bytes, path, new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path)))
            {
                Pictures = new SkiaPictureDecoder(),
            });
            var (matched, total, rhythm, bars, flagged) = new PdfNotationOnlyImportTests(_output).ReadBack(song.Tracks[0], path, result);
            _output.WriteLine($"{copy}: pitches {matched}/{total} ({100.0 * matched / Math.Max(1, total):0.0}%), rhythm {rhythm}/{bars} bars");
            Assert.True(matched >= floor * total, $"{copy}: pitches {matched}/{total}, floor {floor:P0}");
            Assert.True(flagged, $"{copy}: a wrong bar is not flagged");
        }
        finally
        {
            File.Delete(source);
            File.Delete(path);
        }
    }
}
