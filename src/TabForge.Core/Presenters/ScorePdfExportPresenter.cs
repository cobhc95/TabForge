using TabForge.Audio.Contracts;
using TabForge.Models;
using TabForge.Services.Settings;
using TabForge.Text;

// Owns: the File > Export PDF window's texts and rules: which tracks can be chosen and are checked (All, None, Only selected track), the
//   output kind and its default, the Show mode, the page size (its range, steps and presets), the summary and layout lines, the
//   empty-choice message, the file names of one file per track, the short track names of a band score, and the remembered choices.
// Does not own: the window (Avalonia Views/ScorePdfExportWindow), the drawing and the files (Avalonia Platform/ScorePdfExport) or the command
//   (MainWindowScorePdf).
// Tests: TabForge.Avalonia.Tests.ScorePdfExportPresenterTests.
namespace TabForge.Presenters;

/// <summary>What one export writes: all tracks stacked on each page, the tracks one after another, or one file per track.</summary>
public enum ScorePdfOutput { BandScore, Parts, FilePerTrack }

/// <summary>The export options: the chosen tracks in song order, the output kind, what each staff shows, and the page size in percent
/// (everything on the page scales together; 100 is the export's normal size), and whether the song is attached so TabForge can import the PDF exactly.</summary>
public sealed record ScorePdfExportChoice(IReadOnlyList<int> Tracks, ScorePdfOutput Output, NotationMode Show, int Size = ScorePdfExportPresenter.DefaultSize,
    bool AttachSong = true);

/// <summary>One row of the track list; an audio track is listed but cannot be chosen.</summary>
public sealed record ScorePdfTrackRow(int TrackIndex, string Name, bool Enabled);

public sealed class ScorePdfExportPresenter
{
    public const string Title = "Export PDF", TracksCaption = "Tracks", OutputCaption = "Output", ShowCaption = "Show";
    public const string AllLink = "All", NoneLink = "None", OnlySelectedLink = "Only selected track";
    public const string ExportButton = "Export…", CancelButton = CommonText.Cancel, NoNotation = "no notation";
    public const string NothingChosen = "Choose at least one track";
    public const string TooManyTracks = "Too many tracks for a band score page; choose fewer tracks or parts";

    /// <summary>The Show choices, in <see cref="NotationMode"/> order.</summary>
    public static readonly IReadOnlyList<string> ShowNames = ["Tab and notation", "Tab only", "Notation only"];

    /// <summary>The output kinds in the order the window lists them.</summary>
    public static readonly IReadOnlyList<ScorePdfOutput> Outputs = [ScorePdfOutput.BandScore, ScorePdfOutput.Parts, ScorePdfOutput.FilePerTrack];

    /// <summary>The page size range in percent, its step and its normal value.</summary>
    public const int MinSize = 60, MaxSize = 160, SizeStep = 5, DefaultSize = 100;

    public const string SizeCaption = "Size", PreviewCaption = "Preview, page 1";
    public const string AttachSongText = "Include the song, so TabForge can import its notes, tracks and sounds from this PDF";
    public const string AttachSongHint = "Puts the notes, tracks and tempo inside the PDF as an attachment (a few KB); no plug-ins, audio or file paths. "
        + "File > Import > PDF then opens them exactly.";

    /// <summary>The size presets under the slider.</summary>
    public static readonly IReadOnlyList<(string Name, int Size)> SizePresets = [("Compact", 75), ("Normal", DefaultSize), ("Large", 130)];

    private const int ExampleFiles = 2, MaxNamesListed = 8, ShortNameLength = 6, ShortWordLength = 4;
    private readonly string _title;
    private readonly bool[] _checked;
    private readonly int _selected;
    private bool _outputChosen;

