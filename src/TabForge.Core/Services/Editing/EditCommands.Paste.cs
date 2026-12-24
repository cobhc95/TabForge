using TabForge.Models;
using TabForge.Ports;
using TabForge.Services.Bars;
using TabForge.Services.Clips;
using TabForge.Services.Files;
using TabForge.Services.Music;
using TabForge.Services.Project;
using TabForge.Services.Settings;

namespace TabForge.Services.Editing;

// Owns: the paste choices: the answers resolved from remembered answers and the dialog, the paste target, the paste result and the headless asker that takes the recommended answers.
// Does not own: the paste pipeline the result comes from (EditCommands.cs and its other partials) or the paste dialog (Views/). Tests: no dedicated test class.
/// <summary>The paste choices after remembered answers and the dialog, with the recommended option for anything not asked.</summary>
public sealed record ResolvedPaste(BeatPasteMode Beats, OctavePolicy Octave, BarsOntoNotesAnswer Bars, bool CopyBarSettings, DrumPastePolicy Drums,
    PasteMappingMode Mapping = PasteMappingMode.KeepPitch, int OctaveSemitones = 0, MixMarksAnswer? MixMarks = null)
{
    public static ResolvedPaste From(PasteAnswers a) => new(
        a.BeatsOntoNotes switch { BeatsOntoNotesAnswer.Insert => BeatPasteMode.Insert, BeatsOntoNotesAnswer.ReplaceBar => BeatPasteMode.ReplaceBar, _ => BeatPasteMode.Replace },
        a.Octave == OctaveAnswer.ShiftOctave ? OctavePolicy.ShiftByOctave : OctavePolicy.KeepExactPitch,
        a.BarsOntoNotes ?? BarsOntoNotesAnswer.Overwrite,
        a.BarSettings != BarSettingsAnswer.KeepTarget,
        a.Drums == DrumsAnswer.DontPaste ? DrumPastePolicy.DontPaste : DrumPastePolicy.RhythmOnOneSound,
        MixMarks: a.MixMarks);

    /// <summary>Whether Mix Table marks come along: as answered, else (nobody was asked) only within the track they were set on.</summary>
    public bool CopiesMix(bool sameTrack) => MixMarks is { } answer ? answer == MixMarksAnswer.CopyMarks : sameTrack;
}

/// <summary>Takes the recommended answers without asking (headless use).</summary>
public sealed class RecommendedPasteAnswers : IPasteQuestionAsker
{
    public PasteAnswers? Ask(IReadOnlyCollection<PasteQuestion> questions) => new();
}

/// <summary>Where a paste lands. <paramref name="EndBar"/> and <paramref name="EndCell"/> are the last selected beat when the paste is aimed at a selection (-1: no selection).</summary>
public sealed record PasteTarget(int TrackIndex, int Voice, int Bar, int Cell, int EndBar = -1, int EndCell = -1);

/// <summary>Result of <see cref="PasteCommands.Paste"/>. When <see cref="Changed"/> is false the project is unchanged.</summary>
public sealed class PasteOutcome
{
    public bool Changed { get; init; }
    public bool Cancelled { get; init; }
    /// <summary>Status-bar text: what was pasted and what was left out, or why nothing was pasted.</summary>
    public string Status { get; init; } = "";
    public int FirstBar { get; init; } = -1;
    public int LastBar { get; init; } = -1;
    /// <summary>Old-to-new bar map of a structural insert (markers/sections/playback follow it); null for in-place pastes.</summary>
    public int[]? BarMap { get; init; }
    /// <summary>The questions this paste raised, and those put to the asker (the rest were remembered).</summary>
    public IReadOnlyList<PasteQuestion> Needed { get; init; } = Array.Empty<PasteQuestion>();
    public IReadOnlyList<PasteQuestion> Asked { get; init; } = Array.Empty<PasteQuestion>();
    public NoteMapReport? Mapping { get; init; }
    public int DroppedBeats { get; init; }
    public int TracksLeftOut { get; init; }
    /// <summary>Where the cursor goes after the paste (the last pasted beat of an in-bar insert, as GP5); -1 = unchanged.</summary>
    public int CursorBar { get; init; } = -1;
    public int CursorCell { get; init; } = -1;
}

