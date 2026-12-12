using System.Text;
using TabForge.Audio.Contracts;
using TabForge.Models;
using TabForge.Plugins;
using TabForge.Services.Files;
using TabForge.Services.Midi;
using TabForge.Services.Music;
using TabForge.Services.Project;

namespace TabForge.Services.Import;

// Owns: turning the bars a PDF import read into a song: tuning per track (a drum staff of GM numbers becomes a drum track, a grand staff a
//   piano: its treble staves at the written pitch, its lower staff the second voice of a bar where both sound), bars with time signature,
//   tempo, section and repeats, beats fitted to
//   the bar (exact values when they add up, else placed by x and flagged), the budget and validation, and the review notice text.
// Does not own: reading the PDF (PdfScoreImport and the readers it calls).
// Tests: PdfImportTests, PdfSheetSampleTests (the owner's Master of Puppets piano sheet).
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
            Title = Clip(Readable(PdfHeader.Title(first, set)) ?? Path.GetFileNameWithoutExtension(path), InputLimits.MaxTitleLength),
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
        var pitched = new List<int>();
        for (var t = 0; t < trackCount; t++)
        {
            var system = systems.First(s => s.Units.Count > t);
            var tab = system.Units[t].Tab;
            var strings = tab.Ys.Length;
            if (system.Units[t].Lower is not null)
            {
                // A grand staff is a piano: its written pitches on octave "strings", as a pitch-only track from Guitar Pro is (no fingering).
                // Each staff keeps its own rhythm: the lower staff is the second voice of a bar where both sound, else the bar's one voice.
                channel = GuitarProTrackConverter.NextMelodicChannel(channel);
                Written(set, systems, bars, t);
                var piano = BuildTrack(bars, t, GuitarProTrackConverter.PitchOnlyStrings, trackCount, channel, budget, review, keys: true);
                var lower = BuildTrack(bars, t, GuitarProTrackConverter.PitchOnlyStrings, trackCount, channel, budget, review, keys: true, lower: true);
                for (var b = 0; b < bars.Count; b++)
                {
                    if (!lower.Measures[b].Cells.Any(c => c.Notes.Count > 0)) continue;
                    if (piano.Measures[b].Cells.Any(c => c.Notes.Count > 0)) piano.Measures[b].Voice2Cells = lower.Measures[b].Cells;
                    else piano.Measures[b].Cells = lower.Measures[b].Cells;
                }
                project.Tracks.Add(piano);
                continue;
            }
            if (PdfPitchedTrack.IsPitched(bars, t))
            {
                var clef = set.Pages[system.Page - 1].Raster?.ClefOf(tab).Clef ?? RasterClef.Treble;
                var open = PdfPitchedTrack.Prepare(bars, t, clef, review);
                channel = GuitarProTrackConverter.NextMelodicChannel(channel);
                project.Tracks.Add(BuildTrack(bars, t, open, trackCount, channel, budget, review));
                pitched.Add(t);
                continue;
            }
            if (IsDrumTab(bars, t))
            {
                project.Tracks.Add(BuildTrack(bars, t, DrumKitLines(), trackCount, 9, budget, review, drums: true));
                continue;
            }
            var tuning = legend is { } known && known.Length == strings ? known : PdfHeader.StandardTuning(strings).Select(p => p - tuneDown).ToArray();
            if (first.Raster is { } raster) tuning = PictureTuning(raster, tab, t, strings, review) ?? tuning;
            else if ((legend is null || legend.Length != strings) && tuneDown == 0) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, PdfScoreImport.TuningGuessed));
            channel = GuitarProTrackConverter.NextMelodicChannel(channel);
            project.Tracks.Add(BuildTrack(bars, t, tuning, trackCount, channel, budget, review));
            if (first.Raster?.Tuning is { Capo: > 0 } label) project.Tracks[^1].Capo = label.Capo;
        }
        ApplyBars(project, bars);
        foreach (var t in pitched) PdfPitchedTrack.Finger(project.Tracks[t], t, bars, context, review);
        foreach (var track in project.Tracks) GuitarProImporter.LinkTieOrigins(track);
        ProjectValidator.Validate(project);
        project.IsDirty = false;
        var unique = review.DistinctBy(r => (r.Track, r.Bar, r.Reason)).ToList();
        context.PdfNotice = Notice(project, unique, kind);
        context.PdfReview = unique;
        context.PdfFacts = new PdfImportFacts(kind == PdfScoreImport.VectorKind ? PdfReadKind.Vector : PdfReadKind.Pictures, set.Pages.Count,
            unique.Where(r => r.Bar > 0).Select(r => r.Bar).Distinct().Count(), systems.Max(s => s.NotationOnlyStaves))
        {
            FromNotation = pitched,
        };
        return new PdfImportResult(project, unique);
    }

    /// <summary>Open strings read from letters, unconfirmed by the tuning's name, that sit at one shift from standard tuning but for one string
    /// (not a lowest string dropped a whole tone further): that string's letter was misread, and it takes the shift too.</summary>
    private static int[] OneMisread(int[] highToLow)
    {
        var standard = PdfHeader.StandardTuning(highToLow.Length);
        if (standard.Length != highToLow.Length || highToLow.Length < 4) return highToLow;
        var shifts = highToLow.Select((p, i) => p - standard[i]).ToList();
        var shift = shifts.GroupBy(d => d).MaxBy(g => g.Count())!;
        if (shift.Count() != highToLow.Length - 1) return highToLow;
        var odd = shifts.FindIndex(d => d != shift.Key);
        if (odd == highToLow.Length - 1 && shifts[odd] == shift.Key - 2) return highToLow;
        return standard.Select(p => p + shift.Key).ToArray();
    }

    /// <summary>A picture import's tuning for track <paramref name="t"/>: letters beside its first tab staff, else the page's label (made for
    /// the first track: a band score prints one label, so other tracks take it, or its shift from standard, with a review item), else null
    /// with "standard tuning assumed" in the review.</summary>
    private static int[]? PictureTuning(RasterReading raster, PdfStaff tab, int t, int strings, List<PdfReviewItem> review)
    {
        var label = raster.Tuning;
        if (raster.StaffTuning(tab) is { } letters && letters.Length == strings)
            return label is { Confirmed: true, HighToLow: { } named } && named.SequenceEqual(letters) ? letters : OneMisread(letters);
        var read = label?.HighToLow ?? (label?.Name is { } name ? RasterTuning.ByName(name, strings) : null);
        if (read is not null && read.Length == strings)
        {
            if (label is not { Confirmed: true }) read = OneMisread(read);
            if (label!.HighToLow is not null && !label.Confirmed) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, PdfScoreImport.TuningUnconfirmed));
            if (t > 0) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, PdfScoreImport.TuningFromFirstTrack));
            return read;
        }
        if (read is not null && t > 0)
        {
            // Another string count (a bass under a guitar's label): the same shift from standard when the label is a shifted standard.
            var standard = PdfHeader.StandardTuning(read.Length);
            var shift = read[0] - standard[0];
            if (read.Select((p, i) => p - standard[i]).All(d => d == shift))
            {
                review.Add(new PdfReviewItem(t + 1, 0, 1, 1, PdfScoreImport.TuningFromFirstTrack));
                return PdfHeader.StandardTuning(strings).Select(p => p + shift).ToArray();
            }
        }
        review.Add(new PdfReviewItem(t + 1, 0, 1, 1, PdfScoreImport.TuningGuessed));
        return null;
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length];

    /// <summary>The text, or null when it holds control characters (a font with its own encoding shows codes, not letters).</summary>
    private static string? Readable(string? text) => text is null || text.Any(char.IsControl) ? null : text;

    // The kit lines of a drum track (as the Guitar Pro import gives one): cymbals, hi-hat, high toms, snare, low toms, kick.
    private static int[] DrumKitLines() => new[] { 49, 42, 48, 38, 43, 36 };

    /// <summary>A drum staff as TabForge prints one: every number a General MIDI drum (27 to 87) on a line of the kit (a Guitar Pro kit has six,
    /// one per group: GuitarProImporter.DrumLine). A guitar's frets do not reach 27; a few misread numbers are allowed. The track gets the
    /// six-line kit whatever was printed, as the Guitar Pro import gives it.</summary>
    private static bool IsDrumTab(List<PdfBar> bars, int t)
    {
        var notes = bars.Where(b => b.Beats.Length > t && b.Beats[t] is not null).SelectMany(b => b.Beats[t]!).SelectMany(b => b.Frets).Where(f => !f.Dead).ToList();
        return notes.Count >= 8 && notes.Count(f => f.Fret is >= 27 and <= 87) >= 0.9 * notes.Count;
    }

    /// <summary>A piano's treble staves at the written pitch: the picture's pitch reader gives a treble staff a guitar's pitch, an octave below
    /// (a bass staff as written).</summary>
    private static void Written(PdfPageSet set, List<PdfSystem> systems, List<PdfBar> bars, int t)
    {
        foreach (var bar in bars)
        {
            var system = systems.FirstOrDefault(s => s.Page == bar.Page && s.Number == bar.System && s.Units.Count > t);
            if (system is null) continue;
            foreach (var (staff, beats) in new[] { (system.Units[t].Tab, bar.Beats[t]), (system.Units[t].Lower, bar.Lower.GetValueOrDefault(t)) })
            {
                if (staff is null || beats is null || set.Pages[system.Page - 1].Raster?.ClefOf(staff).Clef is not RasterClef.Treble) continue;
                foreach (var beat in beats)
                    for (var i = 0; i < beat.Frets.Count; i++)
                        if (beat.Frets[i].Pitch > 0) beat.Frets[i] = beat.Frets[i] with { Pitch = beat.Frets[i].Pitch + 12 };
            }
        }
    }

    private static TrackModel BuildTrack(List<PdfBar> bars, int t, IReadOnlyList<int> tuning, int trackCount, int channel, ImportBudget budget, List<PdfReviewItem> review,
        bool drums = false, bool keys = false, bool lower = false)
    {
        List<PdfBeat>? Beats(PdfBar bar) => lower ? bar.Lower.GetValueOrDefault(t) : bar.Beats[t];
        var bass = !drums && !keys && tuning.Count <= 5 && tuning[^1] < 35;
        var maxFret = bars.Select(Beats).Where(b => b is not null).SelectMany(b => b!).SelectMany(b => b.Frets).Select(f => f.Fret).DefaultIfEmpty(0).Max();
        var track = new TrackModel
        {
            Name = trackCount > 1 ? $"Track {t + 1}" : drums ? "Drums" : bass ? "Bass" : keys ? "Piano" : "Guitar",
            Kind = drums ? TrackKind.Drums : bass ? TrackKind.Bass : keys ? TrackKind.Keys : TrackKind.Guitar,
            StringTunings = tuning.ToList(),
            NumberOfFrets = Math.Clamp(Math.Max(keys ? 36 : 24, maxFret), 1, InputLimits.MaxFrets),
            MidiChannel = channel,
            Measures = Enumerable.Range(1, bars.Count).Select(i => new MeasureModel { Number = i, Clef = keys ? Clefs.Treble : Clefs.Guitar }).ToList(),
        };
        if (bass) { track.MidiProgram = 33; track.InstrumentName = GeneralMidi.NameOf(33); }
        if (keys) { track.MidiProgram = 0; track.InstrumentName = GeneralMidi.NameOf(0); }
        if (drums)
        {
            track.MidiProgram = 0;
            track.InstrumentName = GeneralMidi.DrumKit;
            track.Rig = new RigPreset { Name = "Imported Drum Kit", ArticulationMap = "GM Drums" };
        }
        budget.AddMeasures(bars.Count);
        for (var b = 0; b < bars.Count; b++)
        {
            var beats = Beats(bars[b]);
            var slots = MusicTime.BarSlots(bars[b].Numerator, bars[b].Denominator);
            if (beats is null || beats.All(beat => beat.IsRest))
            {
                // An empty bar plays as a whole-bar rest; rests read that do not fill the bar (a whole rest does) mean its notes were missed.
                if (beats is { Count: > 0 } && !beats.Any(r => r.Denominator == 1)
                    && Math.Abs(beats.Sum(r => r.Slots) - slots) > 1e-6)
                    review.Add(new PdfReviewItem(t + 1, b + 1, bars[b].Page, bars[b].System, PdfScoreImport.LengthMismatch));
                continue;
            }
            var cells = Fit(track, beats, slots, bars[b].EndX, out var reason);
            if (reason is not null) review.Add(new PdfReviewItem(t + 1, b + 1, bars[b].Page, bars[b].System, reason));
            budget.AddCells(cells.Count);
            var notes = 0;
            budget.AddNotes(cells.Sum(c => c.Notes.Count), ref notes);
            track.Measures[b].Cells = cells;
        }
        return track;
    }

    /// <summary>One beat of a bar with no value read, the others read: it gets what the bar leaves when that is one plain or dotted value
    /// (a whole note with no stem at the end of a piece).</summary>
    private static bool FillOne(List<PdfBeat> beats, int slots)
    {
        if (beats.Count(b => b.Denominator <= 0) != 1) return false;
        var left = slots - beats.Sum(b => b.Slots);
        if (Plain(left) is not { } value) return false;
        var beat = beats.First(b => b.Denominator <= 0);
        (beat.Denominator, beat.Dots) = value;
        return true;
    }

    /// <summary>A bar of one voice: the values that add up to the bar at least cost. A note RhythmNet read costs the natural log of the odds
    /// against its value plus <see cref="Disagree"/> when that is not the value the reader gave it (rests and tuplets kept); a note with no
    /// value read may take any plain, dotted or triplet value, costing <see cref="Unread"/> times how far (log ratio) it strays from the
    /// length its distance to the next note gives. None found leaves the bar as read.</summary>
    private static void Repair(List<PdfBeat> beats, int slots, double endX)
    {
        if (beats.Count == 0 || beats.Any(b => b.Voiced is { Count: > 1 })) return;
        var unread = beats.Count(b => b.Denominator <= 0);
        if (unread > 3) return;
        var fits = unread == 0 && Math.Abs(beats.Sum(b => b.Slots) - slots) < 1e-6;
        if (fits) return;
        const int unit = 24;   // 24ths of a sixteenth: a dotted 32nd is 18, a triplet eighth 32
        var perX = slots / Math.Max(1e-6, endX - beats[0].X);
        var target = slots * unit;
        var n = beats.Count;
        // A noisy bar of hundreds of beats or a misread long bar (32/1) would make the table below tens of MB: such a bar stays as read.
        if ((long)(n + 1) * (target + 1) > 1 << 18) return;
        var choices = new List<(int Length, double Cost, int Den, int Dots, int Tuplet)>[n];
        for (var i = 0; i < n; i++)
        {
            var b = beats[i];
            choices[i] = new();
            if (b.Denominator <= 0)
            {
                var gap = ((i + 1 < n ? beats[i + 1].X : endX) - b.X) * perX;
                if (gap <= 0) return;
                foreach (var den in new[] { 1, 2, 4, 8, 16, 32 })
                    foreach (var (dots, tuplet) in new[] { (0, 0), (1, 0), (0, 3) })
                    {
                        var length = PdfBeat.Length(den, dots, tuplet);
                        choices[i].Add(((int)Math.Round(length * unit), Unread * Math.Abs(Math.Log(length / gap)), den, dots, tuplet));
                    }
                continue;
            }
            if (b.Odds is not { } odds || b.Tuplet != 0 || b.Dots > 1)
            {
                var len = b.Slots * unit;
                if (Math.Abs(len - Math.Round(len)) > 1e-6) return;
                choices[i].Add(((int)Math.Round(len), 0, b.Denominator, b.Dots, b.Tuplet));
                continue;
            }
            for (var k = 0; k < odds.Length; k++)
            {
                var (den, dots) = RhythmNet.Value(k);
                var len = PdfBeat.Length(den, dots) * unit;
                if (Math.Abs(len - Math.Round(len)) > 1e-6 || odds[k] < 1e-4f) continue;
                choices[i].Add(((int)Math.Round(len), -Math.Log(odds[k]) + ((den, dots) == (b.Denominator, b.Dots) ? 0 : Disagree), den, dots, 0));
                if (dots == 0) choices[i].Add(((int)Math.Round(len * 2 / 3), -Math.Log(odds[k]) + ((den, dots) == (b.Denominator, b.Dots) ? 0 : Disagree) + Triplet, den, 0, 3));
            }
        }
        var cost = new double[n + 1, target + 1];
        var pick = new int[n + 1, target + 1];
        for (var i = 0; i <= n; i++) for (var t = 0; t <= target; t++) cost[i, t] = double.PositiveInfinity;
        cost[0, 0] = 0;
        for (var i = 0; i < n; i++)
            for (var t = 0; t <= target; t++)
            {
                if (double.IsPositiveInfinity(cost[i, t])) continue;
                for (var c = 0; c < choices[i].Count; c++)
                {
                    var (len, cc, _, _, _) = choices[i][c];
                    if (t + len > target || cost[i, t] + cc >= cost[i + 1, t + len]) continue;
                    cost[i + 1, t + len] = cost[i, t] + cc;
                    pick[i + 1, t + len] = c;
                }
            }
        if (double.IsPositiveInfinity(cost[n, target])) return;
        var at = target;
        for (var i = n; i > 0; i--)
        {
            var c = choices[i - 1][pick[i, at]];
            (beats[i - 1].Denominator, beats[i - 1].Dots, beats[i - 1].Tuplet) = (c.Den, c.Dots, c.Tuplet);
            at -= c.Length;
        }
    }


    /// <summary>The cost of a value other than the one the reader gave a note (chosen on the training songs: 0.5, 2 and 4 tried).</summary>
    private const double Disagree = 4;

    /// <summary>The cost per unit of log ratio between a value given to a note the reader could not read and the length its spacing gives (chosen on the training songs: 1, 2
    /// and 4 tried, nearly alike).</summary>
    private const double Unread = 4;

    /// <summary>The extra cost of reading a note RhythmNet valued as a triplet of that value, for bars that do not add up as read
    /// (chosen on the training songs: 1, 2 and 4 tried, nearly alike).</summary>
    private const double Triplet = 2;

    /// <summary>The plain or dotted value (whole to 32nd) that lasts <paramref name="slots"/> sixteenths, or null.</summary>
    private static (int Den, int Dots)? Plain(double slots)
    {
        foreach (var den in new[] { 1, 2, 4, 8, 16, 32 })
            foreach (var dots in new[] { 0, 1, 2 })
                if (Math.Abs(PdfBeat.Length(den, dots) - slots) < 1e-6) return (den, dots);
        return null;
    }

    /// <summary>The cells of one bar: the written values when they add up to the bar, else onsets spread by x over the bar (and a reason).</summary>
    private static List<TabCell> Fit(TrackModel track, List<PdfBeat> beats, int slots, double endX, out string? reason)
    {
        reason = null;
        var filled = FillOne(beats, slots);
        Repair(beats, slots, endX);
        var known = beats.All(b => b.Denominator > 0);
        var lengths = beats.Select(b => b.Slots).ToList();
        var onsets = new List<double>();
        var voiced = false;
        if (known && Math.Abs(lengths.Sum() - slots) < 1e-6)
        {
            var at = 0.0;
            foreach (var length in lengths) { onsets.Add(at); at += length; }
        }
        else if (PdfVoices.Onsets(beats, slots) is { } times)
        {
            // Two voices that each fill the bar: every column starts where its voice has got to, and lasts until the next column starts.
            (beats, onsets) = PdfVoices.Merge(beats, times);
            lengths = onsets.Select((o, i) => (i + 1 < onsets.Count ? onsets[i + 1] : slots) - o).ToList();
            voiced = true;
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
        var written = reason is null && !voiced;
        if (written && filled) reason = PdfScoreImport.RhythmFilled;
        // Two voices' columns that each last one plain or dotted value are written as that value (Pieces works in sixteenths, so a dotted
        // sixteenth and a 32nd would be lost).
        var plain = voiced ? lengths.Select(Plain).ToList() : null;
        var exact = written || plain is not null && plain.All(p => p is not null);
        var cells = new List<TabCell>();
        var lastEnd = 0.0;
        var grid = new int[slots / 4 + 2];
        for (var i = 0; i < beats.Count; i++)
        {
            var pieces = exact
                ? new List<(double Position, (double Slots, int Den, int Dots, int Tuplet) Option)>
                {
                    (onsets[i], written ? (lengths[i], beats[i].Denominator, beats[i].Dots, beats[i].Tuplet) : (lengths[i], plain![i]!.Value.Den, plain[i]!.Value.Dots, 0)),
                }
                : MidiToSong.Pieces(onsets[i], lengths[i], grid);
            var firstPiece = true;
            foreach (var (position, option) in pieces)
            {
                var cell = new TabCell
                {
                    DurationDenominator = option.Den, Dots = option.Dots, IsRest = beats[i].IsRest, Accent = firstPiece && beats[i].Accent ? 1 : 0,
                    TupletNumerator = option.Tuplet, TupletDenominator = option.Tuplet > 0 ? 2 : 0, IsTriplet = option.Tuplet == 3,
                };
                var drums = track.Kind == TrackKind.Drums;
                foreach (var fret in beats[i].Frets.Where(f => (f.Pitch > 0 || f.String < track.StringTunings.Count) && !(drums && (f.Dead || f.Fret > MidiLimits.Max))))
                {
                    // A drum number is the GM sound itself (as the Guitar Pro import keeps it), on its kit group's line; a pitch read from notation
                    // takes a first place on the neck (the fingering engine chooses the real one once the song is built).
                    var (stringIndex, fretNumber) = fret.Pitch > 0 ? PdfPitchedTrack.Place(track.StringTunings, fret.Pitch) : (fret.String, fret.Fret);
                    var note = new TabNote
                    {
                        StringIndex = drums ? GuitarProImporter.DrumLine(fret.Fret) : stringIndex, Fret = fretNumber,
                        MidiValue = drums ? fret.Fret : fret.Pitch > 0 ? fret.Pitch : track.NoteMidi(fret.String, fret.Fret),
                        Tied = (beats[i].Tied && !beats[i].Unread) || !firstPiece || fret.TiedIn, Dead = fret.Dead, Ghost = fret.Ghost,
                    };
                    // A tied note carries on its first note's mark (the span is drawn over it); Guitar Pro marks the first only.
                    if (beats[i].PalmMute && !drums && !note.Tied) note.Techniques.Add(TechniqueNames.PalmMute);
                    if (beats[i].LetRing && !drums && !note.Tied) note.Techniques.Add(TechniqueNames.LetRing);
                    if (beats[i].Tapping && !drums && firstPiece) note.Techniques.Add(TechniqueNames.Tapping);
                    if (fret.Bend && fret.Pitch == 0 && !drums && firstPiece)
                    {
                        note.Techniques.Add(TechniqueNames.Bend);
                        note.BendPoints.AddRange(new[] { new BendPointModel { Offset = 0, Value = 0 }, new BendPointModel { Offset = 20, Value = 4 }, new BendPointModel { Offset = 60, Value = 4 } });
                    }
                    if (fret.HopoFrom && firstPiece) note.Techniques.Add(TechniqueNames.HopoOrigin);
                    if (fret.HopoTo && firstPiece) note.Techniques.Add(TechniqueNames.HopoDestination);
                    if (fret.SlideTo >= 0 && fret.Pitch == 0 && !drums && firstPiece) { note.Techniques.Add(fret.SlideLegato ? TechniqueNames.LegatoSlide : TechniqueNames.ShiftSlide); note.SlideTargetMidi = track.NoteMidi(fret.String, fret.SlideTo); }
                    if (!drums && firstPiece && fret.Marks != 0)
                    {
                        bool Has(string name) => (fret.Marks & (1 << Array.IndexOf(TechNet.Names, name))) != 0;
                        if (Has("Vibrato")) note.Techniques.Add(TechniqueNames.Vibrato);
                        if (Has("Harmonic") && !note.Techniques.Contains(TechniqueNames.Harmonic)) note.Techniques.Add(TechniqueNames.Harmonic);
                        if (Has("SlideIn")) note.Techniques.Add("SlideInBelow");
                    }
                    var pitchedNote = fret.Pitch > 0;
                    if (cell.Notes.All(n => drums || pitchedNote ? n.MidiValue != note.MidiValue : n.StringIndex != note.StringIndex)) cell.Notes.Add(note);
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

    /// <summary>Time signature changes, tempo changes, repeats and sections live on the bars of every track; a section also gets its marker.</summary>
    private static void ApplyBars(SongProject project, List<PdfBar> bars)
    {
        var running = project.Tempo;
        for (var b = 0; b < bars.Count; b++)
        {
            var bar = bars[b];
            var change = bar.Tempo is { } tempo && tempo != running && b > 0 ? tempo : (int?)null;
            if (bar.Tempo is { } next) running = next;
            var section = Readable(bar.Section) is { } name ? Clip(name, InputLimits.MaxTitleLength) : null;
            foreach (var track in project.Tracks)
            {
                var measure = track.Measures[b];
                if (bar.Numerator != project.TimeSignatureNumerator || bar.Denominator != project.TimeSignatureDenominator)
                {
                    measure.TimeSigNum = bar.Numerator;
                    measure.TimeSigDenom = bar.Denominator;
                }
                measure.TempoChange = change;
                (measure.RepeatStart, measure.RepeatEnd) = (bar.RepeatStart, bar.RepeatEnd);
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
