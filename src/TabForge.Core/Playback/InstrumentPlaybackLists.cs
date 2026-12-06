using System;
using System.Collections.Generic;

namespace TabForge.Playback;

// Owns: the note lists an instrument pane lights while a song plays at one song time: the notes sounding now, the notes struck and then
//     released within the hold window (newest first, at most RecentLimit), the last struck note while nothing sounds (a rest), the next
//     movement (the notes sharing the first onset past now) and the later notes up to the preview horizon in total (Next and Upcoming together),
//     one onset group per movement, each upcoming note tagged with its movement depth. A slide that moves a note without a new attack (a legato
//     slide target, a slide into a tie) is shown too: each sounding note's fret at the song time (NowFrets) and each slide landing still ahead as a
//     movement of its own in time order (Cues), so the look-ahead steps through every slide target (FretboardSlideRules).
// Does not own: drawing (the panes), the sounding timeline (ScoreTimeline), the score-cursor lights (InstrumentLitNotes).
//     The instrument visualizer takes its sounding, recent, rest and upcoming notes from here.
// Tests: TabForge.Avalonia.Tests.InstrumentPlaybackListsTests.
// Threads: pure, called from the UI thread once per frame. Key: the song time and the note stream. Ceiling: the look-ahead holds at most
//     previewHorizon notes. Fill allocates nothing once the snapshot is warm: every list is cleared and refilled in place.

/// <summary>The lit lists for one song time; one instance is reused by its owner.</summary>
public sealed class InstrumentPlaybackSnapshot
{
    public List<NoteEvent> Now { get; } = new();
    public List<NoteEvent> Recent { get; } = new();
    /// <summary>The last struck note, while nothing is sounding (a rest keeps the position readable); empty otherwise.</summary>
    public List<NoteEvent> Released { get; } = new();
    public List<NoteEvent> Next { get; } = new();
    public List<NoteEvent> Upcoming { get; } = new();
    /// <summary>For each entry of Upcoming, its movement depth: 1 for the movement after Next, 2 for the one after that, and so on.</summary>
    public List<int> UpcomingDepth { get; } = new();
    /// <summary>For each entry of Now, the fret it shows at the song time: its written fret, or where a slide without a new attack has moved it.</summary>
    public List<int> NowFrets { get; } = new();
    /// <summary>The slide landings still ahead within the look-ahead, in time order, each with its movement depth (0 shows with Next).</summary>
    public List<SlideCue> Cues { get; } = new();
    // The landings found but not yet given a movement while the look-ahead is walked (scratch, reused).
    internal List<SlideCue> PendingCues { get; } = new();

    public void Clear()
    {
        Now.Clear();
        Recent.Clear();
        Released.Clear();
        Next.Clear();
        Upcoming.Clear();
        UpcomingDepth.Clear();
        NowFrets.Clear();
        Cues.Clear();
        PendingCues.Clear();
    }

    /// <summary>True when both snapshots hold the same notes in the same lists, at the same frets and with the same slide landings ahead (the panes
    /// repaint only when this changes).</summary>
    public bool SameNotesAs(InstrumentPlaybackSnapshot other) =>
        SameNotes(Now, other.Now) && SameNotes(Recent, other.Recent) && SameNotes(Released, other.Released)
        && SameNotes(Next, other.Next) && SameNotes(Upcoming, other.Upcoming)
        && SameValues(NowFrets, other.NowFrets) && SameValues(Cues, other.Cues);

    private static bool SameValues<T>(List<T> a, List<T> b) where T : struct, IEquatable<T>
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }

    private static bool SameNotes(List<NoteEvent> a, List<NoteEvent> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }
}

public static class InstrumentPlaybackLists
{
    /// <summary>Most recently released notes kept in Recent.</summary>
    public const int RecentLimit = 4;
    /// <summary>Onsets within this many ms of each other are one movement (a chord).</summary>
    public const double OnsetToleranceMs = 0.5;
    /// <summary>Notes older than this many ms are not sounding any more (the scan stops there).</summary>
    public const double SoundingLookbackMs = 6000;
    /// <summary>How long a released note stays in Recent, in ms.</summary>
    public const double DefaultHoldMs = 2600;