public static partial class PasteCommands
{
    /// <summary>
    /// Pastes <paramref name="clip"/> at <paramref name="target"/>: works out which questions apply, takes remembered answers from
    /// <paramref name="settings"/>, asks the rest through <paramref name="asker"/> (cancel = no change), stores the answers the user
    /// asked to remember (the caller saves the settings), maps the notes to the target instrument(s) and places them.
    /// Pure model code; the caller runs it through <c>IEditTarget.Run</c> for one undo step.
    /// </summary>
    public static PasteOutcome Paste(SongProject p, ScoreClip clip, PasteTarget target, EditingSettings settings, IPasteQuestionAsker asker)
    {
        if (target.TrackIndex < 0 || target.TrackIndex >= p.Tracks.Count) return new PasteOutcome { Status = "No track to paste into." };
        if (clip.Tracks.Count == 0) return new PasteOutcome { Status = ClipboardService.NotTabForgeNotesMessage };
        clip = BarLocalPaste.AsBeatsOnPartialSelection(p, clip, target);
        return clip.Kind == ScoreClipKind.Beats
            ? PasteBeats(p, clip, target, settings, asker)
            : PasteBars(p, clip, target, settings, asker);
    }

    /// <summary>Runs a paste as one edit through <see cref="IEditTarget.Run"/>: one undo step (none when nothing changed), the dirty flag and one timeline invalidation. Returns the outcome either way.</summary>
    public static PasteOutcome RunPaste(IEditTarget document, ScoreClip clip, PasteTarget target, EditingSettings settings, IPasteQuestionAsker asker) =>
        EditorGuard.Blocks(document.Project, target.TrackIndex) ? new PasteOutcome { Status = EditorGuard.Hint } : RunPaste(document, p => FillPasted(p, Paste(p, clip, target, settings, asker), target, settings));

    /// <summary>With the rest fill on, a paste that leaves a bar short gets the remainder filled with rests (pasted notes are never dropped; an overfull bar shows red).</summary>
    private static PasteOutcome FillPasted(SongProject p, PasteOutcome outcome, PasteTarget target, EditingSettings settings)
    {
        if (settings.FillBarsWithRests && outcome.Changed && outcome.FirstBar >= 0) BarFill.FillBars(p, target.TrackIndex, outcome.FirstBar, outcome.LastBar);
        return outcome;
    }

    /// <summary><see cref="RunPaste(IEditTarget, ScoreClip, PasteTarget, EditingSettings, IPasteQuestionAsker)"/> for Paste Special.</summary>
    public static PasteOutcome RunPasteSpecial(IEditTarget document, ScoreClip clip, PasteTarget target, PasteSpecialOptions options, EditingSettings settings) =>
        EditorGuard.Blocks(document.Project, target.TrackIndex) ? new PasteOutcome { Status = EditorGuard.Hint } : RunPaste(document, p => FillPasted(p, PasteSpecial(p, clip, target, options, settings), target, settings));

    private static PasteOutcome RunPaste(IEditTarget document, Func<SongProject, PasteOutcome> paste)
    {
        var last = new PasteOutcome();
        document.Run<PasteOutcome>(p => (last = paste(p)).Changed ? last : null);
        return last;
    }

    // ---------- beats ----------