    /// <param name="selectedTrack">The track the score shows (Only selected track checks it).</param>
    /// <param name="scoreShows">What the main score shows now: the Show default when none is remembered.</param>
    /// <param name="remembered">The last-used choices.</param>
    public ScorePdfExportPresenter(SongProject project, int selectedTrack, NotationMode scoreShows, ScorePdfExportSettings remembered)
    {
        _title = project.Title;
        Rows = project.Tracks.Select((track, index) => new ScorePdfTrackRow(index, track.Name, !track.IsAudio)).ToList();
        _checked = Rows.Select(row => row.Enabled).ToArray();
        _selected = selectedTrack;
        Show = remembered.Show is >= 1 and <= 3 ? (NotationMode)(remembered.Show - 1) : scoreShows;
        Size = remembered.Size == 0 ? DefaultSize : remembered.Size;
        AttachSong = !remembered.LeaveSongOut;
        _outputChosen = remembered.Output is >= 1 and <= 3;
        Output = _outputChosen ? Outputs[remembered.Output - 1] : AutoOutput();
    }

    /// <summary>The song's tracks in song order.</summary>
    public IReadOnlyList<ScorePdfTrackRow> Rows { get; }

    public ScorePdfOutput Output { get; private set; }

    /// <summary>What every exported staff shows; a drum track keeps whatever it can show.</summary>
    public NotationMode Show { get; set; }

    /// <summary>The page size in percent, kept to the range on whole steps.</summary>
    public int Size
    {
        get => _size;
        set => _size = Math.Clamp((int)Math.Round(value / (double)SizeStep) * SizeStep, MinSize, MaxSize);
    }
    private int _size = DefaultSize;

    /// <summary>The value beside the slider: "100%".</summary>
    public static string SizeText(int size) => $"{size}%";

    /// <summary>The line under the presets: "8 systems a page, about 4 bars a line".</summary>
    public static string LayoutLine(int systems, double barsPerLine) =>
        $"{Count(systems, "system")} a page, about {Count(Math.Max(1, (int)Math.Round(barsPerLine)), "bar")} a line";

    /// <summary>The status after a band score that was reduced so one group fits a page.</summary>
    public static string Fitted(int percent) => $"Reduced to {percent} % to fit the tracks on a page";

    public bool IsChecked(int row) => _checked[row];

    /// <summary>Checks or clears a row; an audio row stays clear. Until an output is picked, the default follows the count.</summary>
    public void SetChecked(int row, bool on)
    {
        _checked[row] = on && Rows[row].Enabled;
        if (!_outputChosen) Output = AutoOutput();
    }

    public void CheckAll() => SetAll(row => true);

    public void CheckNone() => SetAll(row => false);

    /// <summary>Checks just the track the score shows (the first notation track when the score shows an audio track).</summary>
    public void CheckOnlySelected()
    {
        var shown = _selected >= 0 && _selected < Rows.Count && Rows[_selected].Enabled ? _selected : Rows.FirstOrDefault(row => row.Enabled)?.TrackIndex ?? -1;
        SetAll(row => row == shown);
    }

    public void ChooseOutput(ScorePdfOutput output)
    {
        Output = output;
        _outputChosen = true;
    }

    /// <summary>The checked tracks in song order.</summary>
    public IReadOnlyList<int> CheckedTracks => Rows.Where(row => _checked[row.TrackIndex]).Select(row => row.TrackIndex).ToList();

    public static string OutputTitle(ScorePdfOutput output) => output switch
    {
        ScorePdfOutput.BandScore => "One file, band score",
        ScorePdfOutput.Parts => "One file, parts one after another",
        _ => "One file per track",
    };

    /// <summary>The one-line explanation under an output; one file per track shows the files the song and the first checked tracks give.</summary>
    public string OutputDetail(ScorePdfOutput output)
    {
        if (output == ScorePdfOutput.BandScore) return "All chosen tracks stacked on each page";
        if (output == ScorePdfOutput.Parts) return "Each track starts on a new page";
        var chosen = CheckedTracks;
        var names = (chosen.Count > 0 ? chosen : Rows.Where(row => row.Enabled).Select(row => row.TrackIndex).ToList()).Select(index => Rows[index].Name).ToList();
        var files = FileNames(SafeFileNames.SafeFileName(_title, "Untitled"), names);
        return string.Join(", ", files.Take(ExampleFiles)) + (files.Count > ExampleFiles ? " …" : "");
    }

