using TabForge.Models;
using TabForge.Services.Files;

namespace TabForge.Services.Midi;

// Owns: how a MIDI file becomes tracks: the two import modes (tab and notation tracks, or MIDI tracks), the fingering and tuning options of tab
//   tracks, the stored setting values, the look at a file before the question (track count, which mode fits), and the import's report line.
// Does not own: the conversion (MidiToSong), the question window (MidiImportPromptWindow) or the setting row (SettingsCatalog.Tabs).
// Tests: TabForge.Avalonia.Tests.MidiImportOptionsTests, TabForge.Avalonia.Tests.MidiImportChoiceTests.
/// <summary>Whether a MIDI file's tracks become tab and notation tracks or MIDI tracks (piano roll). Never both for the same notes.</summary>
public enum MidiImportMode { Tab, Midi }

/// <summary>How a MIDI import picks string and fret on guitar and bass tab tracks: the lowest fret per note, or the fingering engine over the
/// whole track (design D section 6).</summary>
public enum MidiFingering { LowestFret, Engine }

/// <summary>The tuning of guitar and bass tab tracks from a MIDI file: standard, or detected from the notes (design D section 6.1).</summary>
public enum MidiTuning { Standard, Detect }

/// <summary>The stored "MIDI import" setting: ask each time, or always one of the two modes.</summary>
public static class MidiImportModes
{
    public const string Ask = "Ask each time";
    public const string Tab = "Always as tab tracks";
    public const string Midi = "Always as MIDI tracks";
    public static readonly IReadOnlyList<string> Labels = new[] { Ask, Tab, Midi };

    /// <summary>The remembered mode, or null for Ask (and for anything unknown).</summary>
    public static MidiImportMode? Remembered(string? stored) =>
        string.Equals(stored, Tab, StringComparison.OrdinalIgnoreCase) ? MidiImportMode.Tab :
        string.Equals(stored, Midi, StringComparison.OrdinalIgnoreCase) ? MidiImportMode.Midi : null;

    /// <summary>The setting value that remembers <paramref name="mode"/>.</summary>
    public static string Store(MidiImportMode mode) => mode == MidiImportMode.Tab ? Tab : Midi;

    /// <summary>The stored "Strings and frets" values of tab tracks: the fingering engine (the default) or the lowest fret per note.</summary>
    public const string PlayableFingering = "Playable fingering";
    public const string LowestFret = "Lowest fret";

    /// <summary>The stored "Tuning" values of tab tracks: detected from the notes (the default) or standard.</summary>
    public const string DetectTuning = "Detect from the notes";
    public const string StandardTuning = "Standard tuning";

    /// <summary>The "Strings and frets" choices, the default first.</summary>
    public static IReadOnlyList<string> FingeringLabels() => new[] { PlayableFingering, LowestFret };

    /// <summary>The "Tuning" choices, the default first.</summary>
    public static IReadOnlyList<string> TuningLabels() => new[] { DetectTuning, StandardTuning };

    /// <summary>The stored fingering: the lowest fret only when that is what is stored, else the fingering engine (also for anything unknown).</summary>
    public static MidiFingering Fingering(string? stored) =>
        string.Equals(stored, LowestFret, StringComparison.OrdinalIgnoreCase) ? MidiFingering.LowestFret : MidiFingering.Engine;

    /// <summary>The stored tuning: standard only when that is what is stored, else detected from the notes (also for anything unknown).</summary>
    public static MidiTuning Tuning(string? stored) =>
        string.Equals(stored, StandardTuning, StringComparison.OrdinalIgnoreCase) ? MidiTuning.Standard : MidiTuning.Detect;

    /// <summary>The setting value that remembers <paramref name="fingering"/>.</summary>
    public static string Store(MidiFingering fingering) => fingering == MidiFingering.LowestFret ? LowestFret : PlayableFingering;

    /// <summary>The setting value that remembers <paramref name="tuning"/>.</summary>
    public static string Store(MidiTuning tuning) => tuning == MidiTuning.Standard ? StandardTuning : DetectTuning;
}

/// <summary>How the app imports a MIDI file: the mode, and for tab tracks the fingering and the tuning (the playable fingering and the detected
/// tuning unless the person picks otherwise).</summary>
public readonly record struct MidiImportOptions(MidiImportMode Mode, MidiFingering Fingering = MidiFingering.Engine, MidiTuning Tuning = MidiTuning.Detect)
{
    /// <summary>Tab and notation tracks with the playable fingering and the detected tuning.</summary>
    public static MidiImportOptions Default => new(MidiImportMode.Tab);
}

/// <summary>What the question needs to know about a MIDI file: how many tracks it makes and which mode suits it.</summary>
public sealed record MidiImportPreview(int TrackCount, bool HasTabInstrument)
{
    /// <summary>Tab when at least one track is a guitar, bass or drum part (by its program or channel 10), else MIDI.</summary>
    public MidiImportMode DefaultMode => HasTabInstrument ? MidiImportMode.Tab : MidiImportMode.Midi;

    /// <summary>Reads the file (bounded) and counts its tracks the way the import will. Throws like the import for a file that is not a readable MIDI score.</summary>
    public static MidiImportPreview Inspect(string path)
    {
        path = FilePathPolicy.ExistingFile(path, "score file", FileTypes.Midi);
        return Inspect(SmfReader.Read(InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "score file")));
    }

    internal static MidiImportPreview Inspect(SmfFile smf)
    {
        var groups = MidiToSong.Groups(smf);
        var tab = false;
        foreach (var (name, drums, notes, source, partChannel) in groups)
        {
            if (drums) { tab = true; continue; }
            var (program, hasProgram) = MidiToSong.FirstProgram(source, partChannel, notes);
            var probe = new TrackModel();
            MidiToSong.SetInstrument(probe, program, hasProgram, name, notes.Min(n => n.Pitch), notes.Max(n => n.Pitch));
            if (probe.Kind is TrackKind.Guitar or TrackKind.Bass) tab = true;
        }
        return new MidiImportPreview(groups.Count, tab);
    }
}

/// <summary>The line the import reports once it is done.</summary>
internal static class MidiImportNotice
{
    private const int NamedTunings = 4;

    /// <summary><paramref name="tunings"/>: "tuning (track)" for each track whose detected tuning is not standard.</summary>
    public static string Text(MidiImportMode mode, int tracks, int sections, int droppedControllers, IReadOnlyList<string> tunings)
    {
        var text = $"{tracks} track{(tracks == 1 ? "" : "s")} as {(mode == MidiImportMode.Tab ? "tab and notation tracks" : "MIDI tracks")}";
        if (sections > 0) text += $", {sections} section{(sections == 1 ? "" : "s")} found";
        text += ".";
        if (tunings.Count > 0)
            text += $" Detected tuning: {string.Join(", ", tunings.Take(NamedTunings))}{(tunings.Count > NamedTunings ? $" and {tunings.Count - NamedTunings} more" : "")}.";
        if (mode == MidiImportMode.Tab && droppedControllers > 0) text += " Controllers and pitch bends are kept only in MIDI mode.";
        return text;
    }
}
