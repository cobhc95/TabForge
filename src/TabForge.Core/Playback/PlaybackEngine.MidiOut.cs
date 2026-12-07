using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TabForge.Audio.Contracts;
using TabForge.Models;
using TempoMath = TabForge.Audio.Contracts.TempoMath;

namespace TabForge.Playback;

// Owns: the MIDI output side of playback: the device list, channel setup and its re-arm, panic, the output operation queue, the live note preview and raw live sends.
// Does not own: the scheduled event stream (PlaybackEngine.Scheduler.cs) or the port driver (MidiOutputPort.cs).
// Tests: MetronomeClickVolumeTests (the click velocity).

/// <summary>Everything the engine sends to the MIDI output: serialised output operations, channel setup, panic, live and preview notes, volume scaling.</summary>
public sealed partial class PlaybackEngine : IDisposable
{
    public IReadOnlyList<MidiOutputDeviceInfo> GetDevices() => _output.Devices;

    /// <summary>Sends every channel's program, volume and pan again at the next tick (a synth that was just created has none).</summary>
    public void RearmChannelSetup()
    {
        _rearm = true;
        _timer.Wake();
        // Not playing: nothing will consume the flag, so send the setup to the (new) synths now.
        if (_running) return;
        if (LiveProject is { } project) SendSetupFromProject(project);
        else if (Volatile.Read(ref _song)?.Timeline is { } timeline) lock (_outputGate) SendChannelSetupCore(timeline);
    }

    /// <summary>Stopped: compiles the song's channel setup from the live project and sends it.</summary>
    private void SendSetupFromProject(SongProject project)
    {
        lock (_gate)
        {
            var s = Volatile.Read(ref _song);
            Volatile.Write(ref _song, new SongState(s?.Timeline, project, null, s?.TrackIds ?? Array.Empty<Guid>()));
        }
        try
        {
            var opts = (_options ?? new PlaybackOptions()).Clone();
            opts.OutputDevices = GetDevices();   // the tracks' saved device names resolve against these (index fallback)
            opts.Metronome = false;
            opts.CountIn = false;
            opts.Loop = false;
            var timeline = MidiTimelineBuilder.Build(project, opts);
            timeline.TrackIds = project.Tracks.Select(t => t.Id).ToArray();   // numbered by the live song it was compiled from (Focus Track finds its tracks by these)
            lock (_outputGate) SendChannelSetupCore(timeline);
        }
        catch { } // swallow: playback path: no logging on this path
    }

    /// <summary>All notes off, on a background thread so a slow driver cannot freeze the UI.</summary>
    public void PanicAsync()
    {
        var timeline = _timeline;
        EnqueueOutputOperation(() =>
        {
            ReleaseHeldNotes(timeline);
            _output.ResetAll();
            ClearSoundingNotes();
            SendNeutralExpressionState(timeline);
        });
    }

    private void SendNeutralExpressionState(ScoreTimeline? timeline)
    {
        if (timeline is null) return;
        foreach (var e in timeline.ChannelSetup)
        {
            var kind = e.Status & 0xF0;
            if ((kind == MidiStatus.PitchBend && e.Data1 == 0 && e.Data2 == 64) ||
                (kind == MidiStatus.ControlChange && e.Data1 == MidiCc.Modulation && e.Data2 == 0))
                _output.Send(e.DeviceId, e.Status, e.Data1, e.Data2);
        }
    }

    /// <summary>
    /// Reset/setup operations are serialized in call order. Resume therefore cannot send setup
    /// before a queued pause reset and then have that reset erase the freshly armed channel state.
    /// </summary>
    private Task EnqueueOutputOperation(Action operation)
    {
        lock (_outputOperationGate)
        {
            var previous = _outputOperationTail;
            _outputOperationTail = Task.Run(() =>
            {
                try { previous.GetAwaiter().GetResult(); }
                catch { } // swallow: playback path: no logging on this path
                lock (_outputGate)
                {
                    try { operation(); }
                    catch { } // swallow: playback path: no logging on this path
                }
            });
            return _outputOperationTail;
        }
    }

    private void ResetAndSetup(ScoreTimeline timeline, int generation)
    {
        _activeMetronomeNotes.Clear();
        EnqueueOutputOperation(() =>
        {
            _output.ResetAll();
            ClearSoundingNotes();
            if (_running && generation == Volatile.Read(ref _generation) && !_paused)
                SendChannelSetupCore(timeline);
        }).GetAwaiter().GetResult();
    }

