using TabForge.Models;
using TabForge.Services.Instruments;
using TabForge.Services.Midi;
using TabForge.Text;

// Owns: the File > Import > PDF or picture prompt's texts and rules: the files read and their chips (pages, how each was read, bars to
//   check), one row per track found (checked unless the staff holds notation only, its name, the strings · tuning · bars line), the
//   instrument list (guitar, bass and drums first, then the General MIDI families) and each row's default sound, where each track lands
//   (new tracks numbered in order across the files, or replacing a track of the open song), the Import count and the plan it closes with; for a
//   PDF whose TabForge song was imported, the notice saying so and the file read again from its printed pages in its place.
// Does not own: the window (Avalonia Views/PdfImportPromptWindow), reading the files (the import worker) or building the song (PdfImportMerge).
// Tests: TabForge.Avalonia.Tests.PdfImportPromptTests.
namespace TabForge.Presenters;

/// <summary>One file read for the prompt: its path, the song the import made, what the import found besides it, and its review notice.</summary>
public sealed record PdfImportSource(string Path, SongProject Project, PdfImportFacts? Facts, string? Notice);

/// <summary>One entry of the instrument list: a heading (a family, not choosable), or a sound: a General MIDI program, or the drum kit.</summary>
public sealed record PdfImportInstrument(string Label, int Program, bool Drums, bool Heading);

/// <summary>Where a track lands: a new track (<paramref name="Index"/> = its place among the new tracks) or in place of the open song's track <paramref name="Index"/>.</summary>
public readonly record struct PdfImportLanding(bool New, int Index);

/// <summary>One option of a row's "Lands on" list.</summary>
public sealed record PdfImportLandingOption(string Text, PdfImportLanding Landing);

/// <summary>One row of the prompt: a track found in a file (or a notation-only staff, which gives none).</summary>
public sealed class PdfImportRow
{
    internal PdfImportRow(int file, int track, string name, string detail, int instrument, bool notationOnly)
    {
        File = file; Track = track; Name = name; Detail = detail; Instrument = instrument; NotationOnly = notationOnly; Checked = !notationOnly;
    }

    /// <summary>The file the row belongs to (index into <see cref="PdfImportPromptPresenter.Sources"/>).</summary>
    public int File { get; }
    /// <summary>The track of the file's song; -1 for a notation-only staff.</summary>
    public int Track { get; }
    /// <summary>The track name, editable.</summary>
    public string Name { get; set; }
    /// <summary>The muted line under the name: "6 strings · Drop C · 119 bars", "drum kit · 119 bars · exact", "notation only · no tab".</summary>
    public string Detail { get; }
    /// <summary>The chosen sound (index into <see cref="PdfImportPromptPresenter.Instruments"/>).</summary>
    public int Instrument { get; internal set; }
    public bool NotationOnly { get; }
    public bool Checked { get; internal set; }
    /// <summary>The open song's track this row replaces; null: it lands as a new track.</summary>
    public int? Replaces { get; internal set; }
}

/// <summary>One chosen track for the song: the track (renamed, its sound applied by <see cref="PdfImportMerge"/>), its file and where it lands.</summary>
public sealed record PdfImportPick(PdfImportSource Source, TrackModel Track, string Name, PdfImportInstrument Instrument, PdfImportLanding Landing);

/// <summary>What the prompt closed with: into the open song or a new one, the chosen tracks (new tracks in their order, then the replacements),
/// and every file read in the prompt's order.</summary>
public sealed record PdfImportPlan(bool IntoOpenSong, IReadOnlyList<PdfImportPick> Picks, IReadOnlyList<PdfImportSource> Sources);

public sealed class PdfImportPromptPresenter
{
    public const string Title = "Import PDF", IntoCaption = "Import into", NewSongText = "A new song";
    public const string TrackCaption = "Track found", InstrumentCaption = "Instrument (sound)", LandsOnCaption = "Lands on";
    public const string AddText = "+ Add PDFs…", CancelText = CommonText.Cancel, SkippedText = "Skipped", NoneText = "—";
    public const string VectorChip = "Guitar Pro text", PicturesChip = "Pictures (scan)", AttachedChip = "TabForge song inside";
    public const string NotationDetail = "notation only · no tab", DrumsLabel = "Drums (standard kit)";
    /// <summary>The notice on the card of a PDF that carries a TabForge song, and its button (the file read again, ignoring the song).</summary>
    public const string AttachedNotice = "The TabForge song saved inside this PDF was used, not its printed pages (the two can differ).",
        ReadPagesText = "Read the printed pages instead";
    /// <summary>The line under a track read from notation with no tab (TabForge chose its strings and frets).</summary>
    public const string FromNotationDetail = "notation · frets chosen by TabForge";
    /// <summary>The Add PDFs… picker's filter (the same files File > Import > PDF or picture opens).</summary>
    public const string FileFilter = "Tab PDF or picture (*.pdf;*.png;*.jpg;*.jpeg;*.gif;*.svg)|*.pdf;*.png;*.jpg;*.jpeg;*.gif;*.svg";

