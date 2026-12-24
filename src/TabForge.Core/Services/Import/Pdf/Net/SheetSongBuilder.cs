using TabForge.Audio.Contracts;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Services.Midi;
using TabForge.Services.Music;
using TabForge.Services.Project;

namespace TabForge.Services.Import;

// Owns: the project made of a song the sheet networks read: its track (guitar or bass, tuning, capo), both voices' beats with their written
//   values, grace notes, ties and techniques, time signatures, repeats, tempo, and the bars to review.
// Does not own: reading the pages (SheetReader), choosing frets for a part with notation only (PdfPitchedTrack) or the notice (PdfSongBuilder).
// Tests: SheetReaderTests.
internal static class SheetSongBuilder
{
    private const double TicksPerSlot = 240, GraceSlots = .5;      // 960 ticks a quarter, a slot is a sixteenth
    private const int ShortestValue = 64;                           // a song holds none shorter; its place in the bar stays exact
    private const int GuessedTempo = 120, BassProgram = 33, LowestGuitar = 35, LowestBass = 23, HighestBass = 63, LowestE = 28;

    public static PdfImportResult Build(SheetSong song, int pages, string path, ImportContext context, string kind)
    {
        if (song.Bars.Count > InputLimits.MaxMeasuresPerTrack) throw new InvalidDataException("The score file contains too many measures.");
        var review = new List<PdfReviewItem>();
        List<SheetSong> parts = [song, .. song.Others];
        if (song.Tempo is null) review.Add(new PdfReviewItem(0, 0, 1, 1, PdfScoreImport.TempoGuessed));
        var title = Path.GetFileNameWithoutExtension(path);
        var project = new SongProject
        {
            Title = title.Length <= InputLimits.MaxTitleLength ? title : title[..InputLimits.MaxTitleLength],
            ImportedFrom = path, Tempo = song.Tempo ?? GuessedTempo, TimeSignatureNumerator = song.Bars[0].Numerator, TimeSignatureDenominator = song.Bars[0].Denominator,
            Tracks = new List<TrackModel>(),
        };
        var budget = new ImportBudget(context);
        for (var t = 0; t < parts.Count; t++) Part(project, parts[t], t, context, budget, review);
        foreach (var same in project.Tracks.GroupBy(t => t.Name).Where(g => g.Count() > 1).ToList())
            foreach (var (track, i) in same.Select((track, i) => (track, i)).ToList()) track.Name += $" {i + 1}";
        ProjectValidator.Validate(project);
        project.IsDirty = false;
        var unique = review.Distinct().ToList();
        context.PdfNotice = PdfSongBuilder.Notice(project, unique, kind);
        context.PdfReview = unique;
        context.PdfFacts = new PdfImportFacts(PdfReadKind.Pictures, pages, unique.Where(r => r.Bar > 0).Select(r => r.Bar).Distinct().Count(), 0)
        {
            FromNotation = Enumerable.Range(0, parts.Count).Where(t => parts[t] is { FromNotation: true, LowerStaff: null }).ToArray(),
        };
        return new PdfImportResult(project, unique);
    }

