using TabForge.Documents;
using TabForge.Models;
using TabForge.Plugins;
using TabForge.Services.Bars;
using TabForge.Services.Import;
using TabForge.Services.Music;

namespace TabForge.Features.DrumsToTab;

/// <summary>How File > Import > Audio to drum tab lands: whether the song takes the recording's tempo and time signature, which track gets the
/// notes (-1 = a new drum track) and the first bar (from 0).</summary>
public sealed record DrumImportOptions(bool MatchTempo, int Track, int StartBar);

// Owns: writing a drum transcription into the open song as one undo step: the song's tempo and time signature from the start bar when the
//   recording should set them, bars added at the end when the part is longer than the song, and the hits written into a new drum track or
//   the chosen one (its bars from the start bar replaced), each beat's hits as one cell on the bar's sixteenth slots (triplets and finer
//   placed by their exact position), with velocity, ghost notes (soft hits) and accents (hard hits).
// Does not own: finding the hits (DrumHitDetector, DrumGrid) or the window (DrumsToTabWindow).
// Tests: DrumRestTests (the rests it writes).
public static class DrumImport
{
    public const string NewTrackName = "Drums (imported)";
    public const string UndoLabel = "Import drums";
    private const int GhostBelow = 45, AccentFrom = 120;
    private const int KickLine = 36;

    /// <summary>The song's drum tracks as (index, name), the choices for "Put the notes on" besides a new track.</summary>
    public static IReadOnlyList<(int Index, string Name)> DrumTracks(SongProject song) =>
        song.Tracks.Select((t, i) => (t, i)).Where(x => x.t.IsDrumTrack).Select(x => (x.i, x.t.Name)).ToList();

    public static bool Apply(IEditableDocument document, DrumTranscription found, DrumImportOptions options) =>
        DocumentEdits.Run(document, project =>
        {
            if (found.Notes.Count == 0) return false;
            Write(project, found, options);
            document.Selection.Rebind(project);
            return true;
        }, label: UndoLabel).Changed;