    // The sounds a tab track most often wants, first; the drum kit is the one entry that is not a program.
    private static (string Label, int Program)[] Favourites() => new[]
    {
        ("Distortion guitar", 30), ("Overdriven guitar", 29), ("Clean guitar", 27), ("Steel acoustic", 25), ("Nylon acoustic", 24),
        ("Bass (finger)", 33), ("Bass (pick)", 34),
    };
    private const int CleanGuitar = 27, FingerBass = 33;

    /// <summary>The instrument list: the favourites and the drum kit under "Guitar, bass and drums", then every other General MIDI sound under its family.</summary>
    public static IReadOnlyList<PdfImportInstrument> Instruments { get; } = BuildInstruments();

    private readonly List<PdfImportSource> _sources = new();
    private readonly List<PdfImportRow> _rows = new();
    private readonly List<PdfImportRow> _newOrder = new();
    private readonly IReadOnlyList<string> _openTracks;

    /// <param name="openSongTitle">The open song's title when it has content to import into; null: only a new song.</param>
    /// <param name="openTracks">The open song's track names (the Replace options).</param>
    public PdfImportPromptPresenter(IEnumerable<PdfImportSource> sources, string? openSongTitle = null, IReadOnlyList<string>? openTracks = null)
    {
        OpenSongTitle = openSongTitle;
        _openTracks = openSongTitle is null ? Array.Empty<string>() : openTracks ?? Array.Empty<string>();
        Add(sources);
    }

    public IReadOnlyList<PdfImportSource> Sources => _sources;
    public IReadOnlyList<PdfImportRow> Rows => _rows;
    public string? OpenSongTitle { get; }
    public bool CanImportIntoOpenSong => OpenSongTitle is not null;
    public bool IntoOpenSong { get; private set; }

    /// <summary>Adds files read later (Add PDFs…): their rows come after the others, their new tracks after the others' too.</summary>
    public void Add(IEnumerable<PdfImportSource> sources)
    {
        foreach (var source in sources)
        {
            _sources.Add(source);
            var rows = RowsOf(_sources.Count - 1, source);
            _rows.AddRange(rows);
            _newOrder.AddRange(rows.Where(r => r.Checked));
        }
    }

    /// <summary>Whether the file's card offers <see cref="ReadPagesText"/>: the song a TabForge PDF carries was imported.</summary>
    public static bool UsedAttachedSong(PdfImportSource source) => source.Facts?.Kind == PdfReadKind.AttachedSong;

    /// <summary>Puts <paramref name="source"/> (the same file read from its printed pages) in place of file <paramref name="file"/>: its rows
    /// take the old rows' place, and its new tracks the place the first of the old ones had among the new tracks.</summary>
    public void Replace(int file, PdfImportSource source)
    {
        if (file < 0 || file >= _sources.Count) return;
        var old = _rows.Where(r => r.File == file).ToList();
        var at = old.Count > 0 ? _rows.IndexOf(old[0]) : _rows.FindLastIndex(r => r.File < file) + 1;
        var place = _newOrder.FindIndex(old.Contains);
        foreach (var row in old) { _rows.Remove(row); _newOrder.Remove(row); }
        _sources[file] = source;
        var rows = RowsOf(file, source);
        _rows.InsertRange(at, rows);
        if (place >= 0) _newOrder.InsertRange(place, rows.Where(r => r.Checked));
        else foreach (var row in rows.Where(r => r.Checked)) InsertNew(row);
    }

    /// <summary>The rows of one file: a row per track (audio left out), then one per notation-only staff.</summary>
    private static List<PdfImportRow> RowsOf(int file, PdfImportSource source)
    {
        var rows = new List<PdfImportRow>();
        var exact = source.Facts?.Kind == PdfReadKind.AttachedSong;
        for (var t = 0; t < source.Project.Tracks.Count; t++)
        {
            var track = source.Project.Tracks[t];
            if (track.IsAudio) continue;
            var detail = source.Facts?.FromNotation.Contains(t) == true ? FromNotationDetail : Detail(track, exact);
            rows.Add(new PdfImportRow(file, t, track.Name, detail, DefaultInstrument(track, source.Facts?.Kind), notationOnly: false));
        }
        var staves = source.Facts?.NotationOnlyStaves ?? 0;
        for (var s = 0; s < staves; s++)
            rows.Add(new PdfImportRow(file, -1, staves == 1 ? "Notation staff" : $"Notation staff {s + 1}", NotationDetail, -1, notationOnly: true));
        return rows;
    }