    private static PasteOutcome PasteBeats(SongProject p, ScoreClip clip, PasteTarget target, EditingSettings settings, IPasteQuestionAsker asker,
        ResolvedPaste? explicitChoice = null, int copies = 1)
    {
        var source = clip.Tracks[0];
        if (source.Events.Count == 0) return new PasteOutcome { Status = "Nothing to paste." };
        var track = p.Tracks[target.TrackIndex];
        var voice = Math.Clamp(target.Voice, 0, 1);
        var anchor = BarGrid.AnchorAt(p, target.TrackIndex, voice, target.Bar, target.Cell);
        var length = Math.Max(source.LengthSlots, source.Events.Max(e => e.OffsetSlots + MusicTime.CellSlots(e.Cell)));
        var from = InstrumentLayout.Of(source.ToTrackModel());
        var to = InstrumentLayout.Of(track);
        var beats = source.Events.Select(e => e.Cell).ToList();

        var appendAt = BarLocalPaste.OverfullEnd(p, target, voice);
        var needed = MapperQuestions(from, to, beats);
        var onSelection = explicitChoice is null && target.EndBar >= 0;
        if (onSelection) needed.Add(PasteQuestion.BeatsOntoNotes);
        if (CarriesMix(beats)) needed.Add(PasteQuestion.MixMarks);
        // As GP5 (quiet runs l6, l6b): beats pasted onto written notes are inserted before the cursor beat inside the same bar, without a question.
        // Paste Special still chooses Replace or the song-wide Insert explicitly.
        var inBar = appendAt is null && explicitChoice is null && target.EndBar < 0 && HasNotesInSpan(p, target.TrackIndex, voice, anchor, anchor + length);
        if (!Resolve(needed, settings, asker, explicitChoice, out var choice, out var asked))
            return new PasteOutcome { Cancelled = true, Status = "Paste cancelled", Needed = needed, Asked = asked };

        var mapped = NoteMapper.Map(from, to, beats, MapOptions(choice));
        if (mapped.Report.Kind == NoteMapKind.Refused || mapped.Beats.Count != beats.Count)
            return new PasteOutcome { Status = RefusedText(from, to), Needed = needed, Asked = asked, Mapping = mapped.Report };
        var sameTrack = source.SourceTrackId != Guid.Empty && source.SourceTrackId == track.Id;
        var run = new BeatRun(source.Events.Select((e, i) => new ClipBeat(e.OffsetSlots, Prepare(mapped.Beats[i], choice.CopiesMix(sameTrack)))).ToList(), length);
        var cursorCell = -1;
        var local = explicitChoice is null && appendAt is null && !inBar && BarLocalPaste.Applies(p, target, anchor, run, onSelection) ? BarLocalPaste.For(p, target, voice, run, choice.Beats, onSelection) : null;
        var placed = appendAt is { } end ? BarLocalPaste.AppendInBar(p, target, voice, end, run)
            : local is not null ? local.Placement
            : inBar ? InsertInBar(p, target, voice, anchor, run, out cursorCell)
            : BarGrid.PlaceBeats(p, target.TrackIndex, voice, anchor, run, choice.Beats);
        if (local is not null && onSelection) cursorCell = local.CursorCell;
        if (!placed.Ok)
            return new PasteOutcome { Status = placed.Error ?? "Nothing pasted.", Needed = needed, Asked = asked, Mapping = mapped.Report };

        var status = $"Pasted {Plural(beats.Count, "beat")} at bar {target.Bar + 1}" + (copies > 1 ? $" ({copies} copies)" : "") + (inBar || choice.Beats == BeatPasteMode.Insert ? " (inserted)" : "")
            + Tail(mapped.Report, placed.DroppedBeats, placed.BarsAppended, 0) + (BarLocalPaste.IsOverfull(p, target.TrackIndex, target.Bar, voice) ? $"; bar {target.Bar + 1} is over full (shown red)" : "");
        return new PasteOutcome
        {
            Changed = true, Status = status, FirstBar = placed.FirstBar, LastBar = placed.LastBar, BarMap = placed.BarMap,
            Needed = needed, Asked = asked, Mapping = mapped.Report, DroppedBeats = placed.DroppedBeats,
            CursorBar = cursorCell >= 0 ? target.Bar : -1, CursorCell = cursorCell
        };
    }

    /// <summary>Inserts a beat run before the cursor beat of one voice, inside its bar: the beats from the cursor on move later, the bar may overfill (shown red), nothing moves to the next bar. <paramref name="cursorCell"/> is the last pasted beat's cell.</summary>
    private static PlacementResult InsertInBar(SongProject p, PasteTarget target, int voice, double anchor, BeatRun run, out int cursorCell)
    {
        cursorCell = -1;
        var measure = p.Tracks[target.TrackIndex].Measures[target.Bar];
        var cells = measure.CellsForVoice(voice);
        var onsets = BarGrid.Onsets(cells);
        var at = anchor - BarGrid.BarStart(p, target.Bar);
        var shift = run.LengthSlots;
        var beats = new List<(double Pos, TabCell Cell)>();
        for (var i = 0; i < cells.Count; i++)
            if (MusicTime.IsBeat(cells[i])) beats.Add((onsets[i] >= at - 1e-6 ? onsets[i] + shift : onsets[i], cells[i]));
        TabCell? last = null;
        // Only real beats are inserted (like the bar's own beats above): an empty copied spot would become a free-timed empty cell, and the cursor must land on a beat.
        var lastOffset = double.NegativeInfinity;
        foreach (var b in run.Beats)
        {
            if (!MusicTime.IsBeat(b.Cell)) continue;
            var cell = b.Cell.Clone();
            cell.RhythmicPosition = null;
            beats.Add((at + b.OffsetSlots, cell));
            if (b.OffsetSlots >= lastOffset) (last, lastOffset) = (cell, b.OffsetSlots);
        }
        if (beats.Count > InputLimits.MaxCellsPerMeasure) return PlacementResult.Refused($"Bar {target.Bar + 1} would hold too many beats.");
        var written = BarGrid.WriteBar(beats, MusicTime.BarSlots(p, target.Bar));
        if (voice == 0) measure.Cells = written; else measure.Voice2Cells = written;
        cursorCell = written.FindIndex(c => ReferenceEquals(c, last));
        return new PlacementResult(true, null, target.Bar, target.Bar, 0, 0, 0);
    }

