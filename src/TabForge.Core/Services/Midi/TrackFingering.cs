using TabForge.Models;

using TabForge.Services.Fingering;

namespace TabForge.Services.Midi;

// Owns: running the fingering engine over bars of a track: both voices merged into one time-ordered event list, technique marks read as
//   flags, string and fret written back. Techniques that no longer fit a moved note are not pruned here: NoteMapper.PruneAfterRefret lives
//   in Services.Editing, which this namespace may not name (cycle guard), so callers prune. Harmonics and fingered notes are kept as they are.
// Does not own: the search (FingeringEngine) and the callers (imports, Re-finger).
// Lives beside the MIDI import, its first caller: the engine (Services.Fingering) names nothing else in TabForge, so callers reach it without a namespace cycle.
// Tests: FingeringTrackTests.
public static class TrackFingering
{
    /// <summary>The neck of <paramref name="track"/>: sounding open pitch per string (full and partial capo included) and its highest fret.</summary>
    public static Fretboard Board(TrackModel track) => new(
        Enumerable.Range(0, track.StringTunings.Count).Select(s => track.StringTunings[s] + track.EffectiveCapo(s)).ToArray(),
        track.NumberOfFrets > 0 ? track.NumberOfFrets : 24);

    private const int ContextBars = 2;
    private const float LowConfidence = 0.25f;
    private const double LetRingQuarters = 2.0;
    private const double GraceLead = 1.0 / 16;
    private static readonly IReadOnlyList<string> LegatoMarks = [TechniqueNames.Hopo, TechniqueNames.HopoOrigin, "Legato"];
    internal static readonly IReadOnlyList<string> SlideMarks = ["Slide", TechniqueNames.LegatoSlide, TechniqueNames.ShiftSlide];

    /// <summary>Fingers bars <paramref name="firstBar"/>..<paramref name="lastBar"/> of the track. Notes for which <paramref name="pinned"/>
    /// is true keep their string and fret, as do harmonics and notes with a left-hand finger. With <see cref="FingeringOptions.KeepExisting"/>
    /// up to two bars either side are read as fixed context. Drum tracks and tracks without strings are left alone.</summary>
    public static FingeringReport Apply(TrackModel track, int firstBar, int lastBar, FingeringOptions options,
        Func<TabNote, bool>? pinned = null, Action? check = null)
    {
        firstBar = Math.Max(0, firstBar);
        lastBar = Math.Min(track.Measures.Count - 1, lastBar);
        if (track.IsDrumTrack || track.StringTunings.Count == 0 || lastBar < firstBar) return new(0, 0, 0, 0);
        var from = options.KeepExisting ? Math.Max(0, firstBar - ContextBars) : firstBar;
        var to = options.KeepExisting ? Math.Min(track.Measures.Count - 1, lastBar + ContextBars) : lastBar;

        var onsets = new SortedDictionary<long, List<(TabNote Note, FingerNote Finger, bool Free)>>();
        var (num, den) = (4, 4);
        for (var b = 0; b < from; b++) (num, den) = Signature(track.Measures[b], num, den);
        var barStart = 0.0;
        for (var b = from; b <= to; b++)
        {
            check?.Invoke();
            var m = track.Measures[b];
            (num, den) = Signature(m, num, den);
            var inRange = b >= firstBar && b <= lastBar;
            var length = Math.Max(Read(m.Cells, barStart, inRange, pinned, onsets), Read(m.Voice2Cells, barStart, inRange, pinned, onsets));
            barStart += Math.Max(num * 4.0 / Math.Max(1, den), length);
        }

        var groups = onsets.Values.ToList();
        var events = onsets.Select(o => new FingerEvent { Start = o.Key / 960.0, Notes = o.Value.Select(x => x.Finger).ToArray() }).ToArray();
        for (var e = 1; e < events.Length; e++) MarkGlides(groups[e - 1], events[e]);
        FingeringEngine.Solve(Board(track), events, options, check);
        return Write(groups, events);
    }

    private static (int Num, int Den) Signature(MeasureModel m, int num, int den) =>
        m.TimeSigNum is int n && m.TimeSigDenom is int d && n > 0 && d > 0 ? (n, d) : (num, den);

