using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TabForge.Audio;
using TabForge.Playback;
using TabForge.Presets.FullDemoSong;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>Probe: a volume / pan change on a GM track while playing must reach the MIDI output (CC7 / CC10) at once. The engine half of each writer is the one PlaybackEngine.PushLiveChannelState; resume reads the live song itself.</summary>
public class VolPanLiveProbeTests
{
    [Fact]
    public void TrackListSliderCommitSendsCc7AndCc10WhilePlaying()
    {
        var (engine, song, output, channel) = Playing();
        using (engine)
        {
            song.Tracks[0].Volume = 0; song.Tracks[0].Pan = 0;   // what TimelineInputController.CommitSlider does
            engine.PushLiveChannelState(song);           // then the TrackLevelChanged handler (MainWindowEngineSync -> PushLiveMix -> SetMuteSolo) reaches the engine
            Thread.Sleep(500);
            var got = output.Take();
            engine.Stop();
            Assert.True(got.Contains((channel, 7, 0)) && got.Contains((channel, 10, 0)), "nothing reached the output: " + string.Join(",", got));
        }
    }

    [Fact]
    public void MixerPushSendsCc7AndCc10WhilePlaying()
    {
        var (engine, song, output, channel) = Playing();
        using (engine)
        {
            song.Tracks[0].Volume = 0; song.Tracks[0].Pan = 0;
            engine.SetMuteSolo(song);   // AvaloniaPlaybackSessions.PushLiveMix -> ApplyMuteSolo (the playback-engine half of the mixer push)
            Thread.Sleep(500);
            var got = output.Take();
            engine.Stop();
            Assert.True(got.Contains((channel, 7, 0)) && got.Contains((channel, 10, 0)), "nothing reached the output: " + string.Join(",", got));
        }
    }

    [Fact]
    public void ResumeAfterPauseUsesTheNewLevels()
    {
        var (engine, song, output, channel) = Playing();
        using (engine)
        {
            engine.Pause();
            song.Tracks[0].Volume = 0; song.Tracks[0].Pan = 0;
            output.Take();
            engine.Resume();
            Thread.Sleep(500);
            var got = output.Take();
            engine.Stop();
            Assert.True(got.Contains((channel, 7, 0)) && got.Contains((channel, 10, 0)), "resume kept the old levels: " + string.Join(",", got));
        }
    }

    [Theory]
    [InlineData(false)]   // seeked past the mix point: the point in force is the one sent
    [InlineData(true)]    // started after it: the point is chased into the channel setup
    public void ASliderCommitOnAnAutomatedTrackSendsTheTrimmedMixPoint(bool startAfter)
    {
        var (engine, song, output, channel) = PlayingAfterAMixPoint(startAfter);
        using (engine)
        {
            TabForge.Services.Tracks.TrackGroupEdits.ResetLevel(song, new[] { 0 }, TabForge.Services.Tracks.TrackLevel.Volume, 50);
            TabForge.Services.Tracks.TrackGroupEdits.ResetLevel(song, new[] { 0 }, TabForge.Services.Tracks.TrackLevel.Pan, 34);
            output.Take();
            engine.PushLiveChannelState(song);
            var got = output.TakeOnceSent(channel, 7, 10);
            engine.Stop();
            // The point is 13 of 16 (104) and pan 48, written at the track's level 100 / centre: the slider at half is heard as half of it, the pan 30 to the left.
            Assert.Equal(52, got.Last(c => c.Ch == channel && c.Cc == 7).Value);
            Assert.Equal(18, got.Last(c => c.Ch == channel && c.Cc == 10).Value);
        }
    }

    [Fact]
    public void SetTheLevelGuitarPro5StyleSendsTheSliderOverTheMixPointInForce()
    {
        var (engine, song, output, channel) = PlayingAfterAMixPoint(startAfter: false);
        using (engine)
        {
            engine.SetPreferences(p => p.MixChangesSetLevel = true);
            TabForge.Services.Tracks.TrackGroupEdits.ResetLevel(song, new[] { 0 }, TabForge.Services.Tracks.TrackLevel.Volume, 50, setsLevel: true);
            output.Take();
            engine.PushLiveChannelState(song);
            var got = output.TakeOnceSent(channel, 7, 10);
            var pan = got.LastOrDefault(c => c.Ch == channel && c.Cc == 10).Value;
            engine.Stop();
            Assert.Equal(50, got.Last(c => c.Ch == channel && c.Cc == 7).Value);   // the slider is heard at once, until the next mix point
            Assert.Equal(48, pan);   // the pan slider did not move: the mix point's pan stays in force
        }
    }

