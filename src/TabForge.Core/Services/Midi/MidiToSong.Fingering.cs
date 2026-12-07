using TabForge.Models;
using TabForge.Services.Fingering;
using TabForge.Services.Import;

namespace TabForge.Services.Midi;

// Owns: the optional fingering and tuning steps of a MIDI tab import (design D sections 4.9 and 6.1): the tuning detected from a track's notes,
//   and the fingering engine run over a guitar or bass track once its rhythm is written.
// Does not own: the import itself (MidiToSong.cs) and the search (Services.Fingering).
// Tests: MidiImportFingeringTests.
internal static partial class MidiToSong
{
    private const int TuningEvents = 2000;
    private const int LowestOpenReach = 7;
    private const double NonStandardPrior = 0.3, ExtraStringPrior = 0.2, AlternatePrior = 0.1;

    // The first entry of each list is the standard tuning; open pitches from the highest string down.
    private static readonly IReadOnlyList<(string Name, IReadOnlyList<int> Open, bool Drop)> GuitarTunings =
    [
        ("E standard", [64, 59, 55, 50, 45, 40], false), ("Eb standard", [63, 58, 54, 49, 44, 39], false),
        ("D standard", [62, 57, 53, 48, 43, 38], false), ("drop D", [64, 59, 55, 50, 45, 38], true),
        ("drop C#", [63, 58, 54, 49, 44, 37], true), ("drop C", [62, 57, 53, 48, 43, 36], true),
        ("C standard", [60, 55, 51, 46, 41, 36], false), ("7-string B", [64, 59, 55, 50, 45, 40, 35], false),
        ("8-string F#", [64, 59, 55, 50, 45, 40, 35, 30], false),
    ];
    private static readonly IReadOnlyList<(string Name, IReadOnlyList<int> Open, bool Drop)> BassTunings =
    [
        ("EADG", [43, 38, 33, 28], false), ("5-string B", [43, 38, 33, 28, 23], false), ("drop D", [43, 38, 33, 26], true),
        ("D standard", [41, 36, 31, 26], false), ("C standard", [39, 34, 29, 24], false),
    ];

    /// <summary>Sets the tuning of a guitar or bass track that fits its notes best; returns its name, or null when the track keeps the tuning
    /// it was given (standard, or a 5-string bass for low notes). Candidates whose lowest string is above the lowest note, or more than
    /// <see cref="LowestOpenReach"/> semitones below it, are not tried.</summary>
    private static string? DetectTuning(TrackModel track, List<SmfNote> notes, int division, ImportContext context)
    {
        var all = track.Kind == TrackKind.Bass ? BassTunings : GuitarTunings;
        var lowest = notes.Min(n => n.Pitch);
        var fit = Enumerable.Range(0, all.Count).Where(i => all[i].Open[^1] <= lowest && all[i].Open[^1] >= lowest - LowestOpenReach).ToList();
        if (fit.Count == 0 || fit is [0]) return null;
        var pick = fit[0];
        if (fit.Count > 1)
        {
            var boards = fit.Select(i => new Fretboard([.. all[i].Open], track.NumberOfFrets)).ToList();
            var standardStrings = all[0].Open.Count;
            var prior = fit.Select(i => i == 0 ? 0
                : NonStandardPrior + ExtraStringPrior * Math.Max(0, all[i].Open.Count - standardStrings) + (all[i].Drop ? 0 : AlternatePrior)).ToList();
            pick = fit[FingeringEngine.ChooseTuning(boards, TuningInput(notes, division), new FingeringOptions(), context.Check, prior)];
        }
        if (pick == 0 || all[pick].Open.SequenceEqual(track.StringTunings)) return null;
        track.StringTunings = [.. all[pick].Open];
        return all[pick].Name;
    }

