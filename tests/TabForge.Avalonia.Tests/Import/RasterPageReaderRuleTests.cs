using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: two document-level rules of the picture reader: the "too coarse" warning judges the tab spacing as decoded (not as enlarged for reading),
//   and pages whose notation was taken for letter tab teach the digit classifier only when the document is letter tablature.
// Does not own: reading the pages (PdfRasterImportTests, PdfSheetSampleTests).
// Tests: RasterPageReader.TooCoarse, RasterPageReader.LearnsFrom.
public sealed class RasterPageReaderRuleTests
{
    [Fact]
    public void TheCoarseWarningJudgesTheSpacingAsDecoded()
    {
        Assert.True(RasterPageReader.TooCoarse(15, 3));    // a 5-pixel spacing enlarged three times to read it is still coarse
        Assert.False(RasterPageReader.TooCoarse(15, 1));
        Assert.True(RasterPageReader.TooCoarse(10, 1));
        Assert.False(RasterPageReader.TooCoarse(0, 2));    // no tab staff: no warning
    }

    [Fact]
    public void PagesReadAgainAsNotationDoNotTeachTheDigits()
    {
        Assert.False(RasterPageReader.LearnsFrom(lettersMade: true, letters: false));
        Assert.True(RasterPageReader.LearnsFrom(lettersMade: true, letters: true));
        Assert.True(RasterPageReader.LearnsFrom(lettersMade: false, letters: false));
    }
}
