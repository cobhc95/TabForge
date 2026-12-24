using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using TabForge.Audio;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Presets;
using TabForge.Services.Clips;
using TabForge.Services.Media;
using TabForge.Services.Settings;
using TabForge.Services.Timeline;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the timeline zoomed in to the audio: single milliseconds are several pixels wide, the view never jumps to and fro however few bars it shows, an edge goes
/// exactly where it is put, a few milliseconds can be cut off, the ruler's time steps, and the fine outline (its levels, its length and its memory).
/// Tests: TimelineZoomRules, ArrangementFollowRules, TimelineClipSnap, ClipTrim, ClipSplitGlue, TimelineView.RulerDetail, WaveDetail.
/// </summary>
public class TimelineDeepZoomTests
{
    [AvaloniaFact]
    public void AMillisecondIsSeveralPixelsWideAtTheDeepestZoom()
    {
        var view = new TimelineView(DemoSongFactory.Create()) { ZoomFactor = TimelineZoomRules.MaxFactor };
        Assert.True(view.XOfSeconds(1.001) - view.XOfSeconds(1.0) > 4);
        Assert.Equal(1.0005, view.SecondsOfX(view.XOfSeconds(1.0005)), 6);
    }

    /// <summary>From any bar in view and any number of visible bars, following the same bar settles after one page and keeps the bar in view.</summary>
    [Fact]
    public void FollowingABarNeverPagesBackAndForth()
    {
        const double viewport = 800, songBars = 400;
        foreach (var barWidth in new[] { 7.5, 30, 45, 60, 61.5, 72, 90, 120, 180, 240, 390, 420, 900, 15360 })
            for (var bar = 30; bar < 30 + viewport / barWidth + 1; bar++)
                foreach (var start in new[] { 0, 0.3, 0.7 })
                {
                    var offset = (30 + start) * barWidth;
                    int BarAt(double x) => (int)(x / barWidth);
                    if (bar > BarAt(offset + viewport - 1)) continue;
                    var seen = new List<double> { offset };
                    for (var i = 0; i < 6; i++)
                    {
                        offset = ArrangementFollowRules.PagedOffsetForEdgeBar(bar, BarAt(offset), BarAt(offset + viewport - 1), offset, viewport, songBars * barWidth - viewport);
                        seen.Add(offset);
                    }
                    Assert.True(seen.Distinct().Count() <= 2, $"bar {bar} of {barWidth} px from {start}: {string.Join(" ", seen)}");
                    Assert.InRange(bar, BarAt(offset), BarAt(offset + viewport - 1));
                }
    }

    [AvaloniaTheory]
    [InlineData(4, true)]
    [InlineData(256, false)]
    public void ZoomedInToTheAudioAFarGridLineNoLongerPullsAnEdge(double zoom, bool pulled)
    {
        var view = new TimelineView(DemoSongFactory.Create()) { ZoomFactor = zoom, Snap = new SnapSettings() };
        var x = view.BarX(1) + (view.BarX(2) - view.BarX(1)) * 0.3;
        Assert.Equal(pulled, Math.Abs(TimelineClipSnap.SnapX(view, x, null, false, out _) - x) > 1);
        Assert.Equal(view.BarX(1), TimelineClipSnap.SnapX(view, view.BarX(1) + 5, null, false, out _), 6);   // a line close by still catches it
    }

    [Fact]
    public void AFewMillisecondsCanBeCutOffAClip()
    {
        var clip = new AudioClip { File = "a.wav", StartSec = 2, SourceLengthSec = 3, FileLengthSec = 3 };
        ClipTrim.TrimStart(clip, (2, 0, 3), 2.004);
        Assert.Equal((2.004, 0.004, 2.996), (Math.Round(clip.StartSec, 6), Math.Round(clip.OffsetSec, 6), Math.Round(clip.SourceLengthSec, 6)));
        Assert.True(ClipSplitGlue.MinPieceSec <= 0.002 && ClipTrim.MinSourceSec <= 0.002);
    }

