using TabForge.Documents;
using TabForge.Models;
using TabForge.Services.Bars;
using TabForge.Services.Files;
using TabForge.Services.Midi;
using TabForge.Services.Tracks;

namespace TabForge.Presenters;

// Owns: turning the Import PDF prompt's plan into a song: a new song holding the chosen tracks in their order (title, tempo, time signatures,
//   sections and the master bars from the file of the track placed first, shorter tracks filled with empty bars, a line when the files' bars
//   differ), or the chosen tracks added to (or replacing tracks of) the open song as one undo step, fitted to its bar count and to its master
//   bars (bar settings, sections, repeats, endings, directions, double bars), a replacing track taking over the replaced track's id (links,
//   Band layout rows and kept scales follow it); each track's name and sound; and the import notice with every file's review items under its
//   file name.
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
        // The file of the track placed first gives the song: that track becomes the master bar track (bar tempos, sections, repeats), so the
        // title, tempo and source path come from the same file.
        var song = chosen[0].Source.Project;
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
        CheckFits(document.Project, plan);
        return DocumentEdits.Run(document, project =>
        {
            if (plan.Picks.Count == 0) return false;
            var bars = Math.Max(1, project.Tracks.Count == 0 ? 0 : project.Tracks.Max(t => t.Measures.Count));
            // Read before any track is replaced: replacing the master bar track must not lose the song's bar marks.
            var master = project.MasterBarTrack;
            foreach (var pick in plan.Picks.Where(p => !p.Landing.New))
            {
                if (pick.Landing.Index >= project.Tracks.Count) continue;
                var old = project.Tracks[pick.Landing.Index];
                var track = Prepare(pick, project, old);
                FitToSong(track, master, bars, pick, notes);
                project.Tracks[pick.Landing.Index] = track;
            }
            foreach (var pick in plan.Picks.Where(p => p.Landing.New).OrderBy(p => p.Landing.Index))
            {
                var track = Prepare(pick, project);
                FitToSong(track, master, bars, pick, notes);
                project.Tracks.Add(track);
            }
            document.Selection.Rebind(project);   // a replaced track leaves the selection (the undo step keeps it: it was taken before)
            return true;
        }, label: UndoLabel).Changed;
    }

    /// <summary>
    /// Refuses (with the reason) tracks the open song cannot take: more than <see cref="InputLimits.MaxTracks"/> tracks, or a song over the
    /// project limits once they are in. Checked on copies before the edit, since the validator repairs what it reads and an edit is not undone.
    /// </summary>
    private static void CheckFits(SongProject song, PdfImportPlan plan)
    {
        var tracks = song.Tracks.Count + plan.Picks.Count(p => p.Landing.New);
        if (tracks > InputLimits.MaxTracks)
            throw new InvalidDataException($"The song would have {tracks} tracks, and a song holds at most {InputLimits.MaxTracks}. Choose fewer tracks.");
        if (plan.Picks.Count == 0) return;
        try
        {
            // Copied through the undo encoder (it clones and validates without reaching into the project services from here).
            var encoder = new ProjectStateEncoder();
            var trial = encoder.Restore(encoder.Encode(song), null, validate: false);
            var bars = Math.Max(1, trial.Tracks.Count == 0 ? 0 : trial.Tracks.Max(t => t.Measures.Count));
            // In the order the edit places them: replacements, then the new tracks.
            foreach (var pick in plan.Picks.Where(p => !p.Landing.New).Concat(plan.Picks.Where(p => p.Landing.New).OrderBy(p => p.Landing.Index)))
            {
                if (!pick.Landing.New && pick.Landing.Index >= trial.Tracks.Count) continue;
                var track = encoder.Restore(encoder.Encode(new SongProject { Tracks = { pick.Track } }), null, validate: false).Tracks[0];
                Fit(track, bars);
                TakeId(track, trial, pick.Landing.New ? null : trial.Tracks[pick.Landing.Index]);
                if (pick.Landing.New) trial.Tracks.Add(track);
                else trial.Tracks[pick.Landing.Index] = track;
            }
            encoder.Restore(encoder.Encode(trial), null, validate: true);
        }
        catch (InvalidDataException ex) { throw new InvalidDataException("The chosen tracks do not fit into the open song: " + ex.Message, ex); }
    }

    /// <summary>A replacing track takes over the id of the track it replaces (sidechain and MIDI-out links, Band layout rows and kept scales name
    /// tracks by id); a new track gets a new id when <paramref name="song"/> already has one with its id (a TabForge PDF of this very song keeps
    /// its tracks' ids).</summary>
    private static void TakeId(TrackModel track, SongProject song, TrackModel? replaced)
    {
        if (replaced is not null) track.Id = replaced.Id;
        else if (song.Tracks.Any(t => !ReferenceEquals(t, track) && t.Id == track.Id)) track.Id = Guid.NewGuid();
    }

    /// <summary>The import notice: the own notice of every file a track was imported from (a file whose rows were all unchecked is not reported),
    /// under its file name, then the merge's lines; null when there is nothing to say.</summary>
    public static string? Notice(PdfImportPlan plan, IEnumerable<string> notes)
    {
        var parts = plan.Sources.Where(s => plan.Picks.Any(p => ReferenceEquals(p.Source, s)) && !string.IsNullOrWhiteSpace(s.Notice))
            .Select(s => $"{Path.GetFileName(s.Path)}: {s.Notice}").ToList();
        parts.AddRange(notes);
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>The track with its new name and sound, on a free MIDI channel of <paramref name="song"/> (a replacement keeps the replaced track's).</summary>
    private static TrackModel Prepare(PdfImportPick pick, SongProject song, TrackModel? replaced = null)
    {
        var track = pick.Track;
        track.Name = pick.Name;
        TakeId(track, song, replaced);
        if (track.Kind == TrackKind.Drums) track.MidiChannel = 9;
        else
        {
            track.MidiProgram = pick.Instrument.Program;
            track.InstrumentName = GeneralMidi.NameOf(pick.Instrument.Program);
            track.MidiChannel = replaced is { Kind: not TrackKind.Drums, IsAudio: false } ? replaced.MidiChannel : NewTrackFactory.FindMidiChannel(song);
        }
        return track;
    }

    /// <summary>Fits a track to the open song: cut or filled to its bar count, and each bar takes the marks of the song's master bar
    /// (<paramref name="master"/>, read before any replacement; bars are global): its settings, section, repeats, endings, directions and double bar,
    /// so a track that replaces the master bar track keeps the song's form.</summary>
    private static void FitToSong(TrackModel track, TrackModel? master, int bars, PdfImportPick pick, List<string> notes)
    {
        var read = track.Measures.Count;
        if (read != bars)
            notes.Add($"{Path.GetFileName(pick.Source.Path)}: {pick.Name} has {read} bars and the song {bars}: {(read < bars ? "filled with empty bars" : $"cut to {bars} bars")}");
        Fit(track, bars);
        if (master is null || ReferenceEquals(master, track)) return;
        for (var i = 0; i < bars && i < master.Measures.Count; i++)
        {
            var (from, to) = (master.Measures[i], track.Measures[i]);
            BarGrid.CopyBarSettings(from, to);
            (to.SectionName, to.Directions, to.IsDoubleBar) = (from.SectionName, from.Directions, from.IsDoubleBar);
            (to.RepeatStart, to.RepeatEnd, to.RepeatCount) = (from.RepeatStart, from.RepeatEnd, from.RepeatCount);
            (to.AlternateEnding, to.AlternateEndingMask) = (from.AlternateEnding, from.AlternateEndingMask);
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
