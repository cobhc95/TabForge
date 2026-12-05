using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using TabForge.Playback;
using TabForge.Presets.FullDemoSong;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the playing snapshot releases its decoded song copy once unused and on Stop, and what playback reads afterwards (loop bounds, track ids,
///     the edit diff, a seek's compile) is still right: the facts kept from the first decode, or a decode equal to the first.
/// Does not own: the copy's isolation from the live song (PlaybackSnapshotIsolationTests) or its cost (SongSnapshotCostTests).
/// Tests: this class.
/// </summary>
[Collection(TimingCollection.Name)]
public class PlaybackSongCopyReleaseTests
{
    private readonly ITestOutputHelper _output;

    public PlaybackSongCopyReleaseTests(ITestOutputHelper output) => _output = output;

    private sealed class Sink : IMidiOutput
    {
        public IReadOnlyList<MidiOutputDeviceInfo> Devices { get; } = Array.Empty<MidiOutputDeviceInfo>();
        public void Send(int deviceId, int status, int data1, int data2) { }
        public void ResetAll() { }
        public void Close() { }
        public void Dispose() { }
    }

    private static long Signature(ScoreTimeline timeline)
    {
        long hash = timeline.Events.Count;
        foreach (var e in timeline.Events) hash = unchecked(hash * 31 + (long)(e.TimeMs * 8) + e.Status * 7 + e.Data1 * 13 + e.Data2 * 17 + e.TrackIndex);
        return hash;
    }

    private static bool WaitFor(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 10_000) return false;
            Thread.Sleep(5);
        }
        return true;
    }

    [Fact]
    public void ThePlayingCopyIsReleasedWhenUnusedAndLoopBoundsEditDiffAndSeekStayRight()
    {
        var song = FullDemoSongFactory.Create();
        var bars = song.Tracks.Max(t => t.Measures.Count);
        var reference = SongSnapshot.Take(song);
        _ = reference.Song;   // decoded, never released: the answers before the change
        using var engine = new PlaybackEngine(new Sink());
        engine.SeekRebuild.CopyReleaseAfterMs = 20;
        var options = new PlaybackOptions { Loop = true, LoopStartBar = 1, LoopEndBar = bars - 2 };
        engine.Start(song, options, _ => { }, () => { });
        var playing = engine.PublishedSnapshot!;
        Assert.True(WaitFor(() => !playing.HoldsCopy), "the scheduler released the unused copy");

        // Loop bounds and track ids come from the facts: no decode, and the same values as the decoded copy gives.
        var timeline = engine.Timeline!;
        IScoreQuery query = playing;
        Assert.Equal(PlaybackOrder.LoopBounds(timeline, reference.Song, options), query.LoopBounds(timeline, options));
        Assert.Equal(reference.Song.Tracks.Select(t => t.Id).ToArray(), query.TrackIds);
        Assert.Same(query.TrackIds, query.TrackIds);
        Assert.False(playing.HoldsCopy, "loop bounds and track ids never decode");
        engine.SetLoop(false);
        engine.SetLoop(true);
        var (_, endMs, _) = PlaybackOrder.LoopBounds(timeline, reference.Song, options);
        Assert.True(WaitFor(() => Math.Abs(engine.LoopBoundsHold.Hold(double.MaxValue, looping: true, wrapped: false) - (endMs - LoopPlayheadHold.EndHoldMs)) < 1e-6),
            "the loop toggled on a released copy holds the playhead within the same bounds");

        // A seek's compile from the released copy decodes it again, equal to a fresh copy's compile.
        var seekOptions = new PlaybackOptions { StartBar = 2 };
        Assert.Equal(Signature(SongSnapshot.Take(song).Compile(seekOptions, out _)), Signature(playing.Compile(seekOptions, out _)));
        Assert.True(engine.IsPlaying);

        // The edit diff reads the kept facts: the same answer as the decoded copy for a mixer-only change and a capo change.
        Assert.True(WaitFor(() => !playing.HoldsCopy));
        song.Tracks[0].Volume = (song.Tracks[0].Volume + 17) % 100;
        var afterMix = SongSnapshot.Take(song);
        Assert.Equal(PlaybackEditDiff.SoundChanged(reference, afterMix, song), PlaybackEditDiff.SoundChanged(playing, afterMix, song));
        song.Tracks[0].Capo += 1;
        var afterCapo = SongSnapshot.Take(song);
        Assert.True(PlaybackEditDiff.SoundChanged(reference, afterCapo, song));
        Assert.True(PlaybackEditDiff.SoundChanged(playing, afterCapo, song));
        engine.Stop();
    }

    [Fact]
    public void ARestartKeepsTheCopyAndStopReleasesItAndThePlayAfterwardsDecodesAnEqualSong()
    {
        var song = FullDemoSongFactory.Create();
        using var engine = new PlaybackEngine(new Sink());
        engine.SeekRebuild.CopyReleaseAfterMs = long.MaxValue / 2;   // only Stop releases here
        var options = new PlaybackOptions { StartBar = 4 };
        engine.Start(song, options, _ => { }, () => { });
        var playing = engine.PublishedSnapshot!;
        var first = Signature(engine.Timeline!);
        Thread.Sleep(30);
        Assert.True(playing.HoldsCopy, "the copy is kept while in use");
        Assert.Equal(1, playing.Decodes);

        // A start while playing (a restart) stops on its way and compiles the same snapshot: no release, no second decode.
        engine.Start(song, options, _ => { }, () => { });
        Assert.Same(playing, engine.PublishedSnapshot);
        Assert.True(playing.HoldsCopy, "a restart keeps the copy");
        Assert.Equal(1, playing.Decodes);

        engine.Stop();
        Assert.False(playing.HoldsCopy, "Stop released the copy");

        // Play after Stop on the unchanged song reuses the cached snapshot and decodes it again: the same schedule as the first start.
        engine.Start(song, options, _ => { }, () => { });
        Assert.Same(playing, engine.PublishedSnapshot);
        Assert.Equal(2, playing.Decodes);
        Assert.Equal(first, Signature(engine.Timeline!));
        engine.Stop();
    }

    [Fact]
    public void TheDecodeOfTheDemoSongIsMeasured()
    {
        var song = FullDemoSongFactory.Create();
        _ = SongSnapshot.Take(song).Song;   // warm-up: JIT of the decoder
        var snapshot = SongSnapshot.Take(song);
        var clock = Stopwatch.StartNew();
        _ = snapshot.Song;
        var firstMs = clock.Elapsed.TotalMilliseconds;
        snapshot.ReleaseCopy();
        clock.Restart();
        _ = snapshot.Song;
        _output.WriteLine($"demo song decode (the cost of Play after Stop): {firstMs:F2} ms, again after a release {clock.Elapsed.TotalMilliseconds:F2} ms");
        Assert.Equal(2, snapshot.Decodes);
    }
}
