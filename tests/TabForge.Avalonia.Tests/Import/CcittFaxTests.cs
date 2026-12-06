using System;
using System.Linq;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the CCITT fax decoder against golden vectors: a 61 x 23 picture encoded by libtiff as Group 4 and as Group 3 (one-dimensional),
//   decoded pixel for pixel, and damaged data keeping the rows read before the damage.
// Does not own: how a PDF picture's bits become grey (PdfRasterImportTests) or the picture reader.
// Tests: CcittFaxTests (this file).
public sealed class CcittFaxTests
{
    // The vectors were made with Pillow and libtiff (Image.save(..., "TIFF", compression="group4" / "group3")) from the picture below
    // (1 = black), and are the strip bytes of those files. libtiff wrote them MinIsBlack, so a fax "black" run is the picture's white.
    private const string Group4 =
        "JqBXkNQcscEFmHKqJjiIQLjBAhBBdCccnBUAgXYhCGCBeEbGeBfoJz4vSBGOSHfoIjjpZCDpAk344IFpcP9BaWCBFP+CBNpDggVqCCwgTaRFHHMOccEEQg7DCBFDjiwRFHEMY4QIQwsEEMMhmDwAQAQ=";
    private const string Group3 =
        "ABNQK3ABNQ1B2ODxgAmsOqjHDLcwATWT44ZcDABNashzhQJAQAE1k4iHAIACaycdj4FwATWTlATPBRwATWTnAscEOIACayc3GONzHCAAmoQcHc4EdjhAATUDD8B3hwoAJqBiww8OFABNQLwDD44cAE"
        + "1DZCcGHxw4AJqBEG4YcFwATUMQLAJAIPgAmoI4eAsCjigAmsPj0BB3Y3Q4EAAmo4FHCoDQACam4GPBuACa8AUAAuGYODQA";

    private static string[] Expected() => new[]
        {
            "0000000000000000000000000000000000000000000000000000000000011",
            "0000000000000000000000000000000000001000010000000000000011100",
            "0001011111111111111110000010000000000000000000000000001100000",
            "0001111111111111111110010000000000000000000000000001110000000",
            "0001111111111111111100000010000011101110000000001110000000000",
            "0001111111111111111110000000001111111111100001110000000000000",
            "0001111111111111111110000000111100000001111110000000000000000",
            "0001111111111111111110000001110000000000111110011111000000001",
            "0001111111111111111110000011100000000111001110000001000000000",
            "0001111111111111111110000011000000010000000110000010000000000",
            "0000000000100000000000000110000011100000000011000010000000000",
            "0000000000000000000000000110011100000000000011000100000000000",
            "0000000000000000000000000111100000000000000011000100000000000",
            "0000000000000000000000001110000000000000000011001000000000000",
            "0000000000000000000001110110000000000000000011001000000000000",
            "0000000000000000001110000011000000000000000110000000000000000",
            "0000000000000001110000000011100000000000001110000000000000100",
            "0000000000000110000000000001110000000000011100000000100000000",
            "0001001000111000000000010000111100000001101000000000000000000",
            "0000000111000000001000000000001111111111100000000000000000000",
            "0000011000000000000000000000000011111110000000000000000000000",
            "0011100000000000000000000000000000000000000000000000000000000",
            "1100000000000000000000000000001000000000000000000000000000000",
        };

    private static string[] Rows(byte[] pixels, int columns) =>
        Enumerable.Range(0, pixels.Length / columns).Select(y => string.Concat(pixels.Skip(y * columns).Take(columns).Select(p => p == 1 ? '0' : '1'))).ToArray();

    [Fact]
    public void Group4DecodesEveryPixel()
    {
        var pixels = CcittFax.Decode(Convert.FromBase64String(Group4), 61, 23, -1, false, 23, out var rows);
        Assert.Equal(23, rows);
        Assert.Equal(Expected(), Rows(pixels!, 61));
    }

    [Fact]
    public void Group3OneDimensionalDecodesEveryPixel()
    {
        var pixels = CcittFax.Decode(Convert.FromBase64String(Group3), 61, 23, 0, false, 23, out var rows);
        Assert.Equal(23, rows);
        Assert.Equal(Expected(), Rows(pixels!, 61));
    }

    [Fact]
    public void DamagedDataKeepsTheRowsReadBeforeIt()
    {
        var data = Convert.FromBase64String(Group4);
        var cut = data.Take(data.Length / 2).Concat(Enumerable.Repeat((byte)0, 4)).ToArray();
        var pixels = CcittFax.Decode(cut, 61, 23, -1, false, 23, out var rows);
        Assert.InRange(rows, 1, 22);
        Assert.Equal(Expected().Take(rows), Rows(pixels!, 61));
    }

    [Fact]
    public void NoDataGivesNoPicture() => Assert.Null(CcittFax.Decode(Array.Empty<byte>(), 61, 23, -1, false, 23, out _));
}
