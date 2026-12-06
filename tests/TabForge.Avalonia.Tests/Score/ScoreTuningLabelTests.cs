using TabForge.Score;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the words of the score's tuning label (name, shift chip, strings low to high).
// Does not own: where it is drawn (ScoreRenderer.DrawTuningBlock).
// Tests: this file.
public class ScoreTuningLabelTests
{
    [Fact]
    public void DStandardIsNamedWithAWholeStepDownChipAndItsNotesLowToHigh()
    {
        var (name, shift, notes) = ScoreTuningLabel.Describe(new[] { 62, 57, 53, 48, 43, 38 }, bass: false);
        Assert.Equal("D standard", name);
        Assert.Equal("1 step down", shift);
        Assert.Equal("D G C F A D", notes);
    }

    [Fact]
    public void StandardHasNoChipAndReadsEStandard()
    {
        var (name, shift, notes) = ScoreTuningLabel.Describe(new[] { 64, 59, 55, 50, 45, 40 }, bass: false);
        Assert.Equal("E standard", name);
        Assert.Null(shift);
        Assert.Equal("E A D G B E", notes);
    }

    [Fact]
    public void ADropTuningIsNamedWithoutAChip()
    {
        var (name, shift, _) = ScoreTuningLabel.Describe(new[] { 62, 57, 53, 48, 43, 36 }, bass: false);
        Assert.Equal("Drop C", name);
        Assert.Null(shift);
    }

    [Fact]
    public void HalfStepDownDropsTheRemarkFromThePresetName()
    {
        var (name, shift, _) = ScoreTuningLabel.Describe(new[] { 63, 58, 54, 49, 44, 39 }, bass: false);
        Assert.Equal("Eb standard", name);
        Assert.Equal("½ step down", shift);
    }

    [Fact]
    public void AnUnknownTuningIsCustomAndAFourStringBassIsComparedWithBassStandard()
    {
        Assert.Equal("Custom", ScoreTuningLabel.Describe(new[] { 64, 60, 55, 50, 44, 41 }, bass: false).Name);
        var bass = ScoreTuningLabel.Describe(new[] { 41, 36, 31, 26 }, bass: true);
        Assert.Equal("1 step down", bass.Shift);
        Assert.Equal("D G C F", bass.Notes);
    }
}