    private static void Part(SongProject project, SheetSong song, int index, ImportContext context, ImportBudget budget, List<PdfReviewItem> review)
    {
        var piano = song.LowerStaff is not null;
        var (tuning, move) = piano ? (GuitarProTrackConverter.PitchOnlyStrings, 12) : song.FromNotation ? Instrument(song, index, review)
            : (song.Tuning ?? SheetHeader.Standard(song.Strings), 0);
        if (!song.FromNotation && song.Tuning is null) review.Add(new PdfReviewItem(index + 1, 0, 1, 1, PdfScoreImport.TuningGuessed));
        var track = Track(song, tuning, project.Tracks.Select(t => t.MidiChannel).DefaultIfEmpty(-1).Last());
        project.Tracks.Add(track);
        budget.AddMeasures(song.Bars.Count);
        for (var b = 0; b < song.Bars.Count; b++)
        {
            var bar = song.Bars[b];
            var measure = track.Measures[b];
            if ((bar.Numerator, bar.Denominator) != (project.TimeSignatureNumerator, project.TimeSignatureDenominator)) (measure.TimeSigNum, measure.TimeSigDenom) = (bar.Numerator, bar.Denominator);
            (measure.RepeatStart, measure.RepeatEnd) = (bar.RepeatStart, bar.RepeatEnd);
            if (bar.Unsure) review.Add(new PdfReviewItem(index + 1, b + 1, bar.Page, bar.System, PdfScoreImport.LengthMismatch));
            else if (bar.Beats.Count == 0) review.Add(new PdfReviewItem(index + 1, b + 1, bar.Page, bar.System, PdfScoreImport.NothingRead));
            else if (bar.Doubtful) review.Add(new PdfReviewItem(index + 1, b + 1, bar.Page, bar.System, song.FromNotation ? PdfScoreImport.PitchUnsure : PdfScoreImport.FretUnsure));
            var slots = MusicTime.BarSlots(bar.Numerator, bar.Denominator);
            var read = song.LowerStaff is { } under ? SheetParts.OneVoice(bar.Beats, 0).Concat(SheetParts.OneVoice(under[b].Beats, 1)).ToList() : bar.Beats;
            var beats = b == 0 && !bar.Unsure ? AtItsEnd(read, slots) : read;
            // More beats than the bar has room for (a tab with no note values and few bar lines): the bar grows, no note is left out.
            var most = beats.Where(e => !e.Grace).GroupBy(e => e.Voice).Select(g => g.Count()).DefaultIfEmpty(0).Max();
            if (most > slots && beats.Where(e => !e.Grace).Max(e => e.Onset + e.Length) > slots * TicksPerSlot + 4)
            {
                (measure.TimeSigNum, measure.TimeSigDenom) = (Math.Min(InputLimits.MaxTimeSignatureNumerator, (most + 3) / 4), 4);
                slots = MusicTime.BarSlots(measure.TimeSigNum.Value, 4);
            }
            var upper = Cells(track, beats.Where(e => e.Voice == 0).ToList(), slots, move);
            var lower = Cells(track, beats.Where(e => e.Voice == 1).ToList(), slots, move);
            var second = lower.Any(c => c.Notes.Count > 0);
            if (!upper.Any(c => c.Notes.Count > 0) && second) (upper, second) = (lower, false);
            measure.Cells = upper;
            if (second) measure.Voice2Cells = lower;
            budget.AddCells(upper.Count + (second ? lower.Count : 0));
            var notes = 0;
            budget.AddNotes(upper.Sum(c => c.Notes.Count) + (second ? lower.Sum(c => c.Notes.Count) : 0), ref notes);
        }
        if (song.FromNotation && !piano)
            PdfPitchedTrack.Finger(track, index, song.Bars.Select(b => new PdfBar { Numerator = b.Numerator, Denominator = b.Denominator }).ToList(), context, review);
        Join(track);
        GuitarProImporter.LinkTieOrigins(track);
    }

    // A pickup is written as a short first bar; it leads into the second one, so it stands at the end of its own.
    private static List<SheetBeat> AtItsEnd(List<SheetBeat> beats, int slots)
    {
        var missing = (int)Math.Round(slots * TicksPerSlot) - beats.Select(e => e.Onset + (e.Grace ? 0 : e.Length)).DefaultIfEmpty(0).Max();
        return missing <= 2 || beats.Count == 0 ? beats : beats.Select(e => e with { Onset = e.Onset + missing }).ToList();
    }

    private static TrackModel Track(SheetSong song, int[] tuning, int channel)
    {
        var piano = song.LowerStaff is not null;
        var bass = !piano && tuning.Length <= 5 && tuning[^1] < LowestGuitar;
        var highest = song.Bars.SelectMany(b => b.Beats).SelectMany(e => e.Notes).Select(n => n.Fret).DefaultIfEmpty(0).Max();
        var track = new TrackModel
        {
            Name = piano ? "Piano" : bass ? "Bass" : "Guitar", Kind = piano ? TrackKind.Keys : bass ? TrackKind.Bass : TrackKind.Guitar, StringTunings = tuning.ToList(), Capo = song.Capo,
            NumberOfFrets = Math.Clamp(Math.Max(piano ? 36 : 24, highest), 1, InputLimits.MaxFrets), MidiChannel = GuitarProTrackConverter.NextMelodicChannel(channel),
            Measures = Enumerable.Range(1, song.Bars.Count).Select(i => new MeasureModel { Number = i, Clef = piano ? Clefs.Treble : Clefs.Guitar }).ToList(),
        };
        if (bass) (track.MidiProgram, track.InstrumentName) = (BassProgram, GeneralMidi.NameOf(BassProgram));
        if (piano) (track.MidiProgram, track.InstrumentName) = (0, GeneralMidi.NameOf(0));
        return track;
    }