    // While playing, program / volume / pan changes need no all-notes-off: sounding notes keep playing and the next note uses the new sound.
    private void RearmChannelSetup(ScoreTimeline timeline, int generation)
    {
        EnqueueOutputOperation(() =>
        {
            if (_running && generation == Volatile.Read(ref _generation) && !_paused)
                SendChannelSetupCore(timeline);
        }).GetAwaiter().GetResult();
    }

    /// <summary>The master knob scales everything: channel volume (CC7) of every track, the metronome and note preview. Called by Outgoing only.</summary>
    private int MasterScaled(int status, int data1, int data2)
    {
        if ((status & 0xF0) != MidiStatus.ControlChange || data1 != MidiCc.Volume) return data2;
        var scaled = MidiLimits.Clamp((int)Math.Round(data2 * Volatile.Read(ref _masterVolume) / 100.0));
        Volatile.Write(ref _channelVolume[status & 0x0F], scaled);
        return scaled;
    }

    /// <summary>
    /// Metronome velocity. The click shares the drum channel, so it is lifted by that channel's current
    /// CC7 (the drum track's fader must not quieten the click), then scaled by master like everything else.
    /// </summary>
    internal int MetronomeVelocity(int velocity, int channel)
    {
        var master = Volatile.Read(ref _masterVolume) / 100.0;
        // A real division: int / int made every level below 127 zero, so each click hit full velocity whatever its volume.
        var channelLevel = Math.Max(8, Volatile.Read(ref _channelVolume[channel & 0x0F])) / (double)MidiLimits.Max;
        return MidiLimits.ClampVelocity((int)Math.Round(velocity * master / channelLevel));
    }

    private void SendChannelSetupCore(ScoreTimeline timeline)
    {
        foreach (var e in timeline.ChannelSetup) SendState(timeline, e);
    }

    // Preview notes: one token per (device, channel, pitch). A new preview of the same key retriggers (off, then on) and
    // makes the earlier note's pending off a no-op, so an old timer can never cut the newer note.
    private readonly Dictionary<(int Device, int Channel, int Note), long> _previewTokens = new();
    private long _previewSerial;

    public Task PreviewNoteAsync(int deviceId, int channel = 0, int program = 24, int note = 64, int ms = 350) =>
        PreviewCoreAsync(deviceId, channel, note, ms, _output.Send, program);

    private const int GmDrumChannel = 9;

    /// <summary>A Composer groove audition note on the built-in drum sound (see <see cref="IMidiOutput.SendDrumAudition"/>): no program change, no song track's route.</summary>
    public Task PreviewDrumNoteAsync(int deviceId, int note, int ms = 350) =>
        PreviewCoreAsync(deviceId, GmDrumChannel, note, ms, _output.SendDrumAudition, program: null);

    private async Task PreviewCoreAsync(int deviceId, int channel, int note, int ms, Action<int, int, int, int> send, int? program)
    {
        var ch = channel & 0x0F;
        var pitch = MidiLimits.Clamp(note);
        var key = (deviceId, ch, pitch);
        long token;
        lock (_outputGate)
        {
            token = ++_previewSerial;
            var retrigger = _previewTokens.ContainsKey(key);
            _previewTokens[key] = token;
            if (retrigger) send(deviceId, MidiStatus.NoteOff | ch, pitch, 0);
            if (program is { } p) _output.Send(deviceId, MidiStatus.ProgramChange | ch, MidiLimits.Clamp(p), 0);
            var velocity = MidiLimits.ClampVelocity((int)Math.Round(100 * Volatile.Read(ref _masterVolume) / 100.0));
            send(deviceId, MidiStatus.NoteOn | ch, pitch, velocity);
        }
        try { await Task.Delay(Math.Clamp(ms, 60, 8000)).ConfigureAwait(false); }
        finally
        {
            lock (_outputGate)
                if (_previewTokens.TryGetValue(key, out var current) && current == token)
                {
                    _previewTokens.Remove(key);
                    send(deviceId, MidiStatus.NoteOff | ch, pitch, 0);
                }
        }
    }

    /// <summary>MIDI input monitoring: one message straight out (see <see cref="IMidiOutput.SendLive"/>).</summary>
    public void SendLive(int deviceId, int status, int data1, int data2)
    {
        lock (_outputGate) _output.SendLive(deviceId, status, data1, data2);
    }

    public void PreviewNote(int deviceId, int channel, int program, int note, int ms = 300) =>
        _ = PreviewNoteAsync(deviceId, channel, program, note, ms);
}