    /// <summary>True when a beat with notes in one voice of a track sounds inside [from, to) (rests and empty cells do not count).</summary>
    private static bool HasNotesInSpan(SongProject p, int trackIndex, int voice, double from, double to)
    {
        var track = p.Tracks[trackIndex];
        var (firstBar, _) = BarGrid.Locate(p, from);
        firstBar = Math.Max(0, firstBar - 1); // a note from the previous bar can ring into the span
        var (lastBar, _) = BarGrid.Locate(p, Math.Max(from, to - 1e-3));
        for (var bar = firstBar; bar <= lastBar && bar < track.Measures.Count; bar++)
        {
            var cells = track.Measures[bar].CellsForVoice(voice);
            if (cells.Count == 0) continue;
            var start = BarGrid.BarStart(p, bar);
            var onsets = BarGrid.Onsets(cells);
            for (var i = 0; i < cells.Count; i++)
            {
                if (cells[i].Notes.Count == 0) continue;
                var s = start + onsets[i];
                var e = s + MusicTime.CellSlots(cells[i]);
                if (s < to - 1e-6 && e > from + 1e-6) return true;
            }
        }
        return false;
    }

    // ---------- bars ----------

    private static PasteOutcome PasteBars(SongProject p, ScoreClip clip, PasteTarget target, EditingSettings settings, IPasteQuestionAsker asker,
        ResolvedPaste? explicitChoice = null, int copies = 1)
    {
        // A one-track score copy lands on the active track; a multi-track clip follows TimelineClips.MapTracks (i -> i within the song).
        var map = clip.Tracks.Count == 1 ? Enumerable.Repeat(-1, p.Tracks.Count).ToArray() : TimelineClips.MapTracks(clip, p, target.TrackIndex);
        if (clip.Tracks.Count == 1) map[target.TrackIndex] = 0;
        return PasteBars(p, clip, target.Bar, map, explicitChoice?.Bars, settings, asker, explicitChoice, copies);
    }

