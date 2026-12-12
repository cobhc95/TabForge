using System;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the second security review's picture-reader findings, each with a hostile picture built here: a photo strip squared larger than it
//   came, whose enlarged reading must stay within the enlarged-pixel cap.
// Does not own: PDF structure, fonts and decoders (PdfHostileStructureTests, PdfHostileFontTests) or the worker (ImportSecurityReviewTests).
// Tests: PdfHostileRasterTests (this file).
public sealed class PdfHostileRasterTests
{
    /// <summary>A long, low photo: a light page on a dark ground (so RasterPhoto squares it, four times larger since it is under 300 pixels
    /// tall) holding three staves whose lines are 4 pixels apart (16 once squared: close enough to be enlarged again).</summary>
    private static GreyImage PhotoStrip()
    {
        const int w = 4_000, h = 400;
        var pixels = new byte[w * h];
        Array.Fill(pixels, (byte)40);
        for (var y = 50; y < 350; y++) Array.Fill(pixels, (byte)230, y * w + 100, 3_800);
        foreach (var top in new[] { 90, 170, 250 })
            for (var line = 0; line < 5; line++) Array.Fill(pixels, (byte)0, (top + 4 * line) * w + 200, 3_600);
        return new GreyImage(w, h, pixels);
    }

    [Fact]
    public void AnEnlargedReadingStaysWithinTheEnlargedPixelCap()
    {
        var page = RasterPageReader.Measure(PhotoStrip(), new ImportContext(), denoise: null);
        Assert.True((long)page.Width * page.Height <= 30_000_000, $"read at {page.Width} x {page.Height}, scale {page.Scale}");
    }
}
