using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TabForge.Services.Fingering;
using Xunit;
using static TabForge.Avalonia.Tests.FingeringTestEvents;

namespace TabForge.Avalonia.Tests;

// Owns: the chord shapes the fingering engine tries: known chords, the node budget, and the notes dropped when a chord does not fit.
// Does not own: the search across events that picks one shape per chord (FingeringChordTests) or the cost weights (FingeringOptions).
// Tests: this class (FingeringShapes).
public sealed class FingeringShapeTests
{
    private static List<int[]> Shapes(params int[] pitches)
    {
        var shapes = new List<Shape>();
        var pool = new List<int>();
        new FingeringShapes(Standard, new FingeringOptions().Weights(FingeringStyle.Auto)).Build(Ev(0, 1, pitches).Notes, 0, shapes, pool, 0);
        return shapes.OrderBy(s => s.Cost).Select(s => pool.GetRange(s.Offset, pitches.Length).ToArray()).ToList();
    }

    [Fact]
    public void AnOpenCChordComesOutAsTheOpenShape() => Assert.Equal(new[] { 4, 3, 2, 1, 0 }, Shapes(48, 52, 55, 60, 64)[0]);

    [Fact]
    public void APowerChordSitsOnTheLowStringsWithoutGaps() => Assert.Equal(new[] { 5, 4, 3 }, Shapes(40, 47, 52)[0]);

    [Fact]
    public void ASixNoteClusterFinishesInsideTheBudgetAndKeepsTheBass()
    {
        var clock = Stopwatch.StartNew();
        var shapes = Shapes(60, 61, 62, 63, 64, 65);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 2000);
        Assert.NotEmpty(shapes);
        Assert.InRange(shapes.Count, 1, FingeringShapes.MaxShapes);
        Assert.True(shapes[0][0] >= 0, "the bass is placed");
    }

    [Fact]
    public void AChordThatCannotFitDropsAnInnerNoteFirstAndNeverTheBass()
    {
        // E2 and F2 both fit only the low E string.
        var best = Shapes(40, 41, 64)[0];
        Assert.Equal(5, best[0]);
        Assert.Equal(-1, best[1]);
        Assert.True(best[2] >= 0);
        Assert.Equal(new[] { 5, -1 }, Shapes(40, 41)[0]);
    }

    [Fact]
    public void ABentNoteIsNeverAnOpenString()
    {
        var ev = Ev(0, 1, 64);
        ev.Notes[0].Flags = FingerFlags.Bend;
        FingeringEngine.Solve(Standard, [ev], new FingeringOptions());
        Assert.NotEqual(0, ev.Notes[0].String);
        Assert.True(ev.Notes[0].Fret > 0);
    }
}