    /// <summary>
    /// Bars paste with an explicit project-track -> clip-track map (-1 = none). <paramref name="forced"/> skips Q3 (the timeline's
    /// "Paste before area" is an insert by definition); otherwise Q3 is asked when a target bar has notes. Q2/Q4/Q5 as they apply.
    /// </summary>
    internal static PasteOutcome PasteBars(SongProject p, ScoreClip clip, int atBar, int[] map, BarsOntoNotesAnswer? forced,
        EditingSettings settings, IPasteQuestionAsker asker, ResolvedPaste? explicitChoice = null, int copies = 1)
    {
        if (clip.Kind != ScoreClipKind.Bars || clip.Tracks.Count == 0) return new PasteOutcome { Status = "Only whole bars can be pasted here." };
        var count = clip.Tracks.Max(t => t.Bars.Count);
        if (count == 0) return new PasteOutcome { Status = "Nothing to paste." };
        var at = Math.Max(0, atBar);
        var pairs = new List<(ScoreClipTrack Source, int Target)>();
        for (var t = 0; t < p.Tracks.Count && t < map.Length; t++)
            if (map[t] >= 0 && map[t] < clip.Tracks.Count) pairs.Add((clip.Tracks[map[t]], t));
        var leftOut = clip.Tracks.Count - pairs.Select(x => x.Source).Distinct().Count();
        if (pairs.Count == 0) return new PasteOutcome { Status = "Nothing to paste into." };

        var needed = new List<PasteQuestion>();
        foreach (var (source, index) in pairs)
            needed.AddRange(MapperQuestions(InstrumentLayout.Of(source.ToTrackModel()), InstrumentLayout.Of(p.Tracks[index]),
                source.Bars.SelectMany(b => b.Cells.Concat(b.Voice2Cells))));
        if (forced is null && pairs.Any(x => TargetBarsHaveNotes(p, x.Target, at, count))) needed.Add(PasteQuestion.BarsOntoNotes);
        var overwrites = (forced ?? BarsOntoNotesAnswer.Overwrite) == BarsOntoNotesAnswer.Overwrite;
        var erasesTempo = overwrites && ErasesTempo(p, clip, at, count);
        if (erasesTempo || CarriesOtherSettings(p, clip, at, count)) needed.Add(PasteQuestion.BarSettings);
        if (pairs.Any(x => CarriesMix(x.Source.Bars.SelectMany(b => b.Cells.Concat(b.Voice2Cells))))) needed.Add(PasteQuestion.MixMarks);
        needed = needed.Distinct().OrderBy(q => (int)q).ToList();
        if (!Resolve(needed, settings, asker, explicitChoice, out var choice, out var asked))
            return new PasteOutcome { Cancelled = true, Status = "Paste cancelled", Needed = needed, Asked = asked };
        // Empty (or rests-only) target bars: no question, the bars go straight in.
        var mode = forced ?? (needed.Contains(PasteQuestion.BarsOntoNotes) ? choice.Bars : BarsOntoNotesAnswer.Overwrite);

        var report = new NoteMapReport();
        var trackBars = new List<TrackBars>();
        foreach (var (source, index) in pairs)
        {
            var from = InstrumentLayout.Of(source.ToTrackModel());
            var to = InstrumentLayout.Of(p.Tracks[index]);
            var sameTrack = source.SourceTrackId != Guid.Empty && source.SourceTrackId == p.Tracks[index].Id;
            var bars = source.Bars.Select(ProjectService.CloneMeasure).ToList();
            // A remembered "copy the settings" was not asked about this tempo mark: the target keeps it.
            if (erasesTempo && mode == BarsOntoNotesAnswer.Overwrite && explicitChoice is null && !asked.Contains(PasteQuestion.BarSettings)) KeepTempo(p, bars, at);
            var refused = false;
            for (var voice = 0; voice < 2 && !refused; voice++)
            {
                var cells = bars.SelectMany(b => b.CellsForVoice(voice)).ToList();
                if (cells.Count == 0) continue;
                var mapped = NoteMapper.Map(from, to, cells, MapOptions(choice));
                Merge(report, mapped.Report);
                if (mapped.Report.Kind == NoteMapKind.Refused || mapped.Beats.Count != cells.Count) { refused = true; break; }
                var n = 0;
                foreach (var bar in bars)
                {
                    var list = bar.CellsForVoice(voice);
                    for (var i = 0; i < list.Count; i++) list[i] = Prepare(mapped.Beats[n++], choice.CopiesMix(sameTrack));
                }
            }
            if (refused)
            {
                if (pairs.Count == 1) return new PasteOutcome { Status = RefusedText(from, to), Needed = needed, Asked = asked, Mapping = report };
                leftOut++;
                continue;
            }
            trackBars.Add(new TrackBars(index, bars));
        }
        if (trackBars.Count == 0) return new PasteOutcome { Status = "Nothing pasted.", Needed = needed, Asked = asked, Mapping = report };

        var span = Math.Max(1, count / Math.Max(1, copies));   // "after" means after the copied bars, however many times they repeat
        var placed = mode switch
        {
            BarsOntoNotesAnswer.InsertBefore => BarGrid.InsertBars(p, at, trackBars, choice.CopyBarSettings),
            BarsOntoNotesAnswer.InsertAfter => BarGrid.InsertBars(p, at + span, trackBars, choice.CopyBarSettings),
            _ => BarGrid.OverwriteBars(p, at, trackBars, choice.CopyBarSettings)
        };
        if (!placed.Ok) return new PasteOutcome { Status = placed.Error ?? "Nothing pasted.", Needed = needed, Asked = asked, Mapping = report };

        var verb = mode switch
        {
            BarsOntoNotesAnswer.InsertBefore => $"Inserted {Plural(count, "bar")} before bar {at + 1}",
            BarsOntoNotesAnswer.InsertAfter => $"Inserted {Plural(count, "bar")} after bar {at + span}",
            _ => $"Pasted {Plural(count, "bar")} at bar {at + 1}"
        } + (copies > 1 ? $" ({copies} copies)" : "");
        return new PasteOutcome
        {
            Changed = true, Status = verb + Tail(report, placed.DroppedBeats, placed.BarsAppended, leftOut),
            FirstBar = placed.FirstBar, LastBar = placed.LastBar, BarMap = placed.BarMap,
            Needed = needed, Asked = asked, Mapping = report, DroppedBeats = placed.DroppedBeats, TracksLeftOut = leftOut
        };
    }