    /// <summary>"3 PDFs read · 7 tracks found · choose where each one goes" ("pictures" or "files" when pictures are among them).</summary>
    public string Subtitle
    {
        get
        {
            var pictures = _sources.Count(s => !IsPdf(s.Path));
            var noun = pictures == 0 ? "PDF" : pictures == _sources.Count ? "picture" : "file";
            var tracks = _rows.Count(r => !r.NotationOnly);
            return $"{Count(_sources.Count, noun)} read · {Count(tracks, "track")} found · choose where each one goes";
        }
    }

    public string OpenSongText => $"The open song ({OpenSongTitle})";

    /// <summary>The chips of a file's card: its page count, how it was read, and the bars to check when there are any.</summary>
    public static IReadOnlyList<(string Text, bool Warning)> Chips(PdfImportSource source)
    {
        var chips = new List<(string, bool)>();
        if (source.Facts is { } facts)
        {
            if (facts.Pages > 0) chips.Add((Count(facts.Pages, "page"), false));
            chips.Add((facts.Kind switch { PdfReadKind.Vector => VectorChip, PdfReadKind.Pictures => PicturesChip, _ => AttachedChip }, false));
            if (facts.FlaggedBars > 0) chips.Add(($"{Count(facts.FlaggedBars, "bar")} to check", true));
        }
        return chips;
    }

    /// <summary>The number of checked rows: what Import imports.</summary>
    public int ImportCount => _rows.Count(r => r.Checked);

    public string ImportText => $"Import {Count(ImportCount, "track")}";

    public void SetInto(bool openSong)
    {
        if (openSong && !CanImportIntoOpenSong) return;
        IntoOpenSong = openSong;
        if (openSong) return;
        foreach (var row in _rows.Where(r => r.Replaces is not null).ToList()) { row.Replaces = null; InsertNew(row); }
    }

    public void SetChecked(PdfImportRow row, bool on)
    {
        if (row.NotationOnly || row.Checked == on) return;
        row.Checked = on;
        _newOrder.Remove(row);
        row.Replaces = null;
        if (on) InsertNew(row);
    }

    public void SetInstrument(PdfImportRow row, int index)
    {
        if (IsAllowed(row, index)) row.Instrument = index;
    }

    /// <summary>Whether a row may take a sound: a heading never; the drum kit only for a drum track, a program only for a fretted one.</summary>
    public bool IsAllowed(PdfImportRow row, int index)
    {
        if (row.NotationOnly || index < 0 || index >= Instruments.Count || Instruments[index].Heading) return false;
        return Instruments[index].Drums == IsDrums(row);
    }

    /// <summary>The row's "Lands on" options: the new track places ("Track 3 (new)"), then "Replace: …" for each of the open song's tracks.</summary>
    public IReadOnlyList<PdfImportLandingOption> LandingOptions(PdfImportRow row)
    {
        if (!row.Checked) return Array.Empty<PdfImportLandingOption>();
        var existing = IntoOpenSong ? _openTracks.Count : 0;
        var places = _newOrder.Count + (row.Replaces is null ? 0 : 1);
        var options = Enumerable.Range(0, places).Select(i => new PdfImportLandingOption($"Track {existing + i + 1} (new)", new PdfImportLanding(true, i))).ToList();
        if (IntoOpenSong) options.AddRange(_openTracks.Select((name, i) => new PdfImportLandingOption($"Replace: {name}", new PdfImportLanding(false, i))));
        return options;
    }

    /// <summary>Where the row lands now; null when it is not imported.</summary>
    public PdfImportLanding? Landing(PdfImportRow row) =>
        !row.Checked ? null : row.Replaces is { } replaced ? new PdfImportLanding(false, replaced) : new PdfImportLanding(true, _newOrder.IndexOf(row));

