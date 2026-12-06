using TabForge.Audio.Contracts;

namespace TabForge.Models;

// Owns: how a track's mix points (Mix Table volume and pan, MIDI clip CC7 / CC10 points) follow its sliders: the trim the compiler, the live send and the
//   .gp export apply (MixTrim), and where the track's mix base (TrackModel.MixBaseVolume / MixBasePan) is set: at import, when the Mix Table writes a
//   point, and around a fader edit by the "Mix changes" setting.
// Does not own: emitting the points (ScoreToMidiCompiler), the live send (PlaybackEngine.Outgoing), the setting (AudioSettings.MixChanges).
// Tests: MixPointLevelsTests, VolPanLiveProbeTests.

/// <summary>
/// How a track's mix points are heard: the volume times <see cref="VolumeNumerator"/> / <see cref="VolumeDenominator"/> (the track's level over its
/// mix base, and its group's level), the pan moved by <see cref="Pan"/> (the track's pan from its mix base, its group's pan and the master pan).
/// </summary>
public readonly record struct MixTrim(int VolumeNumerator, int VolumeDenominator, int Pan)
{
    /// <summary>The value sent for a mix point of controller 7 (volume) or 10 (pan) written as <paramref name="raw"/>; other controllers unchanged.</summary>
    public int Apply(int controller, int raw) => controller switch
    {
        MidiCc.Volume => MidiLimits.Clamp((int)Math.Round(raw * (double)VolumeNumerator / VolumeDenominator)),
        MidiCc.Pan => MidiLimits.Clamp(raw + Pan),
        _ => raw,
    };
}

/// <summary>The one rule for a track's mix points against its sliders (see the brief "Mix changes follow the track sliders").</summary>
public static class MixPointLevels
{
    /// <summary>
    /// The trim of <paramref name="track"/>'s mix points: volume × track volume / <see cref="TrackModel.MixBaseVolume"/> × group level, pan + (track pan −
    /// <see cref="TrackModel.MixBasePan"/>) + group pan + master pan. With no base the points play as written (then only the group and master apply).
    /// </summary>
    public static MixTrim For(SongProject project, TrackModel track)
    {
        var levels = MixerGroups.LevelsFor(project, track);
        var scaled = track.MixBaseVolume is int volumeBase and > 0;
        var numerator = (scaled ? track.Volume : 1) * levels.Volume;
        var denominator = (scaled ? track.MixBaseVolume!.Value : 1) * 100;
        var pan = (track.MixBasePan is int panBase ? track.Pan - panBase : 0) + levels.Pan + project.Mixer.MasterPan;
        return new MixTrim(numerator, denominator, pan);
    }

    /// <summary>
    /// After an import: every track with volume or pan mix points (its own, a point for all tracks, or MIDI clip CC7 / CC10 points) and no base takes
    /// its level now as the base, so the points play as written and its sliders scale them. A track at volume 0 (a file that does all its levels in
    /// mix points) first takes its first volume point's level as its own.
    /// </summary>
    public static void SetAtImport(SongProject project)
    {
        var shared = HasSharedPoints(project);
        foreach (var track in project.Tracks)
        {
            if (track.MixBaseVolume is null && track.Volume == 0 && FirstVolume(project, track) is int first) track.Volume = first;
            SetBase(track, shared);
        }
    }

    /// <summary>The Mix Table wrote points: a track with points and no base takes its level now (a song from before 0.9.14 keeps its sound).</summary>
    public static void SetWhereMissing(SongProject project)
    {
        var shared = HasSharedPoints(project);
        foreach (var track in project.Tracks) SetBase(track, shared);
    }

    /// <summary>
    /// Runs a fader <paramref name="change"/> of <paramref name="track"/>'s volume or pan by the "Mix changes" setting. Following the sliders (default): a track
    /// whose points have no base yet takes its level before the change, so the move scales its points. Setting the level (Guitar Pro 5): the base moves with
    /// the level, so the points keep playing as written.
    /// </summary>
    public static void EditLevel(SongProject? project, TrackModel track, bool setsLevel, Action change)
    {
        if (!setsLevel && project is not null) SetBase(track, HasSharedPoints(project));
        change();
        if (!setsLevel) return;
        if (track.MixBaseVolume is not null) track.MixBaseVolume = track.Volume > 0 ? track.Volume : null;
        if (track.MixBasePan is not null) track.MixBasePan = track.Pan;
    }

    private static void SetBase(TrackModel track, bool sharedPoints)
    {
        if (track.MixBaseVolume is not null && track.MixBasePan is not null || !sharedPoints && !HasPoints(track)) return;
        if (track.Volume > 0) track.MixBaseVolume ??= track.Volume;
        track.MixBasePan ??= track.Pan;
    }

    /// <summary>True when <paramref name="track"/> has a volume or pan mix point of its own or a MIDI clip CC7 / CC10 point.</summary>
    private static bool HasPoints(TrackModel track) =>
        Cells(track).Any(c => IsLevelPoint(c.Mix)) || ClipPoints(track).Any(p => p.Controller is MidiCc.Volume or MidiCc.Pan);

    // A volume or pan point for all tracks plays on every track.
    private static bool HasSharedPoints(SongProject project) => project.Tracks.Any(t => Cells(t).Any(c => IsLevelPoint(c.Mix) && c.Mix!.AllTracks));

    private static bool IsLevelPoint(MixChange? mix) => mix is not null && (mix.Volume is not null || mix.Pan is not null);

    // The first volume point by bar (the track's own or one for all tracks), else its first clip CC7, as a 0..127 level (a step × 8, as the compiler plays it).
    private static int? FirstVolume(SongProject project, TrackModel track)
    {
        for (var bar = 0; bar < track.Measures.Count; bar++)
            foreach (var owner in project.Tracks.Where(t => bar < t.Measures.Count).OrderBy(t => t == track ? 0 : 1))
                foreach (var cell in owner.Measures[bar].Cells.Concat(owner.Measures[bar].Voice2Cells))
                    if (cell.Mix is { Volume: int step } m && (owner == track || m.AllTracks)) return MidiLimits.Clamp(step * 8);
        return ClipPoints(track).Where(p => p.Controller == MidiCc.Volume).OrderBy(p => p.StartSec).Select(p => (int?)MidiLimits.Clamp(p.Value)).FirstOrDefault();
    }

    private static IEnumerable<TabCell> Cells(TrackModel track) => track.Measures.SelectMany(m => m.Cells.Concat(m.Voice2Cells));

    private static IEnumerable<ClipController> ClipPoints(TrackModel track) =>
        track.AudioClips.Where(c => c.IsMidi && c.Controllers is not null).SelectMany(c => c.Controllers!);
}
