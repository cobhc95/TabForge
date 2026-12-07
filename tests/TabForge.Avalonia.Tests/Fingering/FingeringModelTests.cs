using System.Collections.Generic;
using TabForge.Models;
using TabForge.Services.Fingering;
using TabForge.Services.Midi;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the fingering engine's neck (capo, partial capo, fret range) and its options and presets.
// Does not own: where the notes are placed on that neck (FingeringChordTests, FingeringLineTests, FingeringTrackTests).
// Tests: this class (Fretboard, TrackFingering.Board, FingeringOptions).
public sealed class FingeringModelTests
{
    [Fact]
    public void TheNeckOfAStandardTrackIsItsTuning()
    {
        var board = TrackFingering.Board(new TrackModel());
        Assert.Equal(new[] { 64, 59, 55, 50, 45, 40 }, board.OpenPitch);
        Assert.Equal(6, board.StringCount);
        Assert.Equal(24, board.MaxFret);
    }

    [Fact]
    public void ACapoRaisesEveryOpenStringAndFretsCountFromIt()
    {
        var board = TrackFingering.Board(new TrackModel { Capo = 2 });
        Assert.Equal(new[] { 66, 61, 57, 52, 47, 42 }, board.OpenPitch);
        Assert.Equal(0, board.FretOf(0, 66));
        Assert.Equal(-1, board.FretOf(5, 41));
    }

    [Fact]
    public void APartialCapoRaisesOnlyTheStringsItCovers()
    {
        var track = new TrackModel { PartialCapos = new List<PartialCapo> { new() { Fret = 2, StringMask = 0b011110 } } };
        Assert.Equal(new[] { 64, 61, 57, 52, 47, 40 }, TrackFingering.Board(track).OpenPitch);
    }

    [Fact]
    public void TheFretRangeEndsAtTheTracksLastFret()
    {
        var board = TrackFingering.Board(new TrackModel { NumberOfFrets = 21 });
        Assert.Equal(21, board.MaxFret);
        Assert.Equal(21, board.FretOf(0, 85));
        Assert.Equal(-1, board.FretOf(0, 86));
        Assert.Equal(24, TrackFingering.Board(new TrackModel { NumberOfFrets = 0 }).MaxFret);
    }

    [Fact]
    public void OptionsDefaultToRulesOnlyAndOverrideThePreset()
    {
        var options = new FingeringOptions();
        Assert.Equal(4, options.MaxStretch);
        Assert.Equal(0, options.LearnedWeight);
        Assert.Equal(2, options.Weights(FingeringStyle.Bass).LowReach);
        Assert.True(options.Weights(FingeringStyle.Rhythm).PreferOpen);
        Assert.False((options with { OpenStrings = OpenStringUse.Avoid }).Weights(FingeringStyle.Rhythm).PreferOpen);
        Assert.Equal(6, (options with { MaxStretch = 9 }).Weights(FingeringStyle.Auto).MaxStretch);
        var middle = (options with { Position = PositionPreference.Middle }).Weights(FingeringStyle.Auto);
        Assert.Equal((5, 9), (middle.RegionLow, middle.RegionHigh));
    }

    [Fact]
    public void ReachIsNarrowLowOnTheNeckAndWiderHigh()
    {
        var w = new FingeringOptions().Weights(FingeringStyle.Auto);
        Assert.Equal(3, w.Reach(1));
        Assert.Equal(4, w.Reach(7));
        Assert.Equal(5, w.Reach(14));
    }
}
