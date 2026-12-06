using System.Text;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Services.Midi;
using TabForge.Services.Music;
using TabForge.Services.Project;

namespace TabForge.Services.Import;

// Owns: turning the bars a PDF import read into a song: tuning per track, bars with time signature, tempo and section, beats fitted to
//   the bar (exact values when they add up, else placed by x and flagged), the budget and validation, and the review notice text.
// Does not own: reading the PDF (PdfScoreImport and the readers it calls).
// Tests: PdfImportTests.
/// <summary>Builds the <see cref="SongProject"/> of a PDF import with the same bar and cell rules as the MIDI import.</summary>
internal static class PdfSongBuilder
{
    private const int MaxNoticeChars = 1_900;

    public static PdfImportResult Build(PdfPageSet set, List<PdfSystem> systems, List<PdfBar> bars, List<PdfReviewItem> review, string path, ImportContext context,
        string kind = "PDF import")
    {
        if (bars.Count > InputLimits.MaxMeasuresPerTrack) throw new InvalidDataException("The score file contains too many measures.");
        var first = set.Pages[0];
        var tempo = bars.Select(b => b.Tempo).FirstOrDefault(t => t is not null);
        if (tempo is null) review.Add(new PdfReviewItem(0, 0, 1, 1, PdfScoreImport.TempoGuessed));
        var project = new SongProject
        {
            Title = Clip(PdfHeader.Title(first, set) ?? Path.GetFileNameWithoutExtension(path), InputLimits.MaxTitleLength),
            ImportedFrom = path,
            Tempo = tempo ?? 120,
            TimeSignatureNumerator = bars[0].Numerator,
            TimeSignatureDenominator = bars[0].Denominator,
            Tracks = new List<TrackModel>(),
        };
        var legend = PdfHeader.Legend(first, set, systems[0].Units[0].Tab.Spacing);
        var tuneDown = set.Pages.Take(1).Select(PdfHeader.TuneDown).First();
        var budget = new ImportBudget(context);
        var channel = -1;
        var trackCount = bars[0].Beats.Length;
        for (var t = 0; t < trackCount; t++)
        {
            var strings = systems.First(s => s.Units.Count > t).Units[t].Tab.Ys.Length;
            var tuning = legend is { } known && known.Length == strings ? known : PdfHeader.StandardTuning(strings).Select(p => p - tuneDown).ToArray();
            if ((legend is null || legend.Length != strings) && tuneDown == 0) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, PdfScoreImport.TuningGuessed));
            channel = GuitarProTrackConverter.NextMelodicChannel(channel);
            project.Tracks.Add(BuildTrack(bars, t, tuning, trackCount, channel, budget, review));
        }
        ApplyBars(project, bars);
        foreach (var track in project.Tracks) GuitarProImporter.LinkTieOrigins(track);
        ProjectValidator.Validate(project);
        project.IsDirty = false;
        var unique = review.DistinctBy(r => (r.Track, r.Bar, r.Reason)).ToList();
        context.PdfNotice = Notice(project, unique, kind);
        return new PdfImportResult(project, unique);
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length];

    private static TrackModel BuildTrack(List<PdfBar> bars, int t, int[] tuning, int trackCount, int channel, ImportBudget budget, List<PdfReviewItem> review)
    {
        var bass = tuning.Length <= 5 && tuning[^1] < 35;
        var maxFret = bars.Where(b => b.Beats[t] is not null).SelectMany(b => b.Beats[t]!).SelectMany(b => b.Frets).Select(f => f.Fret).DefaultIfEmpty(0).Max();
        var track = new TrackModel
        {
            Name = trackCount > 1 ? $"Track {t + 1}" : bass ? "Bass" : "Guitar",
            Kind = bass ? TrackKind.Bass : TrackKind.Guitar,
            StringTunings = tuning.ToList(),
            NumberOfFrets = Math.Clamp(Math.Max(24, maxFret), 1, InputLimits.MaxFrets),
            MidiChannel = channel,
            Measures = Enumerable.Range(1, bars.Count).Select(i => new MeasureModel { Number = i }).ToList(),
        };
        if (bass) { track.MidiProgram = 33; track.InstrumentName = GeneralMidi.NameOf(33); }
        budget.AddMeasures(bars.Count);
        for (var b = 0; b < bars.Count; b++)
        {
            var beats = bars[b].Beats[t];
            if (beats is null || beats.All(beat => beat.IsRest)) continue;   // an empty bar plays as a whole-bar rest
            var slots = MusicTime.BarSlots(bars[b].Numerator, bars[b].Denominator);
            var cells = Fit(track, beats, slots, bars[b].EndX, out var reason);
            if (reason is not null) review.Add(new PdfReviewItem(t + 1, b + 1, bars[b].Page, bars[b].System, reason));
            budget.AddCells(cells.Count);
            var notes = 0;
            budget.AddNotes(cells.Sum(c => c.Notes.Count), ref notes);
            track.Measures[b].Cells = cells;
        }
        return track;
    }

    /// <summary>The cells of one bar: the written values when they add up to the bar, else onsets spread by x over the bar (and a reason).</summary>
    private static List<TabCell> Fit(TrackModel track, List<PdfBeat> beats, int slots, double endX, out string? reason)
    {
        reason = null;
        var known = beats.All(b => b.Denominator > 0);
        var lengths = beats.Select(b => b.Denominator > 0 ? 16.0 / b.Denominator * (b.Dots > 0 ? 1.5 : 1) * (b.Tuplet == 3 ? 2.0 / 3 : 1) : 0).ToList();
        var onsets = new List<double>();
        if (known && Math.Abs(lengths.Sum() - slots) < 1e-6)
        {
            var at = 0.0;
            foreach (var length in lengths) { onsets.Add(at); at += length; }
        }
        else
        {
            reason = known ? PdfScoreImport.LengthMismatch : PdfScoreImport.RhythmGuessed;
            var used = beats.Take(slots).ToList();
            beats = used;
            var x0 = used[0].X;
            var span = Math.Max(1e-6, endX - x0);
            for (var i = 0; i < used.Count; i++)
            {
                var slot = Math.Round((used[i].X - x0) / span * slots);
                slot = Math.Clamp(slot, i == 0 ? 0 : onsets[^1] + 1, slots - (used.Count - i));
                onsets.Add(slot);
            }
            lengths = onsets.Select((o, i) => (i + 1 < onsets.Count ? onsets[i + 1] : slots) - o).ToList();
        }
        var cells = new List<TabCell>();
        var lastEnd = 0.0;
        var grid = new int[slots / 4 + 2];
        for (var i = 0; i < beats.Count; i++)
        {
            var pieces = reason is null
                ? new List<(double Position, (double Slots, int Den, int Dots, int Tuplet) Option)> { (onsets[i], (lengths[i], beats[i].Denominator, beats[i].Dots, beats[i].Tuplet)) }
                : MidiToSong.Pieces(onsets[i], lengths[i], grid);
            var firstPiece = true;
            foreach (var (position, option) in pieces)
            {
                var cell = new TabCell
                {
                    DurationDenominator = option.Den, Dots = option.Dots, IsRest = beats[i].IsRest, Accent = firstPiece && beats[i].Accent ? 1 : 0,
                    TupletNumerator = option.Tuplet, TupletDenominator = option.Tuplet > 0 ? 2 : 0, IsTriplet = option.Tuplet == 3,
                };
                foreach (var fret in beats[i].Frets.Where(f => f.String < track.StringTunings.Count))
                {
                    var note = new TabNote
                    {
                        StringIndex = fret.String, Fret = fret.Fret, MidiValue = track.NoteMidi(fret.String, fret.Fret), Tied = beats[i].Tied || !firstPiece,
                        Dead = fret.Dead, Ghost = fret.Ghost,
                    };
                    if (beats[i].PalmMute) note.Techniques.Add(TechniqueNames.PalmMute);
                    if (cell.Notes.All(n => n.StringIndex != note.StringIndex)) cell.Notes.Add(note);
                }
                // The editor's rule (as the MIDI import): the index is the onset slot unless an earlier long beat pushed it.
                var index = Math.Max((int)Math.Floor(position + 1e-9), cells.Count);
                while (cells.Count < index) cells.Add(new TabCell());
                cell.RhythmicPosition = Math.Abs(position - Math.Round(position)) < 1e-9 && index == (int)Math.Round(position) && lastEnd <= position + 1e-9 ? null : Math.Round(position, 6);
                cells.Add(cell);
                lastEnd = Math.Max(lastEnd, position + MusicTime.CellSlots(cell));
                firstPiece = false;
            }
        }
        while (cells.Count < slots) cells.Add(new TabCell());
        return cells;
    }

    /// <summary>Time signature changes, tempo changes and sections live on the bars of every track; a section also gets its marker.</summary>
    private static void ApplyBars(SongProject project, List<PdfBar> bars)
    {
        var running = project.Tempo;
        for (var b = 0; b < bars.Count; b++)
        {
            var bar = bars[b];
            var change = bar.Tempo is { } tempo && tempo != running && b > 0 ? tempo : (int?)null;
            if (bar.Tempo is { } next) running = next;
            var section = bar.Section is { } name ? Clip(name, InputLimits.MaxTitleLength) : null;
            foreach (var track in project.Tracks)
            {
                var measure = track.Measures[b];
                if (bar.Numerator != project.TimeSignatureNumerator || bar.Denominator != project.TimeSignatureDenominator)
                {
                    measure.TimeSigNum = bar.Numerator;
                    measure.TimeSigDenom = bar.Denominator;
                }
                measure.TempoChange = change;
                if (section is not null) measure.SectionName = section;
            }
            if (section is not null && project.Markers.Count < InputLimits.MaxMarkers)
                project.Markers.Add(new MarkerModel { MeasureIndex = b, Title = section, ColorHex = NamedColourSwatches.Sections[project.Markers.Count % NamedColourSwatches.Sections.Count].Hex });
        }
    }

    /// <summary>"PDF import: 1 track, 119 bars; 7 bars need review (rhythm guessed: 5, ...)." then the items, within the notice size the worker carries.</summary>
    internal static string Notice(SongProject project, List<PdfReviewItem> review, string kind = "PDF import")
    {
        var bars = project.Tracks.Count == 0 ? 0 : project.Tracks.Max(t => t.Measures.Count);
        var text = new StringBuilder($"{kind}: {project.Tracks.Count} track{(project.Tracks.Count == 1 ? "" : "s")}, {bars} bars; ");
        var flagged = review.Where(r => r.Bar > 0).Select(r => r.Bar).Distinct().Count();
        if (review.Count == 0) return text.Append("nothing needs review.").ToString();
        text.Append(flagged == 1 ? "1 bar needs review" : $"{flagged} bars need review");
        text.Append(" (").Append(string.Join(", ", review.GroupBy(r => r.Reason).Select(g => $"{g.Key}: {g.Count()}"))).Append("). Review:");
        var multi = project.Tracks.Count > 1;
        for (var i = 0; i < review.Count; i++)
        {
            var r = review[i];
            var where = r.Bar == 0 ? (multi && r.Track > 0 ? $"track {r.Track}" : "song") : $"{(multi && r.Track > 0 ? $"track {r.Track}, " : "")}bar {r.Bar} (page {r.Page}, system {r.System})";
            var item = $" {where}: {r.Reason};";
            if (text.Length + item.Length > MaxNoticeChars) return text.Append($" … and {review.Count - i} more.").ToString();
            text.Append(item);
        }
        return text.ToString().TrimEnd(';') + ".";
    }
}