    /// <summary>The footer line: "3 tracks, 1 file", and ", about 14 pages" once the page count is known.</summary>
    public string Summary(int? pages = null)
    {
        var tracks = CheckedTracks.Count;
        if (tracks == 0) return "No tracks";
        var files = Output == ScorePdfOutput.FilePerTrack ? tracks : 1;
        return $"{Count(tracks, "track")}, {Count(files, "file")}" + (pages is > 0 and var count ? $", about {Count(count, "page")}" : "");
    }

    /// <summary>The message Export shows instead of closing, or null when the choice can be exported.</summary>
    public string? Problem => CheckedTracks.Count == 0 ? NothingChosen : null;

    /// <summary>Whether the song is attached to the PDF (on unless it was switched off last time).</summary>
    public bool AttachSong { get; set; }

    public ScorePdfExportChoice Choice() => new(CheckedTracks, Output, Show, Size, AttachSong);

    /// <summary>Stores the output (when one was picked), the Show mode, the size and the song attachment for the next export.</summary>
    public void Remember(ScorePdfExportSettings settings)
    {
        if (_outputChosen) settings.Output = Outputs.ToList().IndexOf(Output) + 1;
        settings.Show = (int)Show + 1;
        settings.Size = Size;
        settings.LeaveSongOut = !AttachSong;
    }

    /// <summary>"&lt;base&gt; - &lt;track&gt;.pdf" per track: unsafe characters become '_', and a repeated name gets " 2", " 3".</summary>
    public static IReadOnlyList<string> FileNames(string baseName, IReadOnlyList<string> trackNames)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var name in trackNames)
        {
            var safe = SafeFileNames.SafeFileName(name, "Track");
            seen[safe] = seen.TryGetValue(safe, out var count) ? count + 1 : 1;
            names.Add($"{baseName} - {safe}{(seen[safe] > 1 ? " " + seen[safe] : "")}.pdf");
        }
        return names;
    }

    /// <summary>The files of one file per track: beside <paramref name="chosenPath"/>, named after its base name and each track.</summary>
    public static IReadOnlyList<string> FilePaths(string chosenPath, IReadOnlyList<string> trackNames)
    {
        var folder = Path.GetDirectoryName(chosenPath) ?? "";
        return FileNames(Path.GetFileNameWithoutExtension(chosenPath), trackNames).Select(name => Path.Combine(folder, name)).ToList();
    }

    /// <summary>A band score staff's label after its first system: a short name as is, the initials of several words, else the first letters.</summary>
    public static string ShortName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length <= ShortNameLength) return trimmed;
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 ? string.Concat(words.Select(word => char.ToUpperInvariant(word[0]))) : trimmed[..ShortWordLength] + ".";
    }

    /// <summary>The one question before files of one file per track replace files of the same name.</summary>
    public static PromptSpec ReplaceFiles(IReadOnlyList<string> fileNames)
    {
        var listed = string.Join("\n", fileNames.Take(MaxNamesListed)) + (fileNames.Count > MaxNamesListed ? $"\nand {fileNames.Count - MaxNamesListed} more" : "");
        return new PromptSpec("Replace files", $"These files already exist and will be replaced:\n{listed}",
            YesText: "Replace", NoText: CommonText.Cancel, YesToolTip: "Replace the files", NoToolTip: "Write nothing",
            ShowCancel: false, DefaultIsNo: true);
    }

    /// <summary>The status line after one file per track.</summary>
    public static string Exported(int files, string folder) => $"Exported {Count(files, "PDF file")} to {folder}";

    private ScorePdfOutput AutoOutput() => CheckedTracks.Count > 1 ? ScorePdfOutput.BandScore : ScorePdfOutput.Parts;

    private void SetAll(Func<int, bool> on)
    {
        foreach (var row in Rows) _checked[row.TrackIndex] = row.Enabled && on(row.TrackIndex);
        if (!_outputChosen) Output = AutoOutput();
    }

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