    /// <summary>Any note in either voice of bars [at, at + count) of a track (bars past the end, rests and empty bars do not count).</summary>
    private static bool TargetBarsHaveNotes(SongProject p, int trackIndex, int at, int count)
    {
        var measures = p.Tracks[trackIndex].Measures;
        for (var bar = at; bar < at + count && bar < measures.Count; bar++)
            if (measures[bar].Cells.Any(c => c.Notes.Count > 0) || measures[bar].Voice2Cells.Any(c => c.Notes.Count > 0)) return true;
        return false;
    }

    /// <summary>True when copying the clip's bar settings would change the target bars (time signature, key, tempo, feel, ...).</summary>
    private static bool CarriesOtherSettings(SongProject p, ScoreClip clip, int at, int count)
    {
        var bars = clip.Tracks[0].Bars;
        var measures = p.MasterBarTrack?.Measures;
        for (var i = 0; i < count && i < bars.Count; i++)
        {
            var bar = bars[i];
            var targetBar = measures is { Count: > 0 } ? measures[Math.Min(at + i, measures.Count - 1)] : null;
            var targetMeter = (targetBar?.TimeSigNum ?? p.TimeSignatureNumerator, targetBar?.TimeSigDenom ?? p.TimeSignatureDenominator);
            if (clip.TimeSignatureOf(i) != targetMeter) return true;
            var clipKey = (bar.KeySignature ?? clip.SongKeySignature, bar.KeySignatureMinor ?? clip.SongKeySignatureMinor);
            var targetKey = (targetBar?.KeySignature ?? p.KeySignature, targetBar?.KeySignatureMinor ?? p.KeySignatureMinor);
            if (clipKey != targetKey) return true;
            if (bar.TempoChange is not null && bar.TempoChange != targetBar?.TempoChange) return true;
            if (bar.MidBarTempos is { Count: > 0 } && !(targetBar?.MidBarTempos?.SequenceEqual(bar.MidBarTempos) ?? false)) return true;
            if (targetBar is not null && (bar.TripletFeel != targetBar.TripletFeel || bar.TripletFeelKind != targetBar.TripletFeelKind
                || bar.FreeTime != targetBar.FreeTime || bar.Anacrusis != targetBar.Anacrusis)) return true;
        }
        return false;
    }

    /// <summary>True when overwriting with the clip's bar settings would take away a tempo mark: the target bar has one, the copied bar none.</summary>
    private static bool ErasesTempo(SongProject p, ScoreClip clip, int at, int count)
    {
        var bars = clip.Tracks[0].Bars;
        var measures = p.MasterBarTrack?.Measures;
        for (var i = 0; i < count && i < bars.Count && at + i < (measures?.Count ?? 0); i++)
            if (LosesTempo(bars[i], measures![at + i])) return true;
        return false;
    }

    private static bool LosesTempo(MeasureModel copied, MeasureModel target) =>
        copied.TempoChange is null && copied.MidBarTempos is not { Count: > 0 } && (target.TempoChange is not null || target.MidBarTempos is { Count: > 0 });

    /// <summary>Gives each copied bar with no tempo mark the mark of the bar it will overwrite.</summary>
    private static void KeepTempo(SongProject p, List<MeasureModel> bars, int at)
    {
        var measures = p.MasterBarTrack?.Measures;
        for (var i = 0; i < bars.Count && at + i < (measures?.Count ?? 0); i++)
            if (LosesTempo(bars[i], measures![at + i])) (bars[i].TempoChange, bars[i].MidBarTempos) = (measures[at + i].TempoChange, measures[at + i].MidBarTempos?.ToList());
    }

    private static bool CarriesMix(IEnumerable<TabCell> cells) => cells.Any(c => c.Mix is { IsEmpty: false });

    // ---------- shared ----------

