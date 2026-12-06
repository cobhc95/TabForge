using System.Linq;
using TabForge.Playback;
using TabForge.Presenters;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: which positions the playback movement lines join: next notes pair with the sounding note on the same string, and a repeated or same-chord note draws no line.
/// Does not own: drawing the lines (FretboardPlaybackMarkers).
/// Tests: FretboardMovementRules.
/// </summary>
public class FretboardMovementRulesTests
{
    private static NoteEvent N(int cell, int str, int fret) => new() { Cell = cell, StringIndex = str, Fret = fret };
    private static readonly NoteEvent[] None = System.Array.Empty<NoteEvent>();

    [Fact]
    public void ARepeatedChordDrawsNoLine()
    {
        Assert.Empty(FretboardMovementRules.Between(new[] { N(0, 5, 5), N(0, 4, 7) }, None, new[] { N(1, 5, 5), N(1, 4, 7) }));
        Assert.True(FretboardMovementRules.Repeats(new[] { N(0, 5, 5), N(0, 4, 7) }, N(1, 4, 7)));
    }

    [Fact]
    public void TheRestOfTheSameStrummedChordDrawsNoLine()
    {
        Assert.Empty(FretboardMovementRules.Between(new[] { N(0, 5, 5) }, None, new[] { N(0, 4, 7) }));
    }

    [Fact]
    public void AChordShapeShiftKeepsOneLinePerString()
    {
        var moves = FretboardMovementRules.Between(new[] { N(0, 5, 5), N(0, 4, 7) }, None, new[] { N(1, 5, 7), N(1, 4, 9) });
        Assert.Equal(new[] { ((5, 5), (5, 7)), ((4, 7), (4, 9)) }, moves.Select(m => (m.From, m.To)).ToArray());
    }

    [Fact]
    public void ANoteOnAnotherStringDrawsNoLine()
    {
        Assert.Empty(FretboardMovementRules.Between(new[] { N(0, 3, 5) }, None, new[] { N(1, 2, 5) }));
    }

    [Fact]
    public void AChordToOneOfItsStringsAtAnotherFretDrawsOneLine()
    {
        var moves = FretboardMovementRules.Between(new[] { N(0, 5, 5), N(0, 4, 7) }, None, new[] { N(1, 4, 9) });
        Assert.Equal(new[] { ((4, 7), (4, 9)) }, moves.Select(m => (m.From, m.To)).ToArray());
    }

    [Fact]
    public void AReleasedChordAtARestIsTheStartOfTheLine()
    {
        var moves = FretboardMovementRules.Between(None, new[] { N(0, 2, 3) }, new[] { N(1, 2, 5) });
        Assert.Single(moves);
    }

    [Fact]
    public void ALineStartsFromTheSlidTargetFret()
    {
        // 5 has legato-slid to 4 (shown fret 4); the next note is 7 on the same string: the finger moves from 4, not from 5.
        var held = new[] { new NoteEvent { Cell = 0, StringIndex = 2, Fret = 5, OnsetMs = 0, DurationMs = 1000, SlideToFret = 4, SlideEndMs = 400 } };
        var moves = FretboardMovementRules.Between(held, new[] { 4 }, None, new[] { N(1, 2, 7) }, null);
        Assert.Equal(new[] { ((2, 4), (2, 7)) }, moves.Select(m => (m.From, m.To)).ToArray());
        Assert.True(FretboardMovementRules.Repeats(held, new[] { 4 }, N(1, 2, 4)), "a note struck where the slide left the finger is a repeat");
        Assert.False(FretboardMovementRules.Repeats(held, new[] { 4 }, N(1, 2, 5)));
    }

    [Fact]
    public void AReleasedSlidNoteStartsFromItsLastFret()
    {
        var released = new[] { new NoteEvent { Cell = 0, StringIndex = 2, Fret = 5, OnsetMs = 0, DurationMs = 1000, SlideToFret = 4, SlideEndMs = 400 } };
        var moves = FretboardMovementRules.Between(None, null, released, new[] { N(1, 2, 7) }, null);
        Assert.Equal(new[] { ((2, 4), (2, 7)) }, moves.Select(m => (m.From, m.To)).ToArray());
    }

    [Fact]
    public void ANextSlideLandingDrawsItsOwnLine()
    {
        var held = new[] { N(0, 1, 10) };
        var cues = new[] { new SlideCue(1, 10, 9, 1400, 0), new SlideCue(1, 9, 7, 2400, 1) };
        var moves = FretboardMovementRules.Between(held, new[] { 10 }, None, None, cues);
        Assert.Equal(new[] { ((1, 10), (1, 9)) }, moves.Select(m => (m.From, m.To)).ToArray());   // only the next movement's landing
    }
}
