using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using TabForge.Avalonia.Platform;
using TabForge.Platform;
using TabForge.Playback;
using TabForge.Presenters;
using TabForge.Presets;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the fretboard's playback frames. A steady frame (the same notes, the song time moving on) allocates next to nothing, and the fade of a
/// released note repaints at most 30 times a second. A note that legato-slides keeps steady frames as cheap, repaints once when its glide ends, and
/// is then drawn at the slid-to fret.
/// Does not own: the marker drawing (FretboardPlaybackMarkers), the note lists (InstrumentPlaybackLists).
/// Tests: InstrumentPanelView.ShowPlayback and Draw; InstrumentPanelView.FadeRepaintDue.
/// </summary>
public class FretboardPlaybackFrameTests
{
    // Sounding now (1000-1800), next (2000), upcoming (3000) and recently released (0-400), so a fade is drawn at song time 1200.
    private static readonly NoteEvent[] Notes =
    {
        new() { OnsetMs = 0, DurationMs = 400, StringIndex = 1, Fret = 1, Midi = 62 },
        new() { OnsetMs = 1000, DurationMs = 800, StringIndex = 0, Fret = 3, Midi = 67 },
        new() { OnsetMs = 2000, DurationMs = 300, StringIndex = 2, Fret = 2, Midi = 64 },
        new() { OnsetMs = 3000, DurationMs = 300, StringIndex = 4, Fret = 5, Midi = 69 },
    };

    private const int SteadyFrames = 300;

    // The steady frame's allocation ceiling in bytes. It guards against a return to the per-frame lists, labels and delegates (1648 bytes before
    // the change) and against rebuilding the inlay token string each frame (512 bytes). What remains, about 40 bytes, is the token dictionary lookup and marker work.
    private const double MaxBytesPerSteadyFrame = 256;

    private static InstrumentPanelView OpenPanel()
    {
        var track = DemoSongFactory.Create().Tracks[0];
        var view = new InstrumentPanelView { VerticalAlignment = VerticalAlignment.Top };
        view.Show(track, Array.Empty<InstrumentLitNotes.Lit>());
        return view;
    }

    [AvaloniaFact]
    public void SteadyPlaybackFrameAllocatesAlmostNothing()
    {
        var view = OpenPanel();
        var draw = new NullDrawContext();
        for (var warm = 0; warm < 20; warm++)
        {
            view.ShowPlayback(Notes, 1200 + warm * 0.5);
            view.Draw(draw, false);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < SteadyFrames; frame++)
        {
            view.ShowPlayback(Notes, 1210 + frame * 0.5);
            view.Draw(draw, false);
        }
        var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)SteadyFrames;

        Assert.True(perFrame <= MaxBytesPerSteadyFrame, $"A steady playback frame allocated {perFrame:F1} bytes; the ceiling is {MaxBytesPerSteadyFrame}.");
    }

    [Fact]
    public void FadeRepaintsAtMostThirtyTimesASecond()
    {
        Assert.False(InstrumentPanelView.FadeRepaintDue(lastRepaintMs: 0, nowMs: 10));
        Assert.True(InstrumentPanelView.FadeRepaintDue(lastRepaintMs: 0, nowMs: 34));
        Assert.True(InstrumentPanelView.FadeRepaintDue(lastRepaintMs: 100, nowMs: 50), "A seek back in song time repaints the fade.");
    }

    // Sounding 1000-1800 on string 0: fret 3 legato-slides to 5 (the glide ends at 1300), the merged 5 starts at 1400; next (2000) and upcoming (3000).
    private static NoteEvent[] SlidingNotes() => new NoteEvent[]
    {
        new() { OnsetMs = 0, DurationMs = 400, StringIndex = 1, Fret = 1, Midi = 62 },
        new()
        {
            OnsetMs = 1000, DurationMs = 800, StringIndex = 0, Fret = 3, Midi = 67, SlideToFret = 5, SlideStartMs = 1220, SlideEndMs = 1300,
            Continuations = new List<NoteContinuation> { new() { OnsetMs = 1400, EndMs = 1800, StringIndex = 0, Fret = 5 } },
        },
        new() { OnsetMs = 2000, DurationMs = 300, StringIndex = 2, Fret = 2, Midi = 64 },
        new() { OnsetMs = 3000, DurationMs = 300, StringIndex = 4, Fret = 5, Midi = 69 },
    };

    [AvaloniaFact]
    public void SteadyFrameWithASlidingNoteStaysUnderTheCeiling()
    {
        var view = OpenPanel();
        var draw = new NullDrawContext();
        var notes = SlidingNotes();
        for (var warm = 0; warm < 20; warm++)
        {
            view.ShowPlayback(notes, 1200 + warm * 0.5);
            view.Draw(draw, false);
        }

        // The frames cross the glide's end (1300) and the merged beat's onset (1400).
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < SteadyFrames; frame++)
        {
            view.ShowPlayback(notes, 1210 + frame * 0.75);
            view.Draw(draw, false);
        }
        var perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)SteadyFrames;

        Assert.True(perFrame <= MaxBytesPerSteadyFrame, $"A playback frame with a sliding note allocated {perFrame:F1} bytes; the ceiling is {MaxBytesPerSteadyFrame}.");
    }

    [AvaloniaFact]
    public void ASlidingNoteRepaintsAtItsLandingAndIsDrawnAtTheSlidToFret()
    {
        var view = OpenPanel();
        view.Measure(new Size(1300, 180));
        view.Arrange(new Rect(0, 0, 1300, 180));
        var notes = SlidingNotes();
        var layout = view.FretboardLayout();
        var origin = FretboardGeometryRules.PositionOfTab(layout, 0, 3);
        var target = FretboardGeometryRules.PositionOfTab(layout, 0, 5);
        bool Solid(InstrumentFretNumberTests.RecordingDrawContext d, UiPoint p) => d.Ellipses.Any(e => e.X == p.X && e.Y == p.Y && e.Fill?.A == 255);

        view.ShowPlayback(notes, 1250);   // inside the glide: still on the written fret
        var gliding = new InstrumentFretNumberTests.RecordingDrawContext();
        view.Draw(gliding, false);
        Assert.True(Solid(gliding, origin));
        Assert.False(Solid(gliding, target));

        var repaints = view.PlaybackRepaintCount;
        view.ShowPlayback(notes, 1301);   // the glide has ended: the same notes, a new fret, so the frame repaints
        Assert.Equal(repaints + 1, view.PlaybackRepaintCount);
        var landed = new InstrumentFretNumberTests.RecordingDrawContext();
        view.Draw(landed, false);
        Assert.True(Solid(landed, target));
        Assert.False(Solid(landed, origin));
    }
}