    [Theory]
    [InlineData(60, 2, 19.812, "0:20")]
    [InlineData(400, 0.2, 19.812, "0:19.8")]
    [InlineData(7680, 0.02, 79.8123, "1:19.81")]
    [InlineData(100000, 0.001, 59.9996, "1:00.000")]
    public void TheRulerNamesTimesInStepsThatFit(double pixelsPerSecond, double step, double seconds, string label)
    {
        Assert.Equal(step, TimelineView.TimeStepFor(pixelsPerSecond));
        Assert.Equal(label, TimelineView.TimeLabel(seconds, step));
    }

    private sealed class LocalFiles : IMediaFileSystem
    {
        public DriveType DriveTypeOf(string root) => DriveType.Fixed;
        public string? FinalPathOf(string fullPath) => File.Exists(fullPath) ? fullPath : null;
    }

    private sealed class Tone(int rate, double seconds) : IMediaSource
    {
        private long _at;
        public int SampleRate => rate;
        public int Channels => 2;
        public double TotalSeconds => seconds;
        public int Read(float[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count / 2, (long)(seconds * rate) - _at);
            // Silence, then from 4 ms on a tone whose upper half is louder than its lower.
            for (var i = 0; i < n; i++, _at++)
            {
                var wave = _at < rate * 0.004 ? 0 : Math.Sin(2 * Math.PI * 100 * _at / rate);
                buffer[offset + 2 * i] = (float)(wave > 0 ? wave * 0.8 : wave * 0.2);
                buffer[offset + 2 * i + 1] = 0;
            }
            return n * 2;
        }
        public void Dispose() { }
    }

    [Theory]
    [InlineData(44100, 3)]
    [InlineData(22050, 3)]
    [InlineData(48000, 900)]
    public void TheFineOutlineKeepsTimeLevelsAndMemory(int rate, double seconds)
    {
        var detail = WaveDetail.Read(new Tone(rate, seconds), 7200, TimeSpan.FromMinutes(1), CancellationToken.None)!;
        Assert.Equal(seconds, detail.Count * detail.SecondsPerStep, 2);
        Assert.True(detail.Bytes <= 17 << 20);
        Assert.Equal((0f, 0f), detail.Range(0, (int)(0.0035 / detail.SecondsPerStep)));
        var (high, low) = detail.Range((int)(0.01 / detail.SecondsPerStep), (int)(0.03 / detail.SecondsPerStep));
        Assert.Equal((0.8, -0.2), (Math.Round(high, 2), Math.Round(low, 2)));
    }

    [AvaloniaFact]
    public void AZoomedInTimelineReadsTheFineOutlineOnceAndAnOverviewNever()
    {
        var savedFiles = MediaPathPolicy.FileSystem;
        var service = new WaveformService();
        var opened = 0;
        var folder = Directory.CreateTempSubdirectory("tf-deep-");
        var file = Path.Combine(folder.FullName, "a.wav");
        try
        {
            File.WriteAllBytes(file, new byte[64]);
            MediaPathPolicy.FileSystem = new LocalFiles();
            service.OpenOverride = _ => { opened++; return new Tone(44100, 3); };
            var view = new TimelineView(DemoSongFactory.Create(), waveforms: service);
            var clip = new AudioClip { File = file, SourceLengthSec = 3, FileLengthSec = 3 };
            void Draw(double width) => view.Waveforms.Draw(new NullDrawContext(), clip, new global::Avalonia.Rect(0, 0, width, 50), default, 1);
            Draw(200);
            Assert.True(service.WaitIdle(5000));
            Draw(200);
            Assert.True(service.WaitIdle(5000));
            Assert.Equal(1, opened);
            for (var i = 0; i < 5; i++) { Draw(3000); Assert.True(service.WaitIdle(5000)); }
            Assert.Equal(2, opened);
            Assert.NotNull(service.GetDetail(file, view.Media));
        }
        finally { MediaPathPolicy.FileSystem = savedFiles; service.Dispose(); folder.Delete(true); }
    }
}
