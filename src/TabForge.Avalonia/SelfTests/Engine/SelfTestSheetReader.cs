using System;
using System.Linq;
using TabForge.Services.Import;

namespace TabForge;

// Owns: the pin that the three sheet networks ship beside the app and run, so a package that lost one fails here instead of quietly reading
//   pictures with the older reader.
// Does not own: how well sheets are read (SheetReaderTests, PdfRasterImportTests and the offline benchmark).
// Tests: TestSheetReaderLoads.
public static partial class SelfTest
{
    private static void TestSheetReaderLoads()
    {
        Check("picture import: the sheet networks are beside the app (Models\\sheet-*.onnx)", SheetNets.Available);
        if (!SheetNets.Available) return;
        const int width = 1200, height = 400, left = 80, right = 1120, top = 140, pitch = 18;   // one tab staff of six lines with its end lines
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);
        for (var k = 0; k < 6; k++) Array.Fill(pixels, (byte)0, (top + k * pitch) * width + left, right - left);
        for (var y = top; y <= top + 5 * pitch; y++) pixels[y * width + left] = pixels[y * width + right - 1] = 0;
        var found = 0;
        Exception? failure = null;
        try
        {
            using var nets = new SheetNets(1);
            found = nets.Page(new GreyImage(width, height, pixels)).Staves.Count;
        }
        catch (Exception ex) { failure = ex; }
        Check("picture import: the page network finds a drawn staff", found > 0, failure?.GetType().Name + ": " + failure?.Message);
    }
}
