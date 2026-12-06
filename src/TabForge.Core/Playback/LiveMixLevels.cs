using TabForge.Audio.Contracts;
using TabForge.Models;

namespace TabForge.Playback;

// Owns: what the live mix push needs from the live song about mix points: each playing track's trim (MixPointLevels) and, for the Guitar Pro 5 style
//   "Mix changes" setting, which track's volume or pan moved since the last send.
// Does not own: the send (PlaybackEngine.ChannelState.cs), the rule (MixPointLevels).
// Tests: VolPanLiveProbeTests. Thread: owner (UI) thread only; the trims it builds are handed to the scheduler through one volatile reference.
internal sealed class LiveMixLevels
{
    private readonly Dictionary<Guid, (int Volume, int Pan)> _sent = new();

    /// <summary>The trim of every track of a timeline numbered by <paramref name="ids"/> (the live list order when empty); null for a track gone from the song.</summary>
    public static MixTrim?[] Trims(SongProject project, Guid[] ids)
    {
        var trims = new MixTrim?[ids.Length == 0 ? project.Tracks.Count : ids.Length];
        for (var i = 0; i < trims.Length; i++)
        {
            var track = ids.Length == 0 ? project.Tracks[i] : project.Tracks.FirstOrDefault(t => t.Id == ids[i]);
            if (track is not null) trims[i] = MixPointLevels.For(project, track);
        }
        return trims;
    }

    /// <summary>Remembers every track's volume and pan (after its group) as the levels a start sends.</summary>
    public void Remember(SongProject project)
    {
        _sent.Clear();
        foreach (var track in project.Tracks) _sent[track.Id] = (MixerGroups.Volume(project, track), MixerGroups.Pan(project, track));
    }

    /// <summary>The (track, controller 7 or 10) whose level moved since the last send; the new levels are remembered.</summary>
    public HashSet<(Guid Track, int Controller)> Moved(SongProject project)
    {
        var moved = new HashSet<(Guid, int)>();
        foreach (var track in project.Tracks)
        {
            var now = (Volume: MixerGroups.Volume(project, track), Pan: MixerGroups.Pan(project, track));
            if (_sent.TryGetValue(track.Id, out var before))
            {
                if (before.Volume != now.Volume) moved.Add((track.Id, MidiCc.Volume));
                if (before.Pan != now.Pan) moved.Add((track.Id, MidiCc.Pan));
            }
            _sent[track.Id] = now;
        }
        return moved;
    }
}
