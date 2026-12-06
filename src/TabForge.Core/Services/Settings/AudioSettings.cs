using System.Text.Json.Serialization;
using TabForge.Services.Media;

namespace TabForge.Services.Settings;

// Owns: the playback preferences data: metronome, count-in, preview and linked-audio folders.
// Does not own: loading, saving and validating (AppSettingsStore, SettingsValidator) or the Preferences rows (SettingsCatalog).
// Tests: no dedicated test class.
public sealed class AudioSettings
{
    /// <summary>Folders (network or removable) the user allowed a song to read linked audio from; revoked in the "Linked audio" review window.</summary>
    public List<MediaApproval> ApprovedMedia { get; set; } = new();
    public bool Metronome { get; set; }
    /// <summary>Focus Track: the tracks other than the selected one play quieter, so the selected track is easier to hear while practising. Off until the user turns it on.</summary>
    public bool FocusTrack { get; set; }
    /// <summary>Focus Track's rules: how much louder the selected track plays, for any track and for a mixer group.</summary>
    public FocusTrackSettings FocusTrackRules { get; set; } = new();
    public bool CountIn { get; set; }
    public int CountInBars { get; set; } = 1;
    public double Speed { get; set; } = 1.0;
    /// <summary>Notes sound when entered; off is the "Off" choice of Preview notes with (see <see cref="PreviewSources"/>).</summary>
    public bool PreviewNotes { get; set; } = true;
    /// <summary>The sound a previewed note uses while <see cref="PreviewNotes"/> is on: "Track instrument" or "Built-in synth".</summary>
    public string PreviewWith { get; set; } = PreviewSources.Track;
    /// <summary>How long a previewed note sounds, in milliseconds.</summary>
    public int PreviewLengthMs { get; set; } = 260;
    /// <summary>Let-ring tail ceiling in milliseconds.</summary>
    public int LetRingCapMs { get; set; } = 2000;
    /// <summary>How a track's mix points meet its sliders (<see cref="MixChangeModes"/>): the points follow the sliders (default) or set the level as Guitar Pro 5 does.</summary>
    public string MixChanges { get; set; } = MixChangeModes.FollowSliders;
    /// <summary>Vibrato depth in semitones (each way) of a note with no depth of its own: normal vibrato.</summary>
    public double NormalVibratoDepth { get; set; } = 0.38;
    /// <summary>Vibrato depth in semitones of a wide-vibrato note with no depth of its own.</summary>
    public double WideVibratoDepth { get; set; } = 0.94;
    /// <summary>Vibrato speed in Hz of a note with no speed of its own.</summary>
    public double VibratoSpeedHz { get; set; } = 5.5;
    /// <summary>GM note used for the metronome click.</summary>
    public int MetronomeClick { get; set; } = 34;
    /// <summary>GM note used for the accented (first beat) click.</summary>
    public int MetronomeAccent { get; set; } = 33;
    /// <summary>Master metronome output level, 0–100 percent.</summary>
    public int MetronomeVolume { get; set; } = 70;
    /// <summary>Layer extra percussion hits on every click so it is much louder than the song.</summary>
    public bool MetronomeBoost { get; set; } = true;
    public int CountInVolume { get; set; } = 70;
    /// <summary>"same" or "accent,click" MIDI notes for the count-in.</summary>
    public string CountInSound { get; set; } = "same";
    public bool CountInOnlyAtSongStart { get; set; }
    public bool CountInEachSection { get; set; }
    /// <summary>Clicking Loop with no selected area loops the section being played (off: loops the whole song).</summary>
    public bool LoopButtonLoopsSection { get; set; }
    /// <summary>Loop repeats; 0 = infinite.</summary>
    public int LoopCount { get; set; }
    public bool LoopCountInEachLoop { get; set; }
    public bool LoopSpeedTrainer { get; set; }
    public int LoopTrainerFrom { get; set; } = 50;
    public int LoopTrainerTo { get; set; } = 100;
    public int LoopTrainerStep { get; set; } = 10;
    /// <summary>First-beat volume, 0–100 percent.</summary>
    public int MetronomeAccentVolume { get; set; } = 100;
    /// <summary>Regular click volume, 0–100 percent.</summary>
    public int MetronomeClickVolume { get; set; } = 76;
    /// <summary>Clicks per beat: 1, 2, 3 (triplets), or 4.</summary>
    public int MetronomeSubdivision { get; set; } = 1;
    /// <summary>What the loop button loops when no area is selected: "Section", "Bar" or "Song".</summary>
    public string LoopDefaultScope { get; set; } = "Section";
    /// <summary>Forget the selected loop area when looping is switched off.</summary>
    public bool LoopClearAreaOnDisable { get; set; }   // off: the Loop button keeps the region (user rule); opt-in in the loop settings
    /// <summary>Master volume applied on top of every track's volume, 0–100 percent.</summary>
    public int MasterVolume { get; set; } = 100;
}

/// <summary>The "Mix changes" choices (Settings > Playback).</summary>
public static class MixChangeModes
{
    /// <summary>A mix point's volume is a share of the track's level and its pan an offset from the track's pan, so the sliders always work.</summary>
    public const string FollowSliders = "Follow the track sliders";
    /// <summary>A mix point sets the level as written; a slider move holds until the next mix point.</summary>
    public const string SetLevel = "Set the level (Guitar Pro 5)";

    public static bool SetsLevel(string? value) => value == SetLevel;
}