    /// <summary>NoteMapper's own question flags -> the dialog's questions (Q2 octave, Q5 drums).</summary>
    private static List<PasteQuestion> MapperQuestions(InstrumentLayout from, InstrumentLayout to, IEnumerable<TabCell> beats)
    {
        var q = NoteMapper.Questions(from, to, beats);
        var result = new List<PasteQuestion>();
        if (q.HasFlag(PasteQuestions.Octave)) result.Add(PasteQuestion.Octave);
        if (q.HasFlag(PasteQuestions.Drums)) result.Add(PasteQuestion.Drums);
        return result;
    }

    /// <summary>Remembered answers first, then the asker for the rest, then the remembered ticks stored. False = cancelled.</summary>
    private static bool Resolve(List<PasteQuestion> needed, EditingSettings settings, IPasteQuestionAsker asker, ResolvedPaste? explicitChoice,
        out ResolvedPaste choice, out IReadOnlyList<PasteQuestion> asked)
    {
        if (explicitChoice is not null)   // Paste Special: every answer is given, nothing is asked or remembered
        {
            choice = explicitChoice;
            asked = Array.Empty<PasteQuestion>();
            return true;
        }
        var toAsk = PasteQuestionInfo.StillToAsk(settings, needed);
        asked = toAsk;
        var answers = PasteQuestionInfo.Stored(settings);
        if (toAsk.Count > 0)
        {
            var reply = asker.Ask(toAsk);
            if (reply is null) { choice = ResolvedPaste.From(new PasteAnswers()); return false; }
            answers = answers.Merge(reply);
            PasteQuestionInfo.Remember(settings, reply, toAsk);
        }
        choice = ResolvedPaste.From(answers);
        return true;
    }

    private static NoteMapOptions MapOptions(ResolvedPaste c) => new()
    {
        Octave = c.Octave, Drums = c.Drums, Mode = c.Mapping, OctaveSemitones = c.OctaveSemitones
    };

    /// <summary>Lyrics never travel; Mix Table marks as chosen (<see cref="ResolvedPaste.CopiesMix"/>).</summary>
    private static TabCell Prepare(TabCell cell, bool keepMix)
    {
        cell.Lyrics = "";
        if (!keepMix) cell.Mix = null;
        return cell;
    }

    private static string RefusedText(InstrumentLayout from, InstrumentLayout to) =>
        from.IsDrums != to.IsDrums ? (to.IsDrums ? "Not pasted: pitched notes onto a drum track" : "Not pasted: drum notes onto a pitched track")
        : "Nothing pasted.";

    private static void Merge(NoteMapReport into, NoteMapReport from)
    {
        into.Kind = from.Kind == NoteMapKind.Refused || into.Kind == NoteMapKind.Passthrough ? from.Kind : into.Kind;
        if (into.OctaveShift == 0) into.OctaveShift = from.OctaveShift;
        into.NotesIn += from.NotesIn; into.NotesPlaced += from.NotesPlaced; into.NotesRefretted += from.NotesRefretted;
        into.NotesOctaveFolded += from.NotesOctaveFolded; into.NotesMerged += from.NotesMerged; into.TechniquesDropped += from.TechniquesDropped;
        into.LeftOut.AddRange(from.LeftOut);
    }

    private static string Tail(NoteMapReport report, int droppedBeats, int barsAppended, int tracksLeftOut)
    {
        var parts = new List<string>();
        var summary = report.Summary();
        if (summary.Length > 0) parts.Add(summary);
        if (droppedBeats > 0) parts.Add($"{Plural(droppedBeats, "beat")} did not fit the bar and {(droppedBeats == 1 ? "was" : "were")} left out");
        if (barsAppended > 0) parts.Add($"{Plural(barsAppended, "bar")} added at the end");
        if (tracksLeftOut > 0) parts.Add($"{Plural(tracksLeftOut, "track")} left out");
        return parts.Count == 0 ? "" : "; " + string.Join("; ", parts);
    }

    private static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    // ---------- cut ----------

