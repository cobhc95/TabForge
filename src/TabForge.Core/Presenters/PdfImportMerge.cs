using TabForge.Documents;
using TabForge.Models;
using TabForge.Services.Bars;
using TabForge.Services.Midi;
using TabForge.Services.Tracks;

namespace TabForge.Presenters;

// Owns: turning the Import PDF prompt's plan into a song: a new song holding the chosen tracks in their order (tempo, time signatures and
//   sections from the first file that has chosen tracks, shorter tracks filled with empty bars, a line when the files' bars differ), or the
//   chosen tracks added to (or replacing tracks of) the open song as one undo step, fitted to its bar count and bar settings; each track's
//   name and sound; and the import notice with every file's review items under its file name.
// Does not own: the choices (PdfImportPromptPresenter), reading the files (the import worker) or the tabs and messages (MainWindowFile).
// Tests: TabForge.Avalonia.Tests.PdfImportPromptTests.
/// <summary>Builds the result of a multi-file PDF import.</summary>
public static class PdfImportMerge
{
    public const string UndoLabel = "Import PDF";

    /// <summary>A new song of the plan's tracks (the caller validates it); <paramref name="notes"/> gets a line for each thing the person should know.</summary>
    public static SongProject NewSong(PdfImportPlan plan, List<string> notes)
    {
        if (plan.Picks.Count == 0) throw new InvalidOperationException("Nothing was chosen to import.");
        var chosen = plan.Picks.Where(p => p.Landing.New).OrderBy(p => p.Landing.Index).ToList();
        var files = chosen.Select(p => p.Source).Distinct().OrderBy(s => IndexOf(plan.Sources, s)).ToList();
        // Read before any track moves: the bars each file was read with and their time signatures.
        var reads = files.Select(s => (File: Path.GetFileName(s.Path), Bars: Bars(s), Shape: Shape(s))).ToList();
        // The first file with a chosen track gives the song (title, tempo, signatures and sections live on its project and its bars).
        var song = files[0].Project;
        song.Tracks = new List<TrackModel>();
        foreach (var pick in chosen) song.Tracks.Add(Prepare(pick, song));
        var longest = song.Tracks.Max(t => t.Measures.Count);
        foreach (var track in song.Tracks) Fit(track, longest);
        if (reads.Select(r => r.Bars).Distinct().Count() > 1)
            notes.Add($"the files have different bar counts ({string.Join(", ", reads.Select(r => $"{r.File}: {r.Bars}"))}): shorter tracks were filled with empty bars to {longest}");
        if (reads.Select(r => r.Shape).Distinct().Count() > 1)
            notes.Add("the files' bars differ (time signatures): each track keeps its bars as read");
        song.IsDirty = false;
        return song;
    }

    /// <summary>Adds the plan's tracks to the open song (new ones at the end in their order, replacements in place) as one undo step, each fitted to the
    /// song's bar count and bar settings; false when nothing changed.</summary>
    public static bool IntoSong(IEditableDocument document, PdfImportPlan plan, List<string> notes)
    {
        return DocumentEdits.Run(document, project =>
        {
            if (plan.Picks.Count == 0) return false;
            var bars = Math.Max(1, project.Tracks.Count == 0 ? 0 : project.Tracks.Max(t => t.Measures.Count));
            foreach (var pick in plan.Picks.Where(p => !p.Landing.New))
            {
                if (pick.Landing.Index >= project.Tracks.Count) continue;
                var old = project.Tracks[pick.Landing.Index];
                var track = Prepare(pick, project, old);
                FitToSong(track, project, bars, pick, notes);
                project.Tracks[pick.Landing.Index] = track;
            }
            foreach (var pick in plan.Picks.Where(p => p.Landing.New).OrderBy(p => p.Landing.Index))
            {
                var track = Prepare(pick, project);
                FitToSong(track, project, bars, pick, notes);
                project.Tracks.Add(track);
            }
            document.Selection.Rebind(project);   // a replaced track leaves the selection (the undo step keeps it: it was taken before)
            return true;
        }, label: UndoLabel).Changed;
    }

    /// <summary>The import notice: every file's own notice under its file name, then the merge's lines; null when there is nothing to say.</summary>
    public static string? Notice(IEnumerable<PdfImportSource> sources, IEnumerable<string> notes)
    {
        var parts = sources.Where(s => !string.IsNullOrWhiteSpace(s.Notice)).Select(s => $"{Path.GetFileName(s.Path)}: {s.Notice}").ToList();
        parts.AddRange(notes);
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>The track with its new name and sound, on a free MIDI channel of <paramref name="song"/> (a replacement keeps the replaced track's).</summary>
    private static TrackModel Prepare(PdfImportPick pick, SongProject song, TrackModel? replaced = null)
    {
        var track = pick.Track;
        track.Name = pick.Name;
        if (track.Kind == TrackKind.Drums) track.MidiChannel = 9;
        else
        {
            track.MidiProgram = pick.Instrument.Program;
            track.InstrumentName = GeneralMidi.NameOf(pick.Instrument.Program);
            track.MidiChannel = replaced is { Kind: not TrackKind.Drums, IsAudio: false } ? replaced.MidiChannel : NewTrackFactory.FindMidiChannel(song);
        }
        return track;
    }

    /// <summary>Fits a track to the open song: cut or filled to its bar count, and each bar takes the song's bar settings (bars are global).</summary>
    private static void FitToSong(TrackModel track, SongProject song, int bars, PdfImportPick pick, List<string> notes)
    {
        var read = track.Measures.Count;
        if (read != bars)
            notes.Add($"{Path.GetFileName(pick.Source.Path)}: {pick.Name} has {read} bars and the song {bars}: {(read < bars ? "filled with empty bars" : $"cut to {bars} bars")}");
        Fit(track, bars);
        var reference = song.Tracks.FirstOrDefault(t => t != track && t.Measures.Count > 0);
        if (reference is null) return;
        for (var i = 0; i < bars && i < reference.Measures.Count; i++)
        {
            BarGrid.CopyBarSettings(reference.Measures[i], track.Measures[i]);
            track.Measures[i].SectionName = reference.Measures[i].SectionName;
        }
    }

    /// <summary>Cuts a track to <paramref name="bars"/> bars or fills it with empty bars (the last bar's clef), numbered in order.</summary>
    internal static void Fit(TrackModel track, int bars)
    {
        if (track.Measures.Count > bars) track.Measures.RemoveRange(bars, track.Measures.Count - bars);
        var last = track.Measures.LastOrDefault();
        while (track.Measures.Count < bars) track.Measures.Add(new MeasureModel { Clef = last?.Clef ?? Clefs.Guitar });
        BarRangeEditor.Renumber(track);
    }

    private static int IndexOf(IReadOnlyList<PdfImportSource> sources, PdfImportSource source)
    {
        for (var i = 0; i < sources.Count; i++) if (ReferenceEquals(sources[i], source)) return i;
        return int.MaxValue;
    }

    // The bars a file was read with (every track of one file has the same count) and the time signatures they carry.
    private static int Bars(PdfImportSource source) => source.Project.Tracks.Count == 0 ? 0 : source.Project.Tracks.Max(t => t.Measures.Count);

    private static string Shape(PdfImportSource source)
    {
        var first = source.Project.Tracks.FirstOrDefault();
        return first is null ? "" : string.Join(",", first.Measures.Where(m => m.TimeSigNum is not null).Select(m => $"{m.Number}:{m.TimeSigNum}/{m.TimeSigDenom}"))
            + $"|{source.Project.TimeSignatureNumerator}/{source.Project.TimeSignatureDenominator}";
    }
}