    // A two-track song at 400 bpm (a bar is 0.6 s) whose first track has a volume and pan mix point at bar 4 and its import base (100, centre), playing at bar 7.
    private static (PlaybackEngine, TabForge.Models.SongProject, Recorder, int) PlayingAfterAMixPoint(bool startAfter)
    {
        var song = new TabForge.Models.SongProject { Title = "T", Tempo = 400, TimeSignatureNumerator = 4, TimeSignatureDenominator = 4 };
        for (var t = 0; t < 2; t++)
        {
            song.Tracks.Add(new TabForge.Models.TrackModel
            {
                Name = "T" + t, Kind = TabForge.Models.TrackKind.Guitar, MidiChannel = t,
                StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 }, Measures = TabForge.Presets.TemplateFactory.Measures(16),
            });
            foreach (var m in song.Tracks[t].Measures)
                m.Cells = Enumerable.Range(0, 4).Select(_ => new TabForge.Models.TabCell { DurationDenominator = 4, Notes = { new TabForge.Models.TabNote { StringIndex = 0, Fret = 3, MidiValue = 67 } } }).ToList();
        }
        song.Tracks[0].Measures[4].Cells[0].Mix = new TabForge.Models.MixChange { Volume = 13, Pan = -2 };
        TabForge.Models.MixPointLevels.SetAtImport(song);
        var output = new Recorder();
        var engine = new PlaybackEngine(output);
        engine.Start(song, new PlaybackOptions { StartBar = startAfter ? 7 : 0 }, _ => { }, () => { });
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 15000 && !output.Any()) Thread.Sleep(50);
        if (!startAfter) engine.Seek(song, 7, 0);
        Thread.Sleep(1200);
        return (engine, song, output, ChannelAllocator.Assign(song)[0]);
    }

    private static (PlaybackEngine, TabForge.Models.SongProject, Recorder, int) Playing()
    {
        var song = FullDemoSongFactory.Create();
        var output = new Recorder();
        var engine = new PlaybackEngine(output);
        engine.Start(song, new PlaybackOptions(), _ => { }, () => { });
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 15000 && !output.Any()) Thread.Sleep(100);
        Thread.Sleep(400); output.Take();
        return (engine, song, output, ChannelAllocator.Assign(song)[0]);
    }

    private sealed class Recorder : IMidiOutput
    {
        private readonly List<(int Ch, int Cc, int Value)> _cc = new();
        private bool _any;
        public IReadOnlyList<MidiOutputDeviceInfo> Devices { get; } = Array.Empty<MidiOutputDeviceInfo>();
        public bool Any() { lock (_cc) return _any; }
        public void Send(int deviceId, int status, int data1, int data2)
        {
            lock (_cc) { _any = true; if ((status & 0xF0) == 0xB0 && (data1 == 7 || data1 == 10)) _cc.Add((status & 0x0F, data1, data2)); }
        }
        public List<(int Ch, int Cc, int Value)> Take() { lock (_cc) { var c = _cc.ToList(); _cc.Clear(); return c; } }

        /// <summary>Everything sent until each of <paramref name="ccs"/> arrived for the channel (then a short settle), up to 5 s: the sends come from the engine's output thread.</summary>
        public List<(int Ch, int Cc, int Value)> TakeOnceSent(int channel, params int[] ccs)
        {
            var got = new List<(int Ch, int Cc, int Value)>();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5000)
            {
                got.AddRange(Take());
                if (ccs.All(cc => got.Any(c => c.Ch == channel && c.Cc == cc))) { Thread.Sleep(100); got.AddRange(Take()); break; }
                Thread.Sleep(10);
            }
            return got;
        }
        public void ResetAll() { }
        public void Close() { }
        public void Dispose() { }
    }
}