    /// <summary>The first <see cref="TuningEvents"/> onsets of the track as engine events (time in quarter notes, one note per pitch).</summary>
    private static List<FingerEvent> TuningInput(List<SmfNote> notes, int division)
    {
        var events = new List<FingerEvent>();
        var chord = new List<FingerNote>();
        for (var i = 0; i < notes.Count && events.Count < TuningEvents; i++)
        {
            var n = notes[i];
            if (!chord.Exists(c => c.Pitch == n.Pitch))
                chord.Add(new FingerNote { Pitch = n.Pitch, String = -1, End = Math.Max(n.End, n.Start + 1) / (double)division });
            if (i + 1 < notes.Count && notes[i + 1].Start == n.Start) continue;
            events.Add(new FingerEvent { Start = n.Start / (double)division, Notes = [.. chord] });
            chord.Clear();
        }
        return events;
    }

    /// <summary>A guitar or bass track written from notation (a notation-only PDF page or picture), with the MIDI import's choices in
    /// <paramref name="context"/>: with Detect the tuning that fits its notes is chosen as for a MIDI import, and with the engine fingering the
    /// engine gives every note its string and fret (with the lowest fret the caller places the notes). <paramref name="notes"/>
    /// are in quarter notes from the song's start; <paramref name="bars"/> are the time signature of each bar. Returns the tuning's name when it
    /// changed, and how many notes the engine could not place.</summary>
    internal static (string? Tuning, int Unplaced) FingerNotation(TrackModel track, IReadOnlyList<(double Start, double End, int Pitch)> notes,
        IReadOnlyList<(int Num, int Den)> bars, ImportContext context)
    {
        const int division = 960;
        var events = notes.Select(n => new SmfNote((long)Math.Round(n.Start * division), (long)Math.Round(n.End * division), 0, n.Pitch, 100, 0))
            .OrderBy(n => n.Start).ThenBy(n => n.Pitch).ToList();
        var name = events.Count > 0 && context.MidiTuning == MidiTuning.Detect ? DetectTuning(track, events, division, context) : null;
        if (context.MidiFingering != MidiFingering.Engine) return (name, 0);
        var kept = track.Measures.Select(m => (m.TimeSigNum, m.TimeSigDenom)).ToList();
        for (var b = 0; b < Math.Min(bars.Count, track.Measures.Count); b++) { track.Measures[b].TimeSigNum = bars[b].Num; track.Measures[b].TimeSigDenom = bars[b].Den; }
        try { return (name, TrackFingering.Apply(track, 0, track.Measures.Count - 1, new FingeringOptions(), check: context.Check).Unplaced); }
        finally { for (var b = 0; b < kept.Count; b++) (track.Measures[b].TimeSigNum, track.Measures[b].TimeSigDenom) = kept[b]; }
    }

    /// <summary>Runs the fingering engine over the written bars of a guitar or bass track. The bars carry their time signature only for the run
    /// (the master bars are written later). A slide whose target the new string cannot reach loses its target and marks: the slide rule of
    /// NoteMapper.PruneAfterRefret, which this namespace may not call (Services.Editing names Services.Midi); harmonics and fingered notes are
    /// pinned by the engine, so its other rules never apply.</summary>
    private static void Refinger(TrackModel track, List<Bar> bars, ImportContext context)
    {
        for (var b = 0; b < bars.Count; b++) { track.Measures[b].TimeSigNum = bars[b].Num; track.Measures[b].TimeSigDenom = bars[b].Den; }
        try { TrackFingering.Apply(track, 0, bars.Count - 1, new FingeringOptions(), check: context.Check); }
        finally { foreach (var m in track.Measures) { m.TimeSigNum = null; m.TimeSigDenom = null; } }

        var board = TrackFingering.Board(track);
        foreach (var note in track.Measures.SelectMany(m => m.Cells.Concat(m.Voice2Cells)).SelectMany(c => c.Notes))
        {
            if (note.SlideTargetMidi == 0 || note.StringIndex < 0 || note.StringIndex >= board.StringCount) continue;
            if (board.FretOf(note.StringIndex, note.SlideTargetMidi) >= 0) continue;
            note.SlideTargetMidi = 0;
            foreach (var t in TrackFingering.SlideMarks) note.Techniques.Remove(t);
        }
    }
}