    /// <summary>The edit itself (also for a new song): <paramref name="project"/> is changed in place.</summary>
    public static void Write(SongProject project, DrumTranscription found, DrumImportOptions options)
    {
        var start = Math.Max(0, options.StartBar);
        var master = project.MasterBarTrack;
        if (options.MatchTempo && found.BarMap.Count == 0)
        {
            var bpm = (int)Math.Round(found.Bpm);
            if (master is not null && start < master.Measures.Count)
            {
                var bar = master.Measures[start];
                bar.TimeSigNum = found.BeatsPerBar;
                bar.TimeSigDenom = 4;
                if (start == 0) project.Tempo = bpm; else bar.TempoChange = bpm;
            }
            if (start == 0) { project.Tempo = bpm; project.TimeSignatureNumerator = found.BeatsPerBar; project.TimeSignatureDenominator = 4; }
        }

        // Every hit at its global sixteenth position from the start bar, then walked onto the song's own bars.
        var spb = 4.0;   // sixteenths per beat (quarter-note beats)
        // Each bar's first beat counted from the start bar, so bars of different lengths follow one another.
        var barBeat = new int[found.Bars + 1];
        for (var b = 0; b < found.Bars; b++) barBeat[b + 1] = barBeat[b] + found.BarAt(b).Beats;
        var hits = found.Notes.Select(n => (Pos: ((n.Bar < barBeat.Length ? barBeat[n.Bar] : n.Bar * found.BeatsPerBar) + n.Beat + n.Step / (double)n.Division) * spb, Note: n, Div: n.Division)).ToList();
        var lastPos = hits.Count == 0 ? 0 : hits.Max(h => h.Pos);

        TrackModel track;
        if (options.Track >= 0 && options.Track < project.Tracks.Count) track = project.Tracks[options.Track];
        else
        {
            track = new TrackModel
            {
                Name = NewTrackName, Kind = TrackKind.Drums, MidiChannel = 9, MidiProgram = 0,
                StringTunings = new List<int> { 49, 42, 48, 38, 43, KickLine },   // the six lines GuitarProImporter.DrumLine writes to
                Rig = new RigPreset { Name = "Acoustic Kit", ArticulationMap = "GM Drums" },
            };
            var bars = Math.Max(1, project.Tracks.Count == 0 ? 0 : project.Tracks.Max(t => t.Measures.Count));
            var template = master?.Measures;
            for (var i = 0; i < bars; i++)
                track.Measures.Add(new MeasureModel { Number = i + 1, TimeSigNum = template?.ElementAtOrDefault(i)?.TimeSigNum, TimeSigDenom = template?.ElementAtOrDefault(i)?.TimeSigDenom });
            project.Tracks.Add(track);
        }

        // A five-line drum track has no line for the kick, so its number would not show in the tab.
        if (track.StringTunings.Count == 5) track.StringTunings.Add(KickLine);

        if (options.MatchTempo && found.BarMap.Count > 0) WriteBarMap(project, found, start);

        // Grow the song until the part fits, then find each bar's start position.
        while (true)
        {
            double room = 0;
            for (var b = start; b < track.Measures.Count; b++) room += MusicTime.BarSlots(project, b);
            if (room > lastPos) break;
            BarGrid.AppendBars(project, Math.Max(1, (int)Math.Ceiling((lastPos - room + 1) / Math.Max(1, MusicTime.BarSlots(project, track.Measures.Count - 1)))));
        }
        var barStart = new List<double>();
        double at = 0;
        for (var b = start; b < track.Measures.Count && at <= lastPos; b++) { barStart.Add(at); at += MusicTime.BarSlots(project, b); }

        // The bars the part covers start empty (replace), sized to their time signature.
        for (var i = 0; i < barStart.Count; i++)
        {
            var m = track.Measures[start + i];
            m.Cells = Enumerable.Range(0, MusicTime.BarSlots(project, start + i)).Select(_ => new TabCell()).ToList();
            m.Voice2Cells = new();
        }

        // A beat's cells share its division (the finest its hits need), so a triplet beat is written in triplets from its first hit.
        var beatDivision = hits.GroupBy(h => (int)Math.Floor(h.Pos / spb + 1e-9)).ToDictionary(g => g.Key, g => g.Select(h => h.Div).Aggregate(1, Lcm));
        foreach (var group in hits.GroupBy(h => Math.Round(h.Pos, 6)).OrderBy(g => g.Key))
        {
            var pos = group.Key;
            var i = barStart.FindLastIndex(s => s <= pos + 1e-9);
            if (i < 0) continue;
            var measure = track.Measures[start + i];
            var slot = pos - barStart[i];
            var cell = FreeCell(measure, slot);
            if (cell is null) continue;
            SetDuration(cell, beatDivision[(int)Math.Floor(pos / spb + 1e-9)]);
            if (Math.Abs(slot - Math.Round(slot)) > 1e-6 || measure.Cells.IndexOf(cell) != (int)Math.Round(slot)) cell.RhythmicPosition = Math.Round(slot, 6);
            foreach (var (_, note, _) in group)
            {
                var midi = DrumPieces.Midi(note.Piece);
                if (cell.Notes.Any(n => n.MidiValue == midi)) continue;
                cell.Notes.Add(new TabNote
                {
                    StringIndex = GuitarProImporter.DrumLine(midi), Fret = midi, MidiValue = midi,
                    Velocity = Math.Clamp(note.Velocity, 1, 127), Ghost = note.Velocity < GhostBelow,
                });
                if (note.Velocity >= AccentFrom) cell.Accent = 1;
            }
        }
        foreach (var i in Enumerable.Range(0, barStart.Count)) Lengthen(project, track.Measures[start + i], start + i);
        BarRangeEditor.Renumber(track);
    }

    // The recording's bars as the song's own: each bar's time signature where it changes, and a tempo change (mix table) wherever the
    // tempo moves, from the start bar on.
    private static void WriteBarMap(SongProject project, DrumTranscription found, int start)
    {
        var need = start + found.BarMap.Count - BarRangeEditor.MaxMeasures(project);
        if (need > 0) BarGrid.AppendBars(project, need);
        var running = start == 0 ? -1 : -2;
        var signature = -1;
        for (var i = 0; i < found.BarMap.Count; i++)
        {
            var bar = found.BarMap[i];
            if (bar.Beats != signature)
            {
                if (start + i == 0) BarSignatures.SetSongTime(project, bar.Beats, 4);
                else BarSignatures.SetTime(project, start + i, bar.Beats, 4, untilNextChange: false);
                signature = bar.Beats;
            }
            else if (BarSignatures.TimeAt(project, start + i) != (bar.Beats, 4))
                BarSignatures.SetTime(project, start + i, bar.Beats, 4, untilNextChange: false);
            var bpm = (int)Math.Round(bar.Bpm);
            if (bpm == running) continue;
            if (start + i == 0) project.Tempo = bpm;
            foreach (var track in project.Tracks)
                if (start + i < track.Measures.Count) track.Measures[start + i].TempoChange = start + i == 0 ? null : bpm;
            running = bpm;
        }
    }

