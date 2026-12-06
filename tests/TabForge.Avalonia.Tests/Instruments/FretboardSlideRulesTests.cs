using System.Collections.Generic;
using TabForge.Playback;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the fret a sounding note shows while a slide moves it without a new attack: the written fret until the glide ends, the slid-to fret after it,
/// each merged beat's fret from its onset, every link of a chain in turn, nothing at or past the note's end; and the times and landings that follow.
/// Does not own: filling the slide data (LegatoChainMergeTests), the note lists (InstrumentPlaybackListsTests) or the drawing.
/// Tests: FretboardSlideRules.
/// </summary>
public class FretboardSlideRulesTests
{
    // 5 slides to 4 (glide 550-950 of a 0-1000 note), the merged 4 starts at 1000 and slides on to 3 (glide 1550-1950); the merged 3 starts at 2000.
    private static NoteEvent Chain() => new()
    {
        OnsetMs = 0, DurationMs = 3000, StringIndex = 2, Fret = 5,
        SlideToFret = 4, SlideStartMs = 550, SlideEndMs = 950,
        Continuations = new List<NoteContinuation>
        {
            new() { OnsetMs = 1000, EndMs = 2000, StringIndex = 2, Fret = 4, SlideToFret = 3, SlideStartMs = 1550, SlideEndMs = 1950 },
            new() { OnsetMs = 2000, EndMs = 3000, StringIndex = 2, Fret = 3 },
        },
    };

    [Fact]
    public void ANoteWithoutASlideShowsItsWrittenFret()
    {
        var plain = new NoteEvent { OnsetMs = 0, DurationMs = 500, Fret = 7 };
        Assert.Equal(7, FretboardSlideRules.ShownFretAt(plain, 250));
        Assert.Equal(7, FretboardSlideRules.LastFret(plain));
        Assert.Equal(double.PositiveInfinity, FretboardSlideRules.NextChangeMs(plain, 0));
    }

    [Fact]
    public void TheDotKeepsTheWrittenFretThroughTheGlideAndLandsAtItsEnd()
    {
        var note = Chain();
        Assert.Equal(5, FretboardSlideRules.ShownFretAt(note, 100));
        Assert.Equal(5, FretboardSlideRules.ShownFretAt(note, 700));   // inside the glide: still the origin (the pitch has not arrived)
        Assert.Equal(4, FretboardSlideRules.ShownFretAt(note, 950));   // the glide's end: the target
        Assert.Equal(4, FretboardSlideRules.ShownFretAt(note, 1200));  // the merged 4
    }

    [Fact]
    public void AChainStepsThroughEachTarget()
    {
        var note = Chain();
        Assert.Equal(4, FretboardSlideRules.ShownFretAt(note, 1940));
        Assert.Equal(3, FretboardSlideRules.ShownFretAt(note, 1950));
        Assert.Equal(3, FretboardSlideRules.ShownFretAt(note, 2500));
        Assert.Equal(3, FretboardSlideRules.LastFret(note));
    }

    [Fact]
    public void AMergedBeatShowsItsOwnFretFromItsOnset()
    {
        // A tie written on another fret (a slide into a tie whose glide was cut): the merged beat's fret shows from its onset.
        var note = new NoteEvent { OnsetMs = 0, DurationMs = 1000, Fret = 7, Continuations = new List<NoteContinuation> { new() { OnsetMs = 500, EndMs = 1000, Fret = 5 } } };
        Assert.Equal(7, FretboardSlideRules.ShownFretAt(note, 499));
        Assert.Equal(5, FretboardSlideRules.ShownFretAt(note, 500));
        Assert.Equal(500, FretboardSlideRules.NextChangeMs(note, 0));
    }

    [Fact]
    public void ALandingAtOrPastTheNotesEndIsNeverShown()
    {
        // The note was cut short (a before-the-beat grace trimmed it) before its glide ended.
        var cut = new NoteEvent { OnsetMs = 0, DurationMs = 900, Fret = 5, SlideToFret = 4, SlideStartMs = 550, SlideEndMs = 950 };
        Assert.Equal(5, FretboardSlideRules.LastFret(cut));
        Assert.Equal(double.PositiveInfinity, FretboardSlideRules.NextChangeMs(cut, 0));
        var cues = new List<SlideCue>();
        FretboardSlideRules.AddCues(cut, 0, cues);
        Assert.Empty(cues);
    }

    [Fact]
    public void NextChangeIsTheNextLandingThatMovesTheDot()
    {
        var note = Chain();
        Assert.Equal(950, FretboardSlideRules.NextChangeMs(note, 0));
        Assert.Equal(1950, FretboardSlideRules.NextChangeMs(note, 950));   // the merged 4 at 1000 does not move the dot: it is already there
        Assert.Equal(double.PositiveInfinity, FretboardSlideRules.NextChangeMs(note, 1950));
    }

    [Fact]
    public void CuesAreTheLandingsStillAheadInOrder()
    {
        var cues = new List<SlideCue>();
        FretboardSlideRules.AddCues(Chain(), 0, cues);
        Assert.Equal(new[] { new SlideCue(2, 5, 4, 950, 0), new SlideCue(2, 4, 3, 1950, 0) }, cues);
        cues.Clear();
        FretboardSlideRules.AddCues(Chain(), 1000, cues);
        Assert.Equal(new[] { new SlideCue(2, 4, 3, 1950, 0) }, cues);
    }
}
