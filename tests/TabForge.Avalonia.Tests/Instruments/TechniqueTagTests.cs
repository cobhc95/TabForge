using System;
using System.Collections.Generic;
using TabForge.Playback.Models;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the fretboard's technique tag table: the whammy bar, feedback harmonic, legacy "PM" palm mute, pick slide and slide in / out get a tag, a slid
/// note under a beat slur reads SLIDE (a hammer-on still reads H/P), and the priority order between the tags.
/// Does not own: drawing the pill (FretboardPlaybackMarkers) or the palm-muted string ring (InstrumentPanelView.StringVibration).
/// Tests: TechniqueTag.From.
/// </summary>
public class TechniqueTagTests
{
    // A note's technique set is case-insensitive (TabNote.Techniques).
    private static string? Tag(params string[] techniques) => TechniqueTag.From(new HashSet<string>(techniques, StringComparer.OrdinalIgnoreCase));

    [Theory]
    [InlineData("TremBar", "WHAM")]
    [InlineData("TremBarWide", "WHAM")]
    [InlineData("FeedbackHarmonic", "HARM")]
    [InlineData("PM", TechniqueTag.PalmMute)]
    [InlineData("PalmMute", TechniqueTag.PalmMute)]
    [InlineData("PickSlideUp", "P.S.")]
    [InlineData("PickSlideDown", "P.S.")]
    [InlineData("SlideInBelow", "SL.IN")]
    [InlineData("SlideInAbove", "SL.IN")]
    [InlineData("SlideOutUp", "SL.OUT")]
    [InlineData("SlideOutDown", "SL.OUT")]
    public void EachTechniqueGetsItsTag(string technique, string expected) => Assert.Equal(expected, Tag(technique));

    [Fact]
    public void ASlideUnderABeatSlurReadsSlide()
    {
        Assert.Equal("SLIDE", Tag("LegatoSlide", "Legato"));
        Assert.Equal("SLIDE", Tag("ShiftSlide", "Legato"));
        Assert.Equal("H/P", Tag("Legato"));
        Assert.Equal("H/P", Tag("HOPO", "LegatoSlide"));   // a hammer-on keeps its place above the slide
    }

    [Fact]
    public void ThePriorityOrderIsPinned()
    {
        Assert.Equal("TAP", Tag("Tapping", "TapHarmonic", "Slap"));
        Assert.Equal("HARM", Tag("FeedbackHarmonic", "Slap"));
        Assert.Equal("BEND", Tag("Bend", "LegatoSlide", "TremBar"));
        Assert.Equal("SLIDE", Tag("LegatoSlide", "SlideOutDown", "TremBar"));
        Assert.Equal("WHAM", Tag("TremBar", "Vibrato", "PalmMute"));
        Assert.Equal("VIB", Tag("Vibrato", "PickSlideDown"));
        Assert.Equal("P.S.", Tag("PickSlideDown", "PM"));
        Assert.Equal(TechniqueTag.PalmMute, Tag("PM", "LetRing"));
        Assert.Equal("L.R.", Tag("LetRing"));
        Assert.Null(Tag());
    }
}