    /// <summary>
    /// Takes out what a cut took, as GP5: a Bars clip empties both voices of those bars on this track (removing the bars is the caller's,
    /// see MainWindow Cut_Click: a one-track song); a Beats clip removes the selected beats of one voice and the beats after them move
    /// left (the rest fill closes the bar). Returns true when anything changed.
    /// </summary>
    public static bool CutClear(SongProject p, ScoreClipKind kind, int trackIndex, int voice, int startBar, int startCell, int endBar, int endCell)
    {
        if (trackIndex < 0 || trackIndex >= p.Tracks.Count) return false;
        var track = p.Tracks[trackIndex];
        if (endBar < startBar || (endBar == startBar && endCell >= 0 && endCell < startCell))
            (startBar, startCell, endBar, endCell) = (endBar, Math.Max(0, endCell), startBar, startCell);
        var changed = false;
        if (kind == ScoreClipKind.Bars)
        {
            for (var bar = Math.Max(0, startBar); bar <= endBar && bar < track.Measures.Count; bar++)
            {
                changed |= EditCommands.EmptyBar(track.Measures[bar].Cells);
                changed |= EditCommands.EmptyBar(track.Measures[bar].Voice2Cells);
            }
            return changed;
        }
        for (var bar = Math.Max(0, startBar); bar <= endBar && bar < track.Measures.Count; bar++)
        {
            var cells = track.Measures[bar].CellsForVoice(voice);
            var beats = Enumerable.Range(0, cells.Count)
                .Where(i => (bar > startBar || i >= startCell) && (bar < endBar || endCell < 0 || i <= endCell) && MusicTime.IsBeat(cells[i])).ToList();
            if (beats.Count == 0) continue;
            // The cut beats and the slots up to the next beat go; later beats move left by that time (a packed bar by the grid rule, a free one by position).
            var (first, last, slots) = (beats[0], beats[^1], Math.Max(cells.Count, MusicTime.BarSlots(p, bar)));
            var stop = last + 1;
            while (stop < cells.Count && !MusicTime.IsBeat(cells[stop])) stop++;
            var onsets = BarGrid.Onsets(cells);
            var span = (stop < cells.Count ? onsets[stop] : onsets[last] + MusicTime.HeldSlots(cells[last])) - onsets[first];
            for (var i = stop; i < cells.Count; i++)
                if (cells[i].RhythmicPosition is { } position) cells[i].RhythmicPosition = Math.Max(0, position - span);
            cells.RemoveRange(first, stop - first);
            while (cells.Count < slots) cells.Add(new TabCell());
            // Only rests left (the fill's, which moved up): the bar is empty, as GP5's, so a later paste gets no leading rests (s004869).
            EditCommands.TidyAfterRemoval(cells, MusicTime.BarSlots(p, bar), wholeRest: voice == 0);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// The bars a cut takes whole (first, last), or null when it takes beats. Only a whole-bar selection (<paramref name="wholeBars"/>: made
    /// as bars, or crossing a barline) takes bars: a Bars clip, or in a one-track song a voice-1 selection from a bar's start, every bar it
    /// touches. Beats selected inside one bar stay beats, even every beat of a full bar (GP5 quiet runs j04, b01, b07 keep the bar;
    /// b02, b08, b09 cut the bars, b09 with a beat left after the selection's end).
    /// </summary>
    public static (int First, int Last)? CutTakesBars(SongProject p, ScoreClipKind kind, int trackIndex, int voice, (int StartBar, int StartCell, int EndBar, int EndCell) range, bool wholeBars)
    {
        if (!wholeBars) return null;
        var (startBar, startCell, endBar, endCell) = range;
        if (endBar < startBar || (endBar == startBar && endCell >= 0 && endCell < startCell)) (startBar, startCell, endBar, endCell) = (endBar, endCell, startBar, startCell);
        startBar = Math.Max(0, startBar);
        if (kind == ScoreClipKind.Bars)   // every bar of a one-track song: cleared, not removed (a song keeps a bar)
            return p.Tracks.Count > 1 || endBar - startBar + 1 < BarRangeEditor.MaxMeasures(p) ? (startBar, endBar) : null;
        if (p.Tracks.Count != 1 || voice != 0 || startCell > 0 || trackIndex != 0) return null;
        endBar = Math.Min(endBar, p.Tracks[0].Measures.Count - 1);   // a selection past the song's end ends with its last bar
        // Every bar selected: a song never loses its last bar. An empty last bar stays and the bars before go (TestGp5EditStories G5);
        // otherwise the bars stay and the beats go.
        if (endBar - startBar + 1 >= p.Tracks[0].Measures.Count)
        {
            if (p.Tracks[0].Measures[endBar].Cells.Any(c => c.Notes.Count > 0 || c.HasAnnotation)) return null;
            endBar--;
        }
        return endBar >= startBar ? (startBar, endBar) : null;
    }

}
