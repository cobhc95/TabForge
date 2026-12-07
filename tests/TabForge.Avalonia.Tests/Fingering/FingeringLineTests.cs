using System;
using System.Diagnostics;
using System.Linq;
using TabForge.Services.Fingering;
using Xunit;
using static TabForge.Avalonia.Tests.FingeringTestEvents;

namespace TabForge.Avalonia.Tests;

// Owns: single-note lines through the fingering engine: scale runs, licks high on the neck, segments, cancellation and speed.
// Does not own: chords and ringing notes (FingeringChordTests) or the neck and options (FingeringModelTests).
// Tests: this class (FingeringEngine.Solve on lines).
public sealed class FingeringLineTests(ITestOutputHelper output)
{
    [Fact]
    public void AFastScaleRunStaysOnOneOrTwoStrings()
    {
        var run = Line(0.25, 67, 69, 71, 72, 74, 72, 71, 69, 67);
        FingeringEngine.Solve(Standard, run, new FingeringOptions());
        Assert.InRange(run.Select(e => e.Notes[0].String).Distinct().Count(), 1, 2);
    }

    [Fact]
    public void ATwelfthFretLickIsNotPlacedInOpenPosition()
    {
        var lick = Line(0.25, 76, 74, 71, 74, 71, 69, 67, 69, 67, 64, 62, 64, 67, 69, 71, 74, 76);
        FingeringEngine.Solve(Standard, lick, new FingeringOptions());
        var frets = lick.Select(e => e.Notes[0].Fret).ToArray();
        Assert.True(frets.Min() >= 7, "frets: " + string.Join(" ", frets));
    }

    [Fact]
    public void EveryNoteOfALineGetsAStringThatPlaysItsPitch()
    {
        var line = Line(0.5, 40, 45, 52, 57, 64, 71, 76, 83, 88);
        FingeringEngine.Solve(Standard, line, new FingeringOptions());
        foreach (var n in line.Select(e => e.Notes[0])) Assert.Equal(n.Pitch, Standard.OpenPitch[n.String] + n.Fret);
    }

    [Fact]
    public void APitchNoStringReachesIsLeftUnplaced()
    {
        var line = Line(0.5, 30, 64);
        FingeringEngine.Solve(Standard, line, new FingeringOptions());
        Assert.Equal(-1, line[0].Notes[0].String);
        Assert.True(line[1].Notes[0].String >= 0);
    }

    [Fact]
    public void ALongSilenceStartsAnIndependentSegment()
    {
        var phrase = new[] { 76, 74, 71, 69 };
        var later = new[] { 64, 66, 67, 69, 71 };
        var both = Line(0.25, phrase).Concat(Line(0.25, later).Select(e => Shifted(e, 20))).ToArray();
        var alone = Line(0.25, later);
        FingeringEngine.Solve(Standard, both, new FingeringOptions());
        FingeringEngine.Solve(Standard, alone, new FingeringOptions());
        Assert.Equal(alone.Select(e => e.Notes[0].String), both.Skip(phrase.Length).Select(e => e.Notes[0].String));
    }

    [Fact]
    public void ACancelThrowsPromptly()
    {
        var line = Line(0.25, Enumerable.Range(0, 10_000).Select(i => 52 + (i * 7) % 24).ToArray());
        var calls = 0;
        Assert.Throws<OperationCanceledException>(() => FingeringEngine.Solve(Standard, line, new FingeringOptions(), () =>
        {
            if (++calls > 2) throw new OperationCanceledException();
        }));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void TenThousandNotesSolveQuickly()
    {
        var line = Line(0.25, Enumerable.Range(0, 10_000).Select(i => 48 + (i * 7 + i / 5) % 30).ToArray());
        for (var i = 0; i < line.Length; i += 4) line[i].Notes = line[i].Notes.Append(new FingerNote { Pitch = line[i].Notes[0].Pitch - 7, End = line[i].Start + 1 }).ToArray();
        var clock = Stopwatch.StartNew();
        FingeringEngine.Solve(Standard, line, new FingeringOptions());
        output.WriteLine($"10 000 events (2 500 two-note chords, ringing a quarter): {clock.ElapsedMilliseconds} ms");
        Assert.All(line, e => Assert.All(e.Notes, n => Assert.True(n.String >= 0)));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 30_000);
    }

    private static FingerEvent Shifted(FingerEvent e, double by) =>
        new() { Start = e.Start + by, Notes = e.Notes.Select(n => n with { End = n.End + by }).ToArray() };
}
