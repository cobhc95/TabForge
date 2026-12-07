using TabForge.Services.Fingering;
using Xunit;
using static TabForge.Avalonia.Tests.FingeringTestEvents;

namespace TabForge.Avalonia.Tests;

// Owns: the fingering engine's confidence per event and its choice between candidate tunings.
// Does not own: where the notes are placed (FingeringChordTests, FingeringLineTests) or the cost weights (FingeringOptions).
// Tests: this class (FingeringEngine.ChooseTuning and the confidence it reports).
public sealed class FingeringConfidenceTests
{
    private static readonly Fretboard DropD = new([64, 59, 55, 50, 45, 38], 24);

    private static FingerEvent[] Riff(int root) =>
        [Ev(0, 0.5, root, root + 7, root + 12), Ev(0.5, 0.5, root + 3, root + 10, root + 15), Ev(1, 0.5, root + 5, root + 12, root + 17), Ev(1.5, 0.5, root, root + 7)];

    [Fact]
    public void ADropDRiffPicksDropD() => Assert.Equal(1, FingeringEngine.ChooseTuning([Standard, DropD], Riff(38), new FingeringOptions()));

    [Fact]
    public void ARiffThatFitsBothKeepsTheFirstTuningAndIsNotChanged()
    {
        var riff = Riff(40);
        Assert.Equal(0, FingeringEngine.ChooseTuning([Standard, DropD], riff, new FingeringOptions()));
        Assert.Equal(-1, riff[0].Notes[0].String);
    }

    [Fact]
    public void ANoteWithEquallyGoodStringsGetsLowConfidence()
    {
        var ambiguous = new[] { Ev(0, 1, 64) };
        var forced = new[] { Ev(0, 1, 41) };
        FingeringEngine.Solve(Standard, ambiguous, new FingeringOptions());
        FingeringEngine.Solve(Standard, forced, new FingeringOptions());
        Assert.InRange(ambiguous[0].Confidence, 0f, 0.25f);
        Assert.Equal(1f, forced[0].Confidence);
    }
}
