using System;
using System.Linq;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Platform;
using TabForge.Models;
using TabForge.Presets;
using TabForge.Score;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the room before the first note of a bar that shows a key and time signature: the signature width plus the plain bar's
//   first-note spacing, a fixed size however much the bar is widened (natural width or a justified system).
// Does not own: the spacing model (MeasureWarp), the bar widths (ScoreLayoutEngine.NaturalMeasureWidth) or the justification (ScorePageLayout).
// Tests: ScoreLayoutEngine.WarpFor / StaffLayoutFor, the renderer's note positions.
public class ScoreHeaderLeadTests(ITestOutputHelper output)
{
    // The owner's example: bar 1 of an Intro at 109 bpm with two flats in 4/4, bars 1-3 the same palm-muted sixteenths.
    private static (ScoreGeometryProbe Probe, TrackModel Track) Make(bool horizontal)
    {
        var song = new SongProject { Tempo = 109, KeySignature = -2, Title = "Header lead" };
        var track = new TrackModel
        {
            Name = "Guitar", Kind = TrackKind.Guitar, StringTunings = [64, 59, 55, 50, 45, 40], Measures = TemplateFactory.Measures(8)
        };
        track.Measures[0].SectionName = "Intro";
        for (var bar = 0; bar < 3; bar++)
            foreach (var cell in track.Measures[bar].Cells)
            {
                cell.DurationDenominator = 16;
                var note = new TabNote { StringIndex = 5, Fret = 0, MidiValue = 40 };
                note.Techniques.Add(TechniqueNames.PalmMute);
                cell.Notes.Add(note);
            }
        song.Tracks.Add(track);
        var probe = new ScoreGeometryProbe(song, new AvaloniaDrawContext()) { HorizontalScroll = horizontal };
        probe.Notation = NotationMode.TabAndStaff;
        probe.InvalidateLayout();
        return (probe, track);
    }

    // The drawn notehead centre of the bar's first beat, from the barline (the renderer's own staff layout).
    private static (double Lead, double Width) FirstNote(ScoreGeometryProbe probe, TrackModel track, int index)
    {
        var bar = probe.Layout.GetLayout(track).Measure(index);
        var measure = track.Measures[index];
        var slots = probe.SlotsFor(index);
        var layout = probe.Layout.StaffLayoutFor(track, measure, index, slots, bar.X, 100, bar.Width / slots, 4, 4, -2, measure.CellsForVoice(0));
        return (layout.Beats.Min(beat => beat.CenterX) - bar.X, bar.Width);
    }

    // The signature room: the signatures start 28 px in, then the key, the time signature and its 6 px pad (ScoreRenderer.DrawBarStaffAnnotations).
    private static double SignatureRoom(ScoreGeometryProbe probe, TrackModel track)
        => 28 + probe.Layout.KeySignatureWidth(track, 0) + probe.Layout.TimeSignatureWidth(track.Measures[0]) + 6;

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstNoteAfterTheSignatureKeepsThePlainBarSpacing(bool horizontal)
    {
        var (probe, track) = Make(horizontal);
        Assert.True(probe.Layout.TimeSignatureShown(track, 0) && probe.Layout.KeySignatureChanges(track, 0));
        Assert.Equal(probe.Layout.GetLayout(track).Measure(0).SystemIndex, probe.Layout.GetLayout(track).Measure(1).SystemIndex);
        var room = SignatureRoom(probe, track);
        var (lead1, width1) = FirstNote(probe, track, 0);
        var (lead2, width2) = FirstNote(probe, track, 1);
        output.WriteLine($"horizontal={horizontal} room={room:0.0} bar1 lead={lead1:0.0} width={width1:0.0}; bar2 lead={lead2:0.0} width={width2:0.0}");
        Assert.True(Math.Abs(lead1 - room - lead2) <= 8, $"bar 1 first note {lead1:0.0} px in, minus the signature room {room:0.0}, against bar 2's {lead2:0.0}");
        if (horizontal)   // at natural width bar 1 is bar 2 plus the signature room (and ~20 px for the P.M. label that starts in bar 1)
            Assert.True(width1 <= width2 + room + 30, $"bar 1 {width1:0.0} px against bar 2 {width2:0.0} plus the signature room {room:0.0}");
        else   // justified: the extra goes to the music, the room before the first note grows no more than the music does
            Assert.True(lead1 - room <= lead2 * (width1 - room) / width2 + 4, $"justified bar 1 lead {lead1:0.0} (width {width1:0.0}) against bar 2 {lead2:0.0} (width {width2:0.0})");
    }

    // The renderer binds a bar's warp to its width and the staff layout to slotWidth * slots: the same width but for rounding. Both must get
    // the same bound warp, or the staff layout cache (keyed on it) misses on every frame.
    [Fact]
    public void AWidthEqualButForRoundingReusesTheBoundWarp()
    {
        var spacing = MeasureWarp.Build(new[] { 4.0, 8.0 }, 12, leadWeight: 1.6, leadPixels: 75);   // a 12-slot (3/4) bar
        var width = 384.3;
        var slotWidth = width / 12;
        var bound = spacing.At(width);
        Assert.NotEqual(width, slotWidth * 12);   // the rounding this guards against
        Assert.Same(bound, spacing.At(slotWidth * 12));
        Assert.Same(bound, spacing.At(width));
        Assert.NotSame(bound, spacing.At(width + 1));
    }
}
