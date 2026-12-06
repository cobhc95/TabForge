using System.Collections.Generic;

namespace TabForge.Playback;

// Owns: which fret a sounding note shows at a song time when a slide moves it without a new attack (a legato slide target, a slide into a tied note,
//     a chain of legato slides), the next time that fret changes, and the slide landings still ahead (SlideCue) for the look-ahead lists.
//     Rule: the dot jumps to the slide's target at the END of the glide (NoteEvent.SlideEndMs, the moment the pitch wheel reaches the target), so what
//     is shown lands with what is heard; a merged beat then shows its own written fret from its onset.
// Does not own: the slide data itself (ScoreToMidiCompiler.Techniques.cs fills NoteEvent.SlideToFret and NoteContinuation.Fret at compile time), the
//     note lists (InstrumentPlaybackLists) or the drawing (InstrumentPanelView, FretboardPlaybackMarkers).
// Tests: TabForge.Avalonia.Tests.FretboardSlideRulesTests.
// Threads: pure, allocation-free (a for loop over the note's continuations); called once per membership fill from the UI thread.

/// <summary>A slide landing still ahead: on string <see cref="String"/> the finger moves from <see cref="FromFret"/> to <see cref="Fret"/> at
/// <see cref="AtMs"/>. <see cref="Depth"/> is its movement in the look-ahead: 0 shows with Next, 1 and more with Upcoming at that depth.</summary>
public readonly record struct SlideCue(int String, int FromFret, int Fret, double AtMs, int Depth);

public static class FretboardSlideRules
{
    /// <summary>The fret <paramref name="note"/> shows at <paramref name="nowMs"/>: its written fret, then each slide target from its glide's end and
    /// each merged beat's fret from its onset, in order. Changes at or after the note's end are never shown.</summary>
    public static int ShownFretAt(NoteEvent note, double nowMs)
    {
        var fret = note.Fret;
        var steps = StepCount(note);
        for (var k = 0; k < steps; k++)
            if (StepAt(note, k, out var at, out var to) && at < note.EndMs && at <= nowMs) fret = to;
        return fret;
    }

    /// <summary>The fret the finger is left on when the note ends: a released or recent note shows it.</summary>
    public static int LastFret(NoteEvent note) => ShownFretAt(note, note.EndMs);

    /// <summary>The first time after <paramref name="nowMs"/> at which the shown fret changes, or positive infinity.</summary>
    public static double NextChangeMs(NoteEvent note, double nowMs)
    {
        var next = double.PositiveInfinity;
        var fret = note.Fret;
        var steps = StepCount(note);
        for (var k = 0; k < steps; k++)
        {
            if (!StepAt(note, k, out var at, out var to) || at >= note.EndMs) continue;
            if (to != fret && at > nowMs && at < next) next = at;
            fret = to;
        }
        return next;
    }

    /// <summary>Adds to <paramref name="cues"/> each change of the shown fret after <paramref name="afterMs"/>, in time order (depth 0; the caller
    /// sets the movement depth). Adds nothing for a note without slides; allocates nothing once the list has room.</summary>
    public static void AddCues(NoteEvent note, double afterMs, List<SlideCue> cues)
    {
        var fret = note.Fret;
        var steps = StepCount(note);
        for (var k = 0; k < steps; k++)
        {
            if (!StepAt(note, k, out var at, out var to) || at >= note.EndMs) continue;
            if (to != fret && at > afterMs) cues.Add(new SlideCue(note.StringIndex, fret, to, at, 0));
            fret = to;
        }
    }

    // The steps of a note, in order: its own slide's landing, then for each merged beat its written fret at its onset and its own slide's landing.
    private static int StepCount(NoteEvent note) => 1 + 2 * (note.Continuations?.Count ?? 0);

    private static bool StepAt(NoteEvent note, int k, out double at, out int fret)
    {
        if (k == 0)
        {
            (at, fret) = (note.SlideEndMs, note.SlideToFret);
            return fret >= 0;
        }
        var link = note.Continuations![(k - 1) / 2];
        (at, fret) = (k - 1) % 2 == 0 ? (link.OnsetMs, link.Fret) : (link.SlideEndMs, link.SlideToFret);
        return fret >= 0;
    }
}