    // A part with notation only: the printed tuning, else guitar or bass by its clef, and the octaves that bring it onto that neck.
    // Some programs print guitar music where it sounds, others an octave above.
    private static (int[] Tuning, int Move) Instrument(SheetSong song, int index, List<PdfReviewItem> review)
    {
        var pitches = song.Bars.SelectMany(b => b.Beats).SelectMany(e => e.Notes).Select(n => n.Midi).ToList();
        if (pitches.Count == 0) return (song.Tuning ?? SheetHeader.Standard(song.BassClef ? 4 : 6), 0);
        int low = pitches.Min(), high = pitches.Max(), move = 0;
        var bass = song.BassClef && high <= HighestBass && low >= LowestBass;
        int least = song.Tuning?.Min() ?? (bass ? LowestBass : LowestGuitar), most = (song.Tuning?.Max() ?? 64) + 24;
        while (low + move < least) move += 12;
        while (high + move > most && low + move - 12 >= least) move -= 12;
        if (move != 0) review.Add(new PdfReviewItem(index + 1, 0, 1, 1, PdfPitchedTrack.OctaveMoved));
        return (song.Tuning ?? SheetHeader.Standard(!bass ? 6 : low + move < LowestE ? 5 : 4), move);
    }

    /// <summary>One voice of a bar as cells: a cell per slot, each beat at its onset (finer onsets kept as <see cref="TabCell.RhythmicPosition"/>).</summary>
    private static List<TabCell> Cells(TrackModel track, List<SheetBeat> beats, int slots, int move)
    {
        var cells = new List<TabCell>();
        var end = beats.Where(e => !e.Grace).Select(e => e.Onset + e.Length).DefaultIfEmpty(0).Max() / TicksPerSlot;
        var pack = end > slots + .02 ? slots / end : 1;                   // values that run past the bar are drawn together to fit it
        var grid = new int[slots / 4 + 2];
        var graces = new List<TabNote>();
        var last = 0.0;
        var (room, left) = (0, beats.Count(e => !e.Grace));                  // where the next beat of a drawn-together bar may start, how many are to come
        foreach (var beat in beats)
        {
            var notes = beat.Notes.Select(n => Note(track, n, move)).ToList();
            if (beat.Grace) { foreach (var n in notes) (n.IsGraceNote, n.GraceOnsetOffsetSlots, n.GraceDurationSlots) = (true, -GraceSlots, GraceSlots); graces.AddRange(notes); continue; }
            double at = beat.Onset / TicksPerSlot, length = beat.Length / TicksPerSlot;
            var pieces = new List<(double Position, (double Slots, int Den, int Dots, int Tuplet) Option)>();
            if (pack == 1) pieces.Add((at, (length, beat.Denominator, beat.Dots, beat.Tuplet.Notes)));
            else
            {
                left--;
                if (room >= slots) continue;
                var from = Math.Clamp((int)Math.Round(at * pack), room, Math.Max(room, slots - left - 1));
                var to = Math.Clamp((int)Math.Round((at + length) * pack), from + 1, Math.Max(from + 1, slots - left));
                room = to;
                pieces = MidiToSong.Pieces(from, to - from, grid);
            }
            var first = true;
            var tab = beat.Notes.All(n => n.Midi == 0);
            foreach (var (position, option) in pieces)
            {
                var cell = new TabCell
                {
                    DurationDenominator = Math.Min(ShortestValue, option.Den), Dots = option.Dots, IsRest = beat.Rest, TupletNumerator = option.Tuplet, IsTriplet = option.Tuplet == 3,
                    TupletDenominator = option.Tuplet == 0 ? 0 : pack == 1 ? beat.Tuplet.Of : 2,
                    Accent = first && beat.Notes.Any(n => (n.Marks & SheetMarks.Accent) != 0) ? 1 : 0, Staccato = first && beat.Notes.Any(n => (n.Marks & SheetMarks.Staccato) != 0),
                };
                if (first && !beat.Rest) cell.Notes.AddRange(graces);
                foreach (var note in notes)
                {
                    if (cell.Notes.Any(n => !n.IsGraceNote && (tab ? n.StringIndex == note.StringIndex : n.MidiValue == note.MidiValue))) continue;
                    var own = first ? note : note.Clone();
                    if (!first) { own.Tied = true; own.Techniques.Clear(); own.BendPoints.Clear(); }
                    cell.Notes.Add(own);
                }
                graces.Clear();
                var index = Math.Max((int)Math.Floor(position + 1e-9), cells.Count);
                while (cells.Count < index) cells.Add(new TabCell());
                cell.RhythmicPosition = Math.Abs(position - Math.Round(position)) < 1e-9 && index == (int)Math.Round(position) && last <= position + 1e-9 ? null : Math.Round(position, 6);
                cells.Add(cell);
                last = Math.Max(last, position + MusicTime.CellSlots(cell));
                first = false;
            }
        }
        while (cells.Count < slots) cells.Add(new TabCell());
        return cells;
    }