    /// <summary>Reads one voice lane into <paramref name="onsets"/> (keyed by 1/960 quarter); returns where its content ends, in quarters.
    /// Onsets follow the rule of MusicTime.Onsets, which this namespace may not name.</summary>
    private static double Read(List<TabCell> cells, double barStart, bool inRange, Func<TabNote, bool>? pinned,
        SortedDictionary<long, List<(TabNote, FingerNote, bool)>> onsets)
    {
        double consumed = 0, end = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var onset = cell.RhythmicPosition ?? Math.Max(i, consumed);
            var beat = cell.Notes.Count > 0 || cell.IsRest || cell.IsTied || cell.HasAnnotation;
            if (!beat) { if (consumed <= i) consumed = i + 1; continue; }
            var slots = Slots(cell);
            var graceOnly = cell.IsGrace && cell.Notes.Count > 0 && cell.Notes.TrueForAll(n => n.IsGraceNote);
            if (!graceOnly && (cell.Notes.Count > 0 || cell.IsRest || cell.IsTied)) consumed = Math.Max(consumed, onset + slots);
            end = Math.Max(end, consumed / 4);
            foreach (var note in cell.Notes)
            {
                var start = barStart + onset / 4 - (note.IsGraceNote ? GraceLead : 0);
                var stop = note.IsGraceNote ? start + GraceLead : start + slots / 4;
                if (note.Techniques.Contains(TechniqueNames.LetRing)) stop = Math.Max(stop, start + LetRingQuarters);
                var keep = !inRange || note.HarmonicFret is not null || note.LeftHandFinger is not null || pinned?.Invoke(note) == true;
                var finger = new FingerNote { Pitch = note.MidiValue, String = note.StringIndex, Fret = note.Fret, Flags = Flags(note, keep), End = stop };
                var key = (long)Math.Round(start * 960);
                if (!onsets.TryGetValue(key, out var list)) onsets[key] = list = new();
                list.Add((note, finger, !keep));
            }
        }
        return end;
    }

    /// <summary>Length of a cell in sixteenth slots, as MusicTime.CellSlots.</summary>
    private static double Slots(TabCell cell)
    {
        var slots = 16.0 / Math.Clamp(cell.DurationDenominator <= 0 ? 16 : cell.DurationDenominator, 1, 64);
        slots *= cell.Dots == 1 ? 1.5 : cell.Dots >= 2 ? 1.75 : 1;
        var (tupletNum, tupletDen) = cell.Tuplet;
        if (tupletNum > 0) slots *= tupletDen / (double)tupletNum;
        return Math.Clamp(slots, 0.25, 64);
    }

    private static FingerFlags Flags(TabNote note, bool keep)
    {
        var t = note.Techniques;
        var f = keep ? FingerFlags.Pinned : FingerFlags.None;
        if (note.Tied) f |= FingerFlags.TieFromPrevious;
        if (t.Contains(TechniqueNames.HopoDestination)) f |= FingerFlags.LegatoFromPrevious;
        if (note.BendPoints.Count > 0 || t.Contains(TechniqueNames.Bend)) f |= FingerFlags.Bend;
        if (t.Contains(TechniqueNames.Vibrato) || t.Contains(TechniqueNames.WideVibrato)) f |= FingerFlags.Vibrato;
        if (note.Dead) f |= FingerFlags.Dead;
        if (TechniqueNames.HasPalmMute(t)) f |= FingerFlags.PalmMute;
        if (note.IsGraceNote) f |= FingerFlags.Grace;
        return f;
    }

    /// <summary>A hammer-on, pull-off or slide is written on the note it starts from: the next event's notes carry it.</summary>
    private static void MarkGlides(List<(TabNote Note, FingerNote Finger, bool Free)> previous, FingerEvent ev)
    {
        var legato = previous.Any(x => LegatoMarks.Any(x.Note.Techniques.Contains));
        var slide = previous.Any(x => SlideMarks.Any(x.Note.Techniques.Contains));
        if (!legato && !slide) return;
        for (var k = 0; k < ev.Notes.Length; k++)
            ev.Notes[k].Flags |= (legato ? FingerFlags.LegatoFromPrevious : 0) | (slide ? FingerFlags.SlideFromPrevious : 0);
    }

    private static FingeringReport Write(List<List<(TabNote Note, FingerNote Finger, bool Free)>> groups, FingerEvent[] events)
    {
        int notes = 0, changed = 0, unplaced = 0, low = 0;
        for (var e = 0; e < groups.Count; e++)
        {
            var any = false;
            for (var k = 0; k < groups[e].Count; k++)
            {
                if (!groups[e][k].Free) continue;
                any = true;
                notes++;
                var (note, result) = (groups[e][k].Note, events[e].Notes[k]);
                if (result.String < 0) { unplaced++; continue; }
                if (note.StringIndex == result.String && note.Fret == result.Fret) continue;
                note.StringIndex = result.String;
                note.Fret = result.Fret;
                changed++;
            }
            if (any && events[e].Confidence < LowConfidence) low++;
        }
        return new FingeringReport(notes, changed, unplaced, low);
    }
}
