using TabForge.Audio.Contracts;
using TabForge.Models;

namespace TabForge.Playback;

// Owns: replaying the mix points of the skipped bars and the lane (clip controller) points before the start into the channel setup.
// Does not own: emitting mix points in the performed range (EmitMix) or lane points in range (ScoreToMidiCompiler.Clips).
// Tests: TestMixPointsSurviveSeek, TabForge.Avalonia.Tests.PianoRollControllerTests.
internal sealed partial class ScoreToMidiCompiler
{
    private bool _chasing;
    // The chased value per message, and the mix point's written value when it is a trimmed volume or pan (-1 otherwise; see ScoreEvent.MixRaw).
    private readonly Dictionary<(int Track, int Channel, int Status, int Data1), (int Value, int MixRaw)> _chased = new();

    /// <summary>
    /// Folds the mix points of the performances before the start position (the same start rule as
    /// <see cref="PlaybackOrder"/>) into the chase. A ramp counts as finished (its target), the same state continuous
    /// playback has once the ramp is over.
    /// </summary>
    private void ChaseBarsBeforeStart()
    {
        var full = PlaybackOrder.Build(_project, new PlaybackOptions { RepeatExpansion = _opt.RepeatExpansion });
        var cut = PlaybackOrder.StartIndex(full, _opt.StartBar, _opt.StartOccurrence);
        if (cut <= 0) return;
        _timeline.StartedAfterMixPoints = true;
        foreach (var bar in full.Take(cut))
            foreach (var track in _players)
            {
                if (track.IsAudio || bar >= track.Measures.Count) continue;
                var index = _project.Tracks.IndexOf(track);
                var m = track.Measures[bar];
                var source = m.SimileOneBar && bar > 0 ? bar - 1 : m.SimileTwoBar && bar > 1 ? bar - 2 : bar;
                var measure = track.Measures[source];
                foreach (var cells in new[] { measure.Cells, measure.Voice2Cells })
                    foreach (var cell in cells)
                        if (cell.Mix is { IsEmpty: false } mix) ChaseMix(mix, index);
            }
    }

    private void ChaseMix(MixChange mix, int trackIndex)
    {
        _chasing = true;
        try { EmitMix(mix, trackIndex, 0, 0); }
        finally { _chasing = false; }
    }

    private void RecordChase(int channel, int statusBase, int data1, int data2, int trackIndex, int mixRaw = -1) =>
        _chased[(trackIndex, channel, statusBase, statusBase is MidiStatus.ProgramChange or MidiStatus.ChannelPressure or MidiStatus.PitchBend ? 0 : data1)] = (statusBase switch
        {
            MidiStatus.ProgramChange or MidiStatus.ChannelPressure => data1,   // one-data-byte messages: the program or pressure is the chase value
            MidiStatus.PitchBend => (data2 << 7) | (data1 & 0x7F),   // pitch bend chases as one 14-bit value
            _ => data2,
        }, mixRaw);

    /// <summary>Writes the chased state over the base channel setup (appended to the setup when it has no such message, before any note is emitted).</summary>
    private void ApplyChase()
    {
        foreach (var ((track, channel, status, data1), (value, mixRaw)) in _chased)
        {
            var e = _timeline.ChannelSetup.FirstOrDefault(s => s.TrackIndex == track && s.Channel == channel
                && (s.Status & 0xF0) == status && (status is MidiStatus.ProgramChange or MidiStatus.ChannelPressure or MidiStatus.PitchBend || s.Data1 == data1));
            if (e is null)
            {
                var device = track >= 0 && track < _project.Tracks.Count ? OutputDeviceOf(_project.Tracks[track]) : -1;
                e = new ScoreEvent
                {
                    TimeMs = _timeline.PlayFromMs, DeviceId = device, Channel = channel, Status = status | (channel & 0x0F),
                    Data1 = status is MidiStatus.ProgramChange or MidiStatus.ChannelPressure ? value : status == MidiStatus.PitchBend ? value & 0x7F : data1,
                    Data2 = status is MidiStatus.ProgramChange or MidiStatus.ChannelPressure ? 0 : status == MidiStatus.PitchBend ? (value >> 7) & 0x7F : value,
                    TrackIndex = track, IsSetup = true
                };
                _timeline.Events.Add(e);
                _timeline.ChannelSetup.Add(e);
            }
            else if (status == MidiStatus.ProgramChange || status == MidiStatus.ChannelPressure) e.Data1 = value;
            else if (status == MidiStatus.PitchBend) { e.Data1 = value & 0x7F; e.Data2 = (value >> 7) & 0x7F; }
            else e.Data2 = value;
            e.IsChased = true;
            e.MixRaw = mixRaw;
        }
    }
}