    // The cell at the slot's index, or the next free one (its exact position is then written on it) when a finer onset already took it.
    private static TabCell? FreeCell(MeasureModel measure, double slot)
    {
        var idx = (int)Math.Round(slot);
        while (idx < measure.Cells.Count && measure.Cells[idx].Notes.Count > 0) idx++;
        if (idx >= Services.Files.InputLimits.MaxCellsPerMeasure) return null;
        while (measure.Cells.Count <= idx) measure.Cells.Add(new TabCell());
        return measure.Cells[idx];
    }

    // The beat's division as a written value: 1 quarter, 2 eighths, 4 sixteenths, 8 thirty-seconds; 3, 6 and 12 the triplets of 8, 16, 32.
    private static void SetDuration(TabCell cell, int division)
    {
        var triplet = division % 3 == 0;
        var plain = triplet ? division / 3 * 2 : division;
        cell.DurationDenominator = Math.Clamp(4 * plain, 4, 64);
        cell.Dots = 0;
        cell.IsTriplet = triplet;
        cell.TupletNumerator = triplet ? 3 : 0;
        cell.TupletDenominator = triplet ? 2 : 0;
    }

    private static int Lcm(int a, int b) { int x = a, y = b; while (y != 0) (x, y) = (y, x % y); return Math.Min(48, a / x * b); }

    // Each plain (not triplet) hit's written length. With the note-length network, the length a tab writer would likeliest write that
    // ends by the next hit (DrumNotation); without it, the longest plain value that fits, kept within its beat unless it is on the beat,
    // so a lone kick reads as a quarter or an eighth rather than a sixteenth and rests.
    private static void Lengthen(SongProject project, MeasureModel measure, int bar)
    {
        var slots = MusicTime.BarSlots(project, bar);
        var beats = MusicTime.BeatOnsets(measure.Cells).ToList();
        static IEnumerable<DrumPiece> Pieces(TabCell c) => c.Notes.Select(n => DrumPieces.FromMidi(n.MidiValue)).OfType<DrumPiece>();
        for (var i = 0; i < beats.Count; i++)
        {
            var cell = beats[i].Cell;
            if (cell.TupletNumerator != 0) continue;
            var start = beats[i].Start;
            var next = i + 1 < beats.Count ? beats[i + 1].Start : slots;
            if (DrumNotation.IsAvailable)
            {
                var prev = i > 0 ? beats[i - 1].Start : start - 4;
                var inBeat = beats.Count(b => Math.Floor(b.Start / 4 + 1e-9) == Math.Floor(start / 4 + 1e-9));
                var x = DrumNotation.Features(start, prev, next, slots, Pieces(cell), i + 1 < beats.Count ? Pieces(beats[i + 1].Cell) : Array.Empty<DrumPiece>(), inBeat, beats.Count);
                if (DrumNotation.Choose(x, next - start) is { } written) { cell.DurationDenominator = written.Denominator; cell.Dots = written.Dots; continue; }
            }
            var gap = next - start;
            // Never across a beat line a written sixteenth grid would not show: keep it within the quarter it starts in, unless on the beat.
            var beatEnd = Math.Floor(start / 4 + 1e-9) * 4 + 4;
            if (Math.Abs(start % 4) > 1e-6) gap = Math.Min(gap, beatEnd - start);
            var den = gap >= 16 ? 1 : gap >= 8 ? 2 : gap >= 4 ? 4 : gap >= 2 ? 8 : gap >= 1 ? 16 : gap >= 0.5 ? 32 : 64;
            cell.DurationDenominator = den;
        }
        DrumRests.Complete(measure, slots);
    }
}
