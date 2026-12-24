using System.Collections.Generic;
using System.Linq;
using TabForge.Models;
using TabForge.Score;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: which notes of a bar get a sharp, flat or natural printed when the bar starts with a tied note.
// Tests: StaffNotationLayoutBuilder.ResolveAccidentals.
public sealed class AccidentalAfterTieTests
{
    private static StaffNotationBeat Beat(int alteration, bool tied)
    {
        var note = new TabNote { Tied = tied };
        var head = new StaffNotationNote { Source = note, WrittenMidi = 65 + alteration, StaffStep = 0, Letter = 3, Octave = 4, Alteration = alteration, Y = 0 };
        return new StaffNotationBeat { CellIndex = 0, Cell = new TabCell(), StartSlots = 0, DurationSlots = 4, CenterX = 0, Flags = 0, Notes = [head] };
    }

    [Fact]
    public void ANoteAfterATiedSharpGetsItsOwnSharpAndTheNextDoesNot()
    {
        List<StaffNotationBeat> bar = [Beat(1, tied: true), Beat(1, tied: false), Beat(1, tied: false), Beat(0, tied: false)];
        StaffNotationLayoutBuilder.ResolveAccidentals(bar, new int[7]);
        Assert.Equal([null, "♯", null, "♮"], bar.Select(b => b.Notes[0].Accidental));
    }

    [Fact]
    public void ATiedNoteOfTheKeyNeedsNothingAfterIt()
    {
        List<StaffNotationBeat> bar = [Beat(1, tied: true), Beat(1, tied: false)];
        StaffNotationLayoutBuilder.ResolveAccidentals(bar, StaffNotationLayoutBuilder.KeyAlterations(1));
        Assert.All(bar, b => Assert.Null(b.Notes[0].Accidental));
    }
}