    private static TabNote Note(TrackModel track, SheetNote read, int move)
    {
        var pitch = read.Midi + move;
        var (s, fret) = read.Midi > 0 ? PdfPitchedTrack.Place(track.StringTunings, pitch) : (read.String, read.Fret);
        bool Has(SheetMarks mark) => (read.Marks & mark) != 0;
        var note = new TabNote
        {
            StringIndex = s, Fret = fret, MidiValue = read.Midi > 0 ? pitch : track.NoteMidi(s, fret), Tied = Has(SheetMarks.Tied), Dead = Has(SheetMarks.Dead), Ghost = Has(SheetMarks.Ghost),
        };
        if (note.Tied) return note;                                       // a tied note carries on its first note's marks
        if (Has(SheetMarks.PalmMute)) note.Techniques.Add(TechniqueNames.PalmMute);
        if (Has(SheetMarks.LetRing)) note.Techniques.Add(TechniqueNames.LetRing);
        if (Has(SheetMarks.Vibrato)) note.Techniques.Add(TechniqueNames.Vibrato);
        if (Has(SheetMarks.Harmonic)) note.Techniques.Add(TechniqueNames.Harmonic);
        if (Has(SheetMarks.Hopo)) note.Techniques.Add(TechniqueNames.Hopo);
        if (Has(SheetMarks.Slide)) note.Techniques.Add(TechniqueNames.ShiftSlide);
        if (!Has(SheetMarks.Bend)) return note;
        note.Techniques.Add(TechniqueNames.Bend);                         // the usual bend: a whole tone, reached after a third of the note
        note.BendPoints.AddRange(new[] { new BendPointModel { Offset = 0, Value = 0 }, new BendPointModel { Offset = 20, Value = 4 }, new BendPointModel { Offset = 60, Value = 4 } });
        return note;
    }

    // Slides get the pitch they reach and slurs their two ends, from the next note on the same string.
    private static void Join(TrackModel track)
    {
        foreach (var voice in new Func<MeasureModel, List<TabCell>>[] { m => m.Cells, m => m.Voice2Cells })
        {
            var open = new Dictionary<int, TabNote>();
            foreach (var cell in track.Measures.SelectMany(voice).Where(c => c.IsRest || c.Notes.Count > 0))
            {
                var now = new Dictionary<int, TabNote>();
                foreach (var note in cell.Notes)
                {
                    if (open.TryGetValue(note.StringIndex, out var before) && !note.Tied)
                    {
                        if (before.Techniques.Contains(TechniqueNames.ShiftSlide)) before.SlideTargetMidi = note.MidiValue;
                        if (before.Techniques.Contains(TechniqueNames.Hopo) && note.Techniques.Contains(TechniqueNames.Hopo) && before.Fret != note.Fret)
                        {
                            before.Techniques.Add(TechniqueNames.HopoOrigin);
                            note.Techniques.Add(TechniqueNames.HopoDestination);
                        }
                    }
                    open[note.StringIndex] = now[note.StringIndex] = note;
                }
                open = now;
            }
        }
    }
}
