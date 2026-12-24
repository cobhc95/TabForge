using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Transport;
using TabForge.Avalonia.Views;
using TabForge.Models;
using TabForge.Playback;
using TabForge.Presets;
using TabForge.Score;
using TabForge.Services.Music;
using TabForge.Services.Timeline;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the playhead placed off the grid while snapping is off (a click, the ruler menu, the engine's start and seek there) and the timeline zoom that keeps the playhead in place.
/// Does not own: the zoom's frames and settle (TimelineZoomPerfTests), the bar seek with snapping on (ArrangementSeekTests).
/// Tests: ArrangementView, TimelineInputController, PlaybackTransport.SeekExact, PlaybackEngine.SeekExact.
/// </summary>
[Collection(TimingCollection.Name)]   // one test pumps a wall-clock engine
public class FreePlayheadTests
{
    private sealed class Rig : IDisposable
    {
        public readonly SongProject Song = DemoSongFactory.Create();
        public readonly AvaloniaPlaybackSessionTests.FakeEngine Engine = new();
        public readonly ContextMenuHost Menus = new();
        public readonly AvaloniaPlaybackSession Session;
        public readonly ArrangementView View;
        public readonly Window Window;
        public TimelineView Timeline => View.Timeline;
        public ScrollViewer Sideways => Timeline.GetVisualAncestors().OfType<ScrollViewer>().First();
        public double OnScreen => Timeline.PlayheadX() - Sideways.Offset.X;

        public Rig(bool snap)
        {
            var doc = new ScorePreviewEditor.PreviewDocument(Song);
            Session = new AvaloniaPlaybackSession(Engine, new AvaloniaPlaybackSessionTests.FakeUiThread(), () => Song);
            View = new ArrangementView(Song, doc, Menus);
            View.Show(doc);
            View.BindPlayback(Session);
            View.Transport.Snap.Enabled = snap;
            Window = new Window { Width = 1300, Height = 400, Content = View };
            Window.Show();
            Window.UpdateLayout();
        }

        public void Click(double x)
        {
            var at = Timeline.TranslatePoint(new Point(x, TimelineView.RulerHeight / 2), Window)!.Value;
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
        }

        public void Dispose() { Window.Close(); Session.Dispose(); }
    }

    [AvaloniaFact]
    public void WithSnappingOffAClickPutsThePlayheadUnderThePointer()
    {
        using var rig = new Rig(snap: false);
        var x = rig.Timeline.BarX(3) + (rig.Timeline.BarX(4) - rig.Timeline.BarX(3)) * 0.37;
        rig.Click(x);
        Assert.Equal(3, rig.Session.Transport.PlayheadBar);
        Assert.Equal(x, rig.Timeline.PlayheadX(), 1);
        rig.Session.PlayOrPause();
        Assert.Equal(3, rig.Engine.LastOptions!.StartBar);
        Assert.Equal(0.37, rig.Engine.LastOptions.StartBarFraction!.Value, 2);
    }

    [AvaloniaFact]
    public void WithSnappingOnAClickGoesToTheStartOfTheBar()
    {
        using var rig = new Rig(snap: true);
        rig.Click(rig.Timeline.BarX(3) + (rig.Timeline.BarX(4) - rig.Timeline.BarX(3)) * 0.37);
        Assert.Equal(rig.Timeline.BarX(3), rig.Timeline.PlayheadX(), 6);
        rig.Session.PlayOrPause();
        Assert.Null(rig.Engine.LastOptions!.StartBarFraction);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMenuMovesThePlayheadToTheClickedPointOnlyWithSnappingOff(bool snap)
    {
        using var rig = new Rig(snap);
        var x = rig.Timeline.BarX(2) + (rig.Timeline.BarX(3) - rig.Timeline.BarX(2)) * 0.6;
        _ = ContextMenuRows.TimelineAt(rig.Timeline, new Point(x, TimelineView.RulerHeight / 2)).ToList();
        rig.Menus.MovePlayheadToClick();
        Assert.Equal(snap ? rig.Timeline.BarX(2) : x, rig.Timeline.PlayheadX(), 3);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ZoomKeepsThePlayheadInPlaceWhereverThePointerIs(bool playing)
    {
        using var rig = new Rig(snap: false);
        rig.Click(rig.Timeline.BarX(4) + 7);
        if (playing) rig.Session.PlayOrPause();
        var before = rig.OnScreen;
        for (var step = 0; step < 40; step++)
        {
            rig.View.SetTimelineZoom(rig.Timeline.ZoomFactor * 1.2, 900);
            Assert.Equal(before, rig.OnScreen, 0);
        }
        Assert.True(rig.Timeline.ZoomFactor > 100);
    }

    [AvaloniaFact]
    public void ZoomBringsAPlayheadOutsideTheViewToTheMiddle()
    {
        using var rig = new Rig(snap: false);
        rig.View.SetTimelineZoom(8);
        rig.Session.SeekExact(12, 0.3);
        rig.Sideways.Offset = default;
        rig.Sideways.UpdateLayout();
        rig.View.SetTimelineZoom(20, 100);
        Assert.Equal(rig.Sideways.Viewport.Width / 2, rig.OnScreen, 0);
    }

    [AvaloniaFact]
    public void AfterAStopZoomStaysOnThePointTheSongStartsFrom()
    {
        using var rig = new Rig(snap: false);
        rig.Click(rig.Timeline.BarX(4) + 7);
        var before = rig.OnScreen;
        rig.Session.PlayOrPause();
        rig.Session.Stop();
        rig.View.SetTimelineZoom(6, 900);
        var (bar, fraction) = rig.Session.StartPoint!.Value;
        Assert.Equal(before, rig.Timeline.XAt(bar, fraction) - rig.Sideways.Offset.X, 0);
    }

    [Fact]
    public void ASeekToACellForgetsTheExactPoint()
    {
        var song = DemoSongFactory.Create();
        using var transport = new PlaybackTransport(new AvaloniaPlaybackSessionTests.FakeEngine());
        transport.SeekExact(song, 2, 0.41);
        Assert.Equal(0.41, transport.SeekFraction);
        transport.Seek(song, 2, 0);
        Assert.Null(transport.SeekFraction);
    }

    [Fact]
    public void TheCompiledSongStartsAtTheExactPointAndSkipsOnlyWhatIsBeforeIt()
    {
        var song = DemoSongFactory.Create();
        var whole = new ScoreToMidiCompiler(song, new PlaybackOptions { StartBar = 2 }).Build();
        var exact = new ScoreToMidiCompiler(song, new PlaybackOptions { StartBar = 2, StartBarFraction = 0.41 }).Build();
        var point = exact.Bars[0].MsAtFraction(0.41);
        Assert.Equal(point, exact.PlayFromMs, 3);
        int Notes(ScoreTimeline t, Func<double, bool> at) => t.Events.Count(e => e.IsNoteOn && !e.IsMetronome && !e.IsSetup && at(e.TimeMs));
        Assert.True(Notes(whole, ms => ms < point - 1) > 0);
        Assert.Equal(0, Notes(exact, ms => ms < point - 1));
        Assert.Equal(Notes(whole, ms => ms >= point + 1), Notes(exact, ms => ms >= point + 1));
    }

    private sealed class SilentOutput : IMidiOutput
    {
        public IReadOnlyList<MidiOutputDeviceInfo> Devices { get; } = Array.Empty<MidiOutputDeviceInfo>();
        public void Send(int deviceId, int status, int data1, int data2) { }
        public void ResetAll() { }
        public void Close() { }
        public void Dispose() { }
    }

    [Fact]
    public void TheRealEngineStartsAndSeeksToTheExactPoint()
    {
        var song = DemoSongFactory.Create();
        using var engine = new PlaybackEngine(new SilentOutput());
        engine.Start(song, new PlaybackOptions { StartBar = 1, StartBarFraction = 0.63, LoopEndBar = song.Tracks.Max(t => t.Measures.Count) - 1 }, _ => { }, () => { }, startPaused: true);
        AssertAt(engine, 1, 0.63);
        engine.SeekExact(song, 3, (int)(0.29 * MusicTime.BarSlots(song, 3)), 0.29);   // the playing schedule holds that bar
        AssertAt(engine, 3, 0.29);
        engine.SeekExact(song, 0, 0, 0.03);                                            // before its start: compiled afresh
        AssertAt(engine, 0, 0.03);
        engine.Stop();
    }

    private static void AssertAt(PlaybackEngine engine, int bar, double fraction)
    {
        var watch = Stopwatch.StartNew();
        PlaybackPosition at;
        do { Thread.Sleep(20); at = engine.Playhead(); } while ((at.Bar != bar || Math.Abs(at.BarFraction - fraction) > 0.001) && watch.ElapsedMilliseconds < 3000);
        Thread.Sleep(150);   // and it stays there once the scheduler has taken the seek
        at = engine.Playhead();
        Assert.Equal(bar, at.Bar);
        Assert.Equal(fraction, at.BarFraction, 3);
    }
}
