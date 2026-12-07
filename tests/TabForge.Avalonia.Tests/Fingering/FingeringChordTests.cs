using System.Linq;
using TabForge.Services.Fingering;
using Xunit;
using static TabForge.Avalonia.Tests.FingeringTestEvents;

namespace TabForge.Avalonia.Tests;

// Owns: chords, ringing notes, ties and technique constraints in the fingering engine, and its fallback when a hard rule blocks an event.
// Does not own: single-note lines (FingeringLineTests), the shapes a chord may take (FingeringShapeTests) or the neck (FingeringModelTests).
// Tests: this class (FingeringEngine.Solve).
public sealed class FingeringChordTests
{
    [Fact]
    public void ALetRingArpeggioComesOutAsTheChordShape()
    {
        int[] chord = [55, 59, 62, 67];
        var arpeggio = chord.Select((p, i) => Ev(i * 0.5, 4 - i * 0.5, p)).ToArray();
        var block = Ev(0, 4, chord);
        FingeringEngine.Solve(Standard, arpeggio, new FingeringOptions());
        FingeringEngine.Solve(Standard, [block], new FingeringOptions());
        Assert.Equal(block.Notes.Select(n => n.String), arpeggio.Select(e => e.Notes[0].String));
        Assert.Equal(4, arpeggio.Select(e => e.Notes[0].String).Distinct().Count());
    }

    [Fact]
    public void ARingingNoteKeepsItsStringFromTheNextNote()
    {
        var events = new[] { Ev(0, 4, 59), Ev(0.5, 1, 62) };
        Pinned(events[0], 0, 1, 0);
        FingeringEngine.Solve(Standard, events, new FingeringOptions());
        Assert.NotEqual(1, events[1].Notes[0].String);
    }

    [Fact]
    public void AHammerOnStaysOnItsString()
    {
        var events = Line(0.25, 69, 71);
        Pinned(events[0], 0, 2, 14);
        events[1].Notes[0].Flags = FingerFlags.LegatoFromPrevious;
        FingeringEngine.Solve(Standard, events, new FingeringOptions());
        Assert.Equal((2, 16), (events[1].Notes[0].String, events[1].Notes[0].Fret));
        Assert.False(events[1].Flagged);
    }

    [Fact]
    public void ATiedNoteKeepsTheStringAndFretItContinues()
    {
        var events = Line(1, 64, 64);
        Pinned(events[0], 0, 1, 5);
        events[1].Notes[0].Flags = FingerFlags.TieFromPrevious;
        FingeringEngine.Solve(Standard, events, new FingeringOptions());
        Assert.Equal((1, 5), (events[1].Notes[0].String, events[1].Notes[0].Fret));
    }

    [Fact]
    public void ASlidePastTheLastFretIsFlaggedNotThrown()
    {
        var events = Line(0.5, 81, 84);
        Pinned(events[0], 0, 1, 22);
        events[1].Notes[0].Flags = FingerFlags.SlideFromPrevious;
        FingeringEngine.Solve(Standard, events, new FingeringOptions());
        Assert.True(events[1].Flagged);
        Assert.Equal((0, 20), (events[1].Notes[0].String, events[1].Notes[0].Fret));
    }

    [Fact]
    public void ChordNotesNeverShareAString()
    {
        var events = new[] { Ev(0, 1, 40, 47, 52, 55, 59, 64), Ev(1, 1, 45, 52, 57, 61, 64), Ev(2, 1, 50, 57, 62, 66), Ev(3, 1, 43, 47, 50, 55, 59, 67) };
        FingeringEngine.Solve(Standard, events, new FingeringOptions());
        foreach (var e in events)
        {
            Assert.Equal(e.Notes.Length, e.Notes.Select(n => n.String).Distinct().Count());
            Assert.All(e.Notes, n => Assert.Equal(n.Pitch, Standard.OpenPitch[n.String] + n.Fret));
        }
    }
}
