using System.Security.Cryptography;
using System.Text.Json;
using TabForge.Audio.Contracts;
using TabForge.Models;
using TabForge.Plugins;
using TabForge.Services.Files;

namespace TabForge.Services.Project;

// Owns: the small TabForge audio data file kept beside a clean .gp file (mixer groups, sound sources, FX chains).
// Does not own: the .gp format itself (GuitarProExporter) and plug-in state storage.
// Tests: TestMalformedInputFuzz.
/// <summary>
/// The TabForge audio data of a song (mixer groups, each track's sound source, mixer group and FX chain) in a
/// small file beside a clean Guitar Pro file: "song.gp" + "song.tfaudio". The .gp stays exactly what Guitar Pro
/// expects; TabForge re-applies this file when it opens the .gp, so edits made later in Guitar Pro are kept.
/// Untrusted input: bounded read, validated like a project.
/// </summary>
public static class AudioDataFile
{
    public const string Extension = ".tfaudio";
    /// <summary>The one size limit of a .tfaudio, for writing and reading alike (a file TabForge writes can always be read back).</summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, MaxDepth = 32, TypeInfoResolver = SongJsonContext.Default };

    public sealed class TrackAudio
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        /// <summary>The track's stable id (TrackModel.Id, "N") when saved: routing links inside rigs refer to it. "" in older files.</summary>
        public string Id { get; set; } = "";
        public string SoundSource { get; set; } = SoundSources.Midi;
        public bool MidiSound { get; set; } = true;
        /// <summary>The user's own GM choice (ticked or unticked by hand); missing in older files, where GM follows the instrument.</summary>
        public bool MidiSoundManualOn { get; set; }
        public bool MidiSoundManualOff { get; set; }
        public string? MixerGroup { get; set; }
        /// <summary>The track's own volume / pan (0-127), before any group offset. The .gp beside it holds these with the group baked in
        /// (and rounded to the standard 0..16 scale), so they are restored from here. Null in FormatVersion 1 files.</summary>
        public int? Volume { get; set; }
        public int? Pan { get; set; }
        public RigPreset Rig { get; set; } = new();
        public List<AudioClip> AudioClips { get; set; } = new();
        public List<ClipLane> Lanes { get; set; } = new();
    }

    public sealed class Contents
    {
        /// <summary>1: no per-track volume/pan (the mixer group is baked into the .gp's track volume/pan and is un-baked on apply).
        /// 2: each track carries its own volume/pan, restored exactly. 3 (0.9.14): as 2, and the .gp's volume and pan changes are written as heard
        /// (trimmed by the track's sliders and group), so the base the import gives them stays; a 2 file's changes are as written and keep their level.</summary>
        public int FormatVersion { get; set; } = 1;
        /// <summary>SHA-256 (hex) of the .gp bytes this file was saved with; "" in older files.</summary>
        public string GpSha256 { get; set; } = "";
        public MixerSettings Mixer { get; set; } = new();
        public List<TrackAudio> Tracks { get; set; } = new();
    }

    public static string PathFor(string gpPath) => Path.ChangeExtension(gpPath, Extension);

    /// <summary>
    /// The file's bytes for <paramref name="project"/>, paired with the .gp whose bytes hash to <paramref name="gpSha256"/>.
    /// Throws <see cref="InvalidDataException"/> (naming the largest plug-in states) when the result is over <see cref="MaxBytes"/>,
    /// so a save fails before either file of the pair is written instead of producing a .tfaudio that cannot be opened again.
    /// </summary>
    public static byte[] Serialize(SongProject project, string gpSha256 = "")
    {
        var contents = new Contents
        {
            FormatVersion = 3,
            GpSha256 = gpSha256,
            Mixer = project.Mixer,
            Tracks = project.Tracks.Select((t, i) => new TrackAudio { Index = i, Name = t.Name, Id = t.Id.ToString("N"), Volume = t.Volume, Pan = t.Pan,
                SoundSource = t.SoundSource, MidiSound = t.MidiSound, MidiSoundManualOn = t.MidiSoundManualOn, MidiSoundManualOff = t.MidiSoundManualOff,
                MixerGroup = t.MixerGroup, Rig = t.Rig, AudioClips = t.AudioClips, Lanes = t.Lanes }).ToList()
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(contents, Options);
        if (bytes.LongLength > MaxBytes) throw new InvalidDataException(TooLargeMessage(project, bytes.LongLength));
        return bytes;
    }

    internal static string Mb(long bytes) => $"{bytes / (1024.0 * 1024):0.#} MB";

    /// <summary>The (up to five) largest saved plug-in states of a project as "Plugin on Owner (n MB)", for size-limit messages.</summary>
    internal static List<string> LargestPluginStates(SongProject project)
    {
        var states = new List<(string Owner, string Plugin, long Bytes)>();
        void Rig(RigPreset? rig, string owner)
        {
            if (rig?.Plugins is null) return;
            foreach (var p in rig.Plugins)
                if (p?.State is { Length: > 0 } state) states.Add((owner, p.Name, state.Length));
        }
        foreach (var rig in SongRigs.All(project)) Rig(rig.Rig, rig.Owner);
        return states.OrderByDescending(s => s.Bytes).Take(5).Select(s => $"{s.Plugin} on {s.Owner} ({Mb(s.Bytes)})").ToList();
    }

    private static string TooLargeMessage(SongProject project, long size)
    {
        var largest = LargestPluginStates(project);
        return $"The TabForge audio data ({Extension}) would be {Mb(size)}, over its {Mb(MaxBytes)} limit, so nothing was saved. "
            + (largest.Count > 0 ? $"The largest plug-in states: {string.Join(", ", largest)}. " : "")
            + "Remove or reset those plug-ins (or unload large sample sets), or save as a .tforge project instead.";
    }

    public static void Save(SongProject project, string path)
    {
        var bytes = Serialize(project);
        FilePathPolicy.WriteAtomically(FilePathPolicy.OutputFile(path, "TabForge audio data", Extension), stream => stream.Write(bytes));
    }

    /// <summary>
    /// Applies "song.tfaudio" beside a .gp when there is one. Tracks match by position and name, else by name. Routing links inside the
    /// rigs (sidechain, MIDI forward, MIDI input from another track) are re-pointed from the saved track ids to the matched tracks; links
    /// that cannot be resolved are cleared. Anything the user should know (a .gp changed since, unresolved or ambiguous links) is added to
    /// <paramref name="notices"/>.
    /// </summary>
    public static bool TryApply(SongProject project, string gpPath, List<string>? notices = null)
    {
        var path = PathFor(gpPath);
        if (!File.Exists(path)) return false;
        if (ReadContents(path, notices) is not { } contents) return false;

        var found = new List<string>();
        var gpChanged = ScoreFileChanged(gpPath, path, contents, found);

        // Work on a copy: nothing changes unless the result validates.
        var backup = (project.Mixer, project.Tracks.Select(t => (t.SoundSource, t.MixerGroup, t.Rig, t.MidiSound, t.AudioClips, t.Lanes)).ToList());
        var volumePanBackup = project.Tracks.Select(t => (t.Volume, t.Pan, t.MixBaseVolume, t.MixBasePan)).ToList();
        project.Mixer = contents.Mixer;
        var matched = MatchTracks(project, contents, out var idMap, out var ambiguous);
        RestoreVolumePan(project, matched, gpChanged ? 1 : contents.FormatVersion);   // a changed .gp: its own volume/pan, with the group offset taken back out
        RelinkRouting(project, idMap, ambiguous, found);
        try
        {
            ProjectValidator.Validate(project);
            notices?.AddRange(found);
            return true;
        }
        catch (InvalidDataException ex)
        {
            Services.Log.Trace.Error(Services.Log.Trace.Ui, "audio data file: restore mixer: " + ex.Message);
            project.Mixer = backup.Mixer;
            for (var i = 0; i < project.Tracks.Count; i++)
                (project.Tracks[i].SoundSource, project.Tracks[i].MixerGroup, project.Tracks[i].Rig, project.Tracks[i].MidiSound, project.Tracks[i].AudioClips, project.Tracks[i].Lanes) = backup.Item2[i];
            for (var i = 0; i < project.Tracks.Count; i++)
                (project.Tracks[i].Volume, project.Tracks[i].Pan, project.Tracks[i].MixBaseVolume, project.Tracks[i].MixBasePan) = volumePanBackup[i];
            notices?.Add(NotApplied(path, "its settings are invalid"));
            return false;
        }
    }

    private static string NotApplied(string path, string why) => $"{Path.GetFileName(path)} was not applied ({why}): the mixer, plug-in and clip settings saved with this song are missing";

    /// <summary>The saved audio data; null (with a notice) when the file cannot be read, is damaged or is incomplete. A sidecar that exists but cannot be used is never skipped silently.</summary>
    private static Contents? ReadContents(string path, List<string>? notices)
    {
        Contents? contents;
        try
        {
            var bytes = InputLimits.ReadBoundedBytes(path, MaxBytes, "TabForge audio data");
            contents = JsonSerializer.Deserialize<Contents>(bytes, Options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Services.Log.Trace.Error(Services.Log.Trace.Ui, "audio data file: read: " + ex.Message);
            notices?.Add(NotApplied(path, ex is JsonException ? "the file is damaged" : ex.Message.TrimEnd('.')));
            return null;
        }
        if (contents?.Tracks is null || contents.Mixer is null) { notices?.Add(NotApplied(path, "the file is incomplete")); return null; }
        return contents;
    }

    /// <summary>True when the score file changed after the pair was saved (its hash differs); a notice says how the data is applied then.</summary>
    private static bool ScoreFileChanged(string gpPath, string path, Contents contents, List<string> found)
    {
        var gpChanged = false;
        if (contents.GpSha256 is { Length: > 0 } expected)
        {
            string? actual = null;
            try { actual = TabForge.Audio.Contracts.PluginIdentity.Sha256Hex(InputLimits.ReadBoundedBytes(gpPath, InputLimits.MaxGuitarProFileBytes, "score file")); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) {
                Services.Log.Trace.Error(Services.Log.Trace.Import, "audio data file: hash score file: " + ex.Message); }
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                // Conflict rule: the score file changed after the pair was saved (another program, or an older copy of the sidecar). The score file is what holds
                // the music and its own track levels, so its volume and pan win; the TabForge-only data (mixer groups, FX chains, clips, sound sources)
                // is applied by track position and name, and the user is told to check it.
                gpChanged = true;
                found.Add($"{Path.GetFileName(path)} was saved with a different version of {Path.GetFileName(gpPath)}; its mixer groups, FX and clips were applied by track position and name, and the track volume and pan of the .gp file were kept — check them");
            }
        }
        return gpChanged;
    }

    /// <summary>Matches the saved tracks to the tracks of the project (by stored id, else position and name, else the first unused track of that name) and applies their sound source, rig, clips and lanes.</summary>
    private static List<(TrackModel Track, TrackAudio Saved)> MatchTracks(SongProject project, Contents contents, out Dictionary<string, string> idMap, out HashSet<string> ambiguous)
    {
        var matched = new List<(TrackModel Track, TrackAudio Saved)>();
        var used = new HashSet<TrackModel>();
        idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // saved track id -> matched track id
        ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var saved in contents.Tracks.Take(InputLimits.MaxTracks))
        {
            if (saved is null) continue;
            // By stored id (a track that kept it), else position + name, else the first unused track of that name.
            var track = saved.Id is { Length: > 0 } sid ? project.Tracks.FirstOrDefault(t => !used.Contains(t) && t.Id.ToString("N").Equals(sid, StringComparison.OrdinalIgnoreCase)) : null;
            track ??= saved.Index >= 0 && saved.Index < project.Tracks.Count && project.Tracks[saved.Index].Name == saved.Name && !used.Contains(project.Tracks[saved.Index])
                ? project.Tracks[saved.Index]
                : null;
            if (track is null)
            {
                var candidates = project.Tracks.Where(t => t.Name == saved.Name && !used.Contains(t)).ToList();
                track = candidates.FirstOrDefault();
                if (candidates.Count > 1 && saved.Id is { Length: > 0 }) ambiguous.Add(saved.Id);
            }
            if (track is null || !used.Add(track)) continue;
            if (saved.Id is { Length: > 0 } oldId) idMap[oldId] = track.Id.ToString("N");
            track.SoundSource = saved.SoundSource;
            track.MidiSound = saved.MidiSound;
            track.MidiSoundManualOn = saved.MidiSoundManualOn;
            track.MidiSoundManualOff = saved.MidiSoundManualOff;
            track.MixerGroup = saved.MixerGroup;
            track.Rig = saved.Rig ?? new RigPreset();
            track.AudioClips = saved.AudioClips ?? new List<AudioClip>();
            track.Lanes = saved.Lanes ?? new List<ClipLane>();
            matched.Add((track, saved));
        }
        return matched;
    }

    /// <summary>
    /// The .gp written beside a .tfaudio has the mixer group's level and pan (and the master pan) baked into each track's volume/balance,
    /// while the .tfaudio restores the group itself: taking the .gp values as the track's own would apply the group twice
    /// (track 100 in a 110% group would sound at 110 before saving and 122 after reopening). FormatVersion 2 stores each track's own
    /// volume/pan and they are restored exactly; FormatVersion 1 files (written before that) only have the baked values, so the group is
    /// divided / subtracted back out (approximate: the standard 0..16 scale and clamping at 0/127 lose precision, and a 0% group cannot be undone).
    /// </summary>
    private static void RestoreVolumePan(SongProject project, List<(TrackModel Track, TrackAudio Saved)> matched, int formatVersion)
    {
        foreach (var (track, saved) in matched)
        {
            if (saved.Volume is int volume && saved.Pan is int pan && formatVersion >= 2)
            {
                track.Volume = MidiLimits.Clamp(volume);
                track.Pan = MidiLimits.Clamp(pan);
                // Before 3 the .gp held its mix changes as written, played with the track's level: they keep playing as written.
                if (formatVersion == 2 && track.MixBaseVolume is not null) track.MixBaseVolume = track.Volume > 0 ? track.Volume : null;
                if (formatVersion == 2 && track.MixBasePan is not null) track.MixBasePan = track.Pan;
                continue;
            }
            var levels = MixerGroups.LevelsFor(project, track);
            if (levels.Volume > 0 && levels.Volume != 100) track.Volume = MidiLimits.Clamp((int)Math.Round(track.Volume * 100.0 / levels.Volume));
            var offset = levels.Pan + project.Mixer.MasterPan;
            if (offset != 0) track.Pan = MidiLimits.Clamp(track.Pan - offset);
        }
    }

    /// <summary>
    /// Rewrites every track link inside every rig of the song (see <see cref="SongRigs.All"/>) from saved ids to the current tracks. A link whose target
    /// is not a current track after mapping is cleared and reported.
    /// </summary>
    internal static void RelinkRouting(SongProject project, IReadOnlyDictionary<string, string> idMap, IReadOnlySet<string> ambiguous, List<string> notices)
    {
        var current = project.Tracks.Select(t => t.Id.ToString("N")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unresolved = new List<string>();
        var guessed = new List<string>();
        string Map(string id, string owner, string what)
        {
            if (string.IsNullOrEmpty(id)) return id;
            if (idMap.TryGetValue(id, out var mapped))
            {
                if (ambiguous.Contains(id)) guessed.Add($"{owner}: {what}");
                return mapped;
            }
            if (current.Contains(id)) return id;
            unresolved.Add($"{owner}: {what}");
            return "";
        }
        void Rig(RigPreset? rig, string owner)
        {
            if (rig?.Plugins is null) return;
            foreach (var p in rig.Plugins)
            {
                if (p is null) continue;
                p.SidechainTrackId = Map(p.SidechainTrackId ?? "", owner, "sidechain");
                p.MidiOutTrackId = Map(p.MidiOutTrackId ?? "", owner, "MIDI forward");
                if (p.MidiIn is { } midiIn && midiIn.Source == PluginMidiIn.OtherTrack)
                {
                    midiIn.TrackId = Map(midiIn.TrackId ?? "", owner, "MIDI input");
                    if (midiIn.TrackId.Length == 0) midiIn.Source = PluginMidiIn.None;   // never silently fall back to the track's own MIDI
                }
            }
        }
        foreach (var rig in SongRigs.All(project)) Rig(rig.Rig, rig.Owner);
        if (unresolved.Count > 0) notices.Add($"{unresolved.Count} routing link{(unresolved.Count == 1 ? "" : "s")} could not be matched to a track and {(unresolved.Count == 1 ? "was" : "were")} cleared ({string.Join(", ", unresolved.Distinct().Take(4))})");
        if (guessed.Count > 0) notices.Add($"Several tracks share a name, so {guessed.Count} routing link{(guessed.Count == 1 ? "" : "s")} {(guessed.Count == 1 ? "was" : "were")} matched to the first track of that name ({string.Join(", ", guessed.Distinct().Take(4))}) — check them");
    }
}
