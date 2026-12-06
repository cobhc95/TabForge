using TabForge.Services.Midi;
using TabForge.Text;

namespace TabForge.Presenters;

// Owns: the words and the answer of the "Import MIDI" question (title, file and track lines, the two choices, the tab options box with its
//   "Strings and frets" and "Tuning" rows, the buttons), the rule for what is picked at first and when the options box can be used.
// Does not own: the window (MidiImportPromptWindow), the conversion (MidiToSong) or the stored settings (MidiImportModes).
// Tests: TabForge.Avalonia.Tests.MidiImportChoiceTests, TabForge.Avalonia.Tests.MidiImportOptionsTests.

/// <summary>What the person answered: the mode to import with, whether to remember it, and the fingering and tuning of tab tracks
/// (the playable fingering and the detected tuning unless picked otherwise).</summary>
public readonly record struct MidiImportAnswer(MidiImportMode Mode, bool Remember, MidiFingering Fingering = MidiFingering.Engine, MidiTuning Tuning = MidiTuning.Detect)
{
    /// <summary>The import options the answer stands for.</summary>
    public MidiImportOptions Options => new(Mode, Fingering, Tuning);
}

/// <summary>The wording of the "Import MIDI" question.</summary>
public static class MidiImportPromptPresenter
{
    public const string Title = "Import MIDI";
    public const string TabTitle = "As tab and notation tracks";
    public const string TabHint = "Guitar, bass and drums become tab tracks you can read and edit as tab; MIDI details such as controllers are kept out of the way.";
    public const string MidiTitle = "As MIDI tracks (piano roll)";
    public const string MidiHint = "Every track keeps its notes, controllers and pitch bends as MIDI and is edited in the piano roll.";
    public const string RememberText = "Remember my choice";
    public const string RememberHint = "You can change this in Settings.";
    public const string StringsCaption = "Strings and frets";
    public const string PlayableText = MidiImportModes.PlayableFingering;
    public const string PlayableHint = "Picks positions over the whole phrase, as a player would.";
    public const string LowestText = MidiImportModes.LowestFret;
    public const string LowestHint = "Each note on its lowest fret (as before).";
    public const string TuningCaption = "Tuning";
    public const string DetectText = MidiImportModes.DetectTuning;
    public const string DetectHint = "Drop and down tunings, 7 and 8 strings, 5-string bass.";
    public const string StandardText = MidiImportModes.StandardTuning;
    public const string ImportText = "Import";
    public const string PickerTitle = "Import MIDI";
    public const string FileFilter = "MIDI (*.mid;*.midi)|*.mid;*.midi";
    public const string CancelText = CommonText.Cancel;

    public static string FileLine(string path) => System.IO.Path.GetFileName(path);

    public static string TracksLine(int tracks) => $"{tracks} track{(tracks == 1 ? "" : "s")}";

    /// <summary>The mode picked when the question opens: tab when a track is a guitar, bass or drum part, else MIDI.</summary>
    public static MidiImportMode DefaultMode(MidiImportPreview preview) => preview.DefaultMode;

    /// <summary>The fingering picked when the question opens: the playable fingering.</summary>
    public const MidiFingering DefaultFingering = MidiFingering.Engine;

    /// <summary>The tuning picked when the question opens: detected from the notes.</summary>
    public const MidiTuning DefaultTuning = MidiTuning.Detect;

    /// <summary>The tab options box ("Strings and frets", "Tuning") can be used only while tab and notation tracks are chosen.</summary>
    public static bool OptionsEnabled(MidiImportMode mode) => mode == MidiImportMode.Tab;
}