    /// <summary>Moves the row to a new track place (the others keep their order around it), or onto an open song's track (a row that replaced
    /// it before becomes a new track again).</summary>
    public void SetLanding(PdfImportRow row, PdfImportLanding landing)
    {
        if (!row.Checked) return;
        _newOrder.Remove(row);
        if (landing.New)
        {
            row.Replaces = null;
            _newOrder.Insert(Math.Clamp(landing.Index, 0, _newOrder.Count), row);
            return;
        }
        if (!IntoOpenSong || landing.Index < 0 || landing.Index >= _openTracks.Count) { InsertNew(row); return; }
        foreach (var other in _rows.Where(r => r != row && r.Replaces == landing.Index).ToList()) { other.Replaces = null; InsertNew(other); }
        row.Replaces = landing.Index;
    }

    /// <summary>The plan to import: the new tracks in their order, then the replacements in the open song's order.</summary>
    public PdfImportPlan Plan()
    {
        var picks = _newOrder.Select((row, i) => Pick(row, new PdfImportLanding(true, i))).ToList();
        picks.AddRange(_rows.Where(r => r.Checked && r.Replaces is not null).OrderBy(r => r.Replaces).Select(r => Pick(r, new PdfImportLanding(false, r.Replaces!.Value))));
        return new PdfImportPlan(IntoOpenSong, picks, _sources.ToList());
    }

    private PdfImportPick Pick(PdfImportRow row, PdfImportLanding landing)
    {
        var source = _sources[row.File];
        var name = string.IsNullOrWhiteSpace(row.Name) ? source.Project.Tracks[row.Track].Name : row.Name.Trim();
        return new PdfImportPick(source, source.Project.Tracks[row.Track], name, Instruments[row.Instrument], landing);
    }

    // A row checked again, or freed from a replacement, comes back right after the last new track that comes before it in file and track order.
    private void InsertNew(PdfImportRow row)
    {
        var before = _newOrder.FindLastIndex(other => _rows.IndexOf(other) < _rows.IndexOf(row));
        _newOrder.Insert(before + 1, row);
    }

    private bool IsDrums(PdfImportRow row) => _sources[row.File].Project.Tracks[row.Track].Kind == TrackKind.Drums;

    /// <summary>"6 strings · Drop C · 119 bars", "drum kit · 119 bars", with " · exact" for a song a TabForge PDF carried.</summary>
    internal static string Detail(TrackModel track, bool exact)
    {
        var bars = Count(track.Measures.Count, "bar");
        var line = track.Kind == TrackKind.Drums ? $"drum kit · {bars}"
            : $"{Count(track.StringTunings.Count, "string")} · {TuningLabel.Describe(track.StringTunings, track.Kind == TrackKind.Bass).Name} · {bars}";
        return exact ? line + " · exact" : line;
    }

    /// <summary>The sound a row starts with: the kit for drums; the song's own for a song the PDF carried and for a PDF read from its text;
    /// a picture-read guitar Clean guitar and bass Bass (finger) (a picture says nothing about the sound).</summary>
    internal static int DefaultInstrument(TrackModel track, PdfReadKind? kind)
    {
        if (track.Kind == TrackKind.Drums) return IndexOf(drums: true, 0);
        var keep = kind is PdfReadKind.AttachedSong or PdfReadKind.Vector;
        var program = keep ? track.MidiProgram : track.Kind == TrackKind.Bass ? FingerBass : CleanGuitar;
        if (track.Kind == TrackKind.Bass && !keep) program = track.MidiProgram is >= 32 and <= 39 ? track.MidiProgram : FingerBass;
        return IndexOf(drums: false, program);
    }

    private static int IndexOf(bool drums, int program)
    {
        for (var i = 0; i < Instruments.Count; i++)
            if (!Instruments[i].Heading && Instruments[i].Drums == drums && (drums || Instruments[i].Program == program)) return i;
        return IndexOf(drums, CleanGuitar);
    }

    private static List<PdfImportInstrument> BuildInstruments()
    {
        var list = new List<PdfImportInstrument> { new("Guitar, bass and drums", -1, false, true) };
        var favourites = Favourites();
        list.AddRange(favourites.Select(f => new PdfImportInstrument(f.Label, f.Program, false, false)));
        list.Add(new PdfImportInstrument(DrumsLabel, 0, true, false));
        for (var family = 0; family < 16; family++)
        {
            list.Add(new PdfImportInstrument(InstrumentCatalog.Families[family], -1, false, true));
            for (var program = family * 8; program < family * 8 + 8; program++)
                if (favourites.All(f => f.Program != program)) list.Add(new PdfImportInstrument(GeneralMidi.NameOf(program), program, false, false));
        }
        return list;
    }

    private static bool IsPdf(string path) => string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
}
