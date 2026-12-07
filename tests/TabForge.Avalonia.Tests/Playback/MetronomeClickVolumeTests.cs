using System;
using System.Collections.Generic;
using TabForge.Audio;
using TabForge.Playback;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the click's loudness. Metronome volume (and the accent / regular levels it multiplies) reaches the click's velocity instead of
/// saturating at full velocity; the drum channel's level still lifts the click and the master knob still scales it.
/// Does not own: the click scheduling or the click sounds (PlaybackEngine.Scheduler.Output, ClickSoundPresets).
/// Tests: this class.
/// </summary>
public class MetronomeClickVolumeTests
{
    // The velocity Dispatch asks for: 127 x metronome volume x accent or regular level, as in PlaybackEngine.Scheduler.Output.
    private static int Requested(int metronomeVolume, int relative) => (int)Math.Round(127 * metronomeVolume / 100.0 * relative / 100.0);

    [Fact]
    public void ClickVelocityFollowsTheMetronomeVolume()
    {
        using var engine = new PlaybackEngine(new NullSink());
        var loud = engine.MetronomeVelocity(Requested(70, 100), 9);
        var quiet = engine.MetronomeVelocity(Requested(20, 100), 9);
        var regular = engine.MetronomeVelocity(Requested(70, 76), 9);
        // Before the fix the channel level was 100 / 127 in integer division (0), so every click came out at 127.
        Assert.True(quiet < loud, $"20% gave {quiet}, 70% gave {loud}: the metronome volume did not change the click");
        Assert.True(regular < loud, $"the regular click ({regular}) was not quieter than the accent ({loud})");
        Assert.InRange(quiet, 1, 40);
        Assert.InRange(loud, 100, 120);   // 89 lifted by the default drum-channel level (100 of 127)
    }

    /// <summary>A MIDI sink that drops every message; the test reads the computed velocity.</summary>
    private sealed class NullSink : IMidiOutput
    {
        public IReadOnlyList<MidiOutputDeviceInfo> Devices { get; } = Array.Empty<MidiOutputDeviceInfo>();
        public void Send(int deviceId, int status, int data1, int data2) { }
        public void ResetAll() { }
        public void Close() { }
        public void Dispose() { }
    }
}