    /// <summary>
    /// Fills <paramref name="target"/> for the song time <paramref name="nowMs"/>. <paramref name="notes"/> is one track's canonical
    /// note stream, sorted by onset (<see cref="NoteTimeline"/>); <paramref name="previewHorizon"/> is how many notes to preview ahead
    /// (Next plus Upcoming together; the next movement is always shown whole), negative to skip the look-ahead lists entirely
    /// (the drum map shows sounding notes only); <paramref name="includeRecent"/> false skips the recent trail.
    /// </summary>
    public static void Fill(InstrumentPlaybackSnapshot target, NoteEvent[] notes, double nowMs, int previewHorizon, double holdMs = DefaultHoldMs, bool includeRecent = true)
    {
        target.Clear();
        var lo = NoteTimeline.FirstIndexAfter(notes, nowMs);
        FillNow(target, notes, lo, nowMs);
        if (includeRecent) FillRecent(target, notes, lo, nowMs, holdMs);
        if (target.Now.Count == 0 && lo > 0) target.Released.Add(notes[lo - 1]);
        if (previewHorizon < 0) return;
        FillMovements(target, notes, lo, nowMs, Math.Clamp(previewHorizon, 0, 10));
    }

    private static void FillNow(InstrumentPlaybackSnapshot target, NoteEvent[] notes, int lo, double nowMs)
    {
        for (var index = lo - 1; index >= 0; index--)
        {
            var note = notes[index];
            if (note.OnsetMs < nowMs - SoundingLookbackMs) break;
            if (note.EndMs <= nowMs) continue;
            target.Now.Add(note);
            target.NowFrets.Add(FretboardSlideRules.ShownFretAt(note, nowMs));
        }
    }

    private static void FillRecent(InstrumentPlaybackSnapshot target, NoteEvent[] notes, int lo, double nowMs, double holdMs)
    {
        for (var index = lo - 1; index >= 0 && target.Recent.Count < RecentLimit; index--)
        {
            var note = notes[index];
            if (note.EndMs > nowMs) continue;
            if (nowMs - note.EndMs > holdMs) break;
            target.Recent.Add(note);
        }
    }

    /// <summary>The song time at which <paramref name="target"/> (filled for <paramref name="nowMs"/>) next changes membership: the next onset, the next
    /// sounding end, the next recent-hold expiry, or the next slide landing of a sounding note (its shown fret changes).
    /// The caller may reuse the snapshot while moving forward before it (with the onset tolerance), while
    /// vibration and fade still follow the clock. Positive infinity when nothing changes again.</summary>
    public static double NextChangeMs(InstrumentPlaybackSnapshot target, NoteEvent[] notes, double nowMs, double holdMs = DefaultHoldMs)
    {
        var lo = NoteTimeline.FirstIndexAfter(notes, nowMs);
        var next = lo < notes.Length ? notes[lo].OnsetMs : double.PositiveInfinity;
        foreach (var note in target.Now) next = Math.Min(next, Math.Min(note.EndMs, FretboardSlideRules.NextChangeMs(note, nowMs)));
        foreach (var note in target.Recent)
        {
            var expiry = note.EndMs + holdMs;
            if (expiry > nowMs) next = Math.Min(next, expiry);
        }
        return next;
    }

    private static void FillMovements(InstrumentPlaybackSnapshot target, NoteEvent[] notes, int lo, double nowMs, int previewHorizon)
    {
        // Next is the whole first movement; Upcoming then fills up to previewHorizon entries in total (counted in notes, not movements).
        // A movement is either an onset group or a slide landing (the sounding notes' landings still ahead, then those of each note placed), whichever
        // comes first: a slid-to fret takes its place in time order between the attacks around it.
        var pending = target.PendingCues;
        foreach (var note in target.Now) FretboardSlideRules.AddCues(note, nowMs, pending);
        var movement = 0;
        var placed = 0;
        var i = lo;
        while (true)
        {
            var at = i < notes.Length ? notes[i].OnsetMs : double.PositiveInfinity;
            for (var k = 0; k < pending.Count; k++) at = Math.Min(at, pending[k].AtMs);
            if (double.IsPositiveInfinity(at)) return;
            for (; i < notes.Length && notes[i].OnsetMs - at <= OnsetToleranceMs; i++)
            {
                // A new movement past the budget ends the look-ahead; the next movement is always shown whole, even past the budget.
                if (movement > 0 && placed >= previewHorizon) return;
                var note = notes[i];
                if (movement == 0) target.Next.Add(note);
                else
                {
                    target.Upcoming.Add(note);
                    target.UpcomingDepth.Add(movement);
                }
                placed++;
                FretboardSlideRules.AddCues(note, note.OnsetMs, pending);
            }
            for (var k = 0; k < pending.Count;)
            {
                var cue = pending[k];
                if (cue.AtMs - at > OnsetToleranceMs) { k++; continue; }
                if (movement > 0 && placed >= previewHorizon) return;
                target.Cues.Add(cue with { Depth = movement });
                pending.RemoveAt(k);
                placed++;
            }
            movement++;
        }
    }
}
