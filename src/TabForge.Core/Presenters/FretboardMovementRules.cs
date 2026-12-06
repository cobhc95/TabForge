using System.Collections.Generic;
using TabForge.Playback;

namespace TabForge.Presenters;

// Owns: which positions the playback movement lines join: each next note to the sounding note on the same string (the held notes, or the released
//   chord during a rest). A line needs the fret to change; a note of the sounding chord itself, a repeated shape or a string with no sounding
//   note gets no line. A line starts from the fret the finger is on: a held note's shown fret (a legato slide moves it to the slid-to fret,
//   FretboardSlideRules) or a released note's last fret; a slide landing that is the next movement (a SlideCue of depth 0) is a line of its own.
// Does not own: drawing the lines (InstrumentPanelView) or building the note lists (InstrumentPlaybackSnapshot).
// Tests: TabForge.Avalonia.Tests.FretboardMovementRulesTests.
public static class FretboardMovementRules
{
    /// <summary>One line: the finger's position on a string now, and where it goes next.</summary>
    public readonly record struct Move((int String, int Fret) From, (int String, int Fret) To);

    /// <summary>The lines to draw, empty when the hand does not move. The sounding shape is <paramref name="held"/>, or <paramref name="released"/>
    /// when nothing is held.</summary>
    public static List<Move> Between(IReadOnlyList<NoteEvent> held, IReadOnlyList<NoteEvent> released, IReadOnlyList<NoteEvent> next) =>
        Between(held, null, released, next, null);

    /// <summary>The lines to draw, as above, starting from where each finger is: <paramref name="heldFrets"/> holds the fret each held note shows
    /// (InstrumentPlaybackSnapshot.NowFrets; null for their written frets), a released note starts from its last fret, and each slide landing of
    /// depth 0 in <paramref name="cues"/> draws a line from the fret it leaves to the fret it lands on.</summary>
    public static List<Move> Between(IReadOnlyList<NoteEvent> held, IReadOnlyList<int>? heldFrets, IReadOnlyList<NoteEvent> released, IReadOnlyList<NoteEvent> next,
        IReadOnlyList<SlideCue>? cues)
    {
        var moves = new List<Move>();
        var fromHeld = held.Count > 0;
        var current = fromHeld ? held : released;
        foreach (var target in next)
        {
            if (SameChordAsAny(current, target)) continue;
            for (var i = 0; i < current.Count; i++)
            {
                var now = current[i];
                if (now.StringIndex != target.StringIndex) continue;
                var from = !fromHeld ? FretboardSlideRules.LastFret(now) : heldFrets is not null && i < heldFrets.Count ? heldFrets[i] : now.Fret;
                if (from != target.Fret) moves.Add(new Move((now.StringIndex, from), (target.StringIndex, target.Fret)));
                break;
            }
        }
        if (cues is not null)
            foreach (var cue in cues)
                if (cue.Depth == 0 && cue.FromFret != cue.Fret) moves.Add(new Move((cue.String, cue.FromFret), (cue.String, cue.Fret)));
        return moves;
    }

    /// <summary>Whether a note is struck on a string and fret that a sounding note already holds: a repeat, so it needs no next marker.</summary>
    public static bool Repeats(IReadOnlyList<NoteEvent> sounding, NoteEvent note)
    {
        foreach (var n in sounding) if (n.StringIndex == note.StringIndex && n.Fret == note.Fret) return true;
        return false;
    }

    /// <summary>As above, with the fret each sounding note shows now (<paramref name="soundingFrets"/>, parallel to <paramref name="sounding"/>): a note
    /// struck where a slide has already moved the finger is a repeat too.</summary>
    public static bool Repeats(IReadOnlyList<NoteEvent> sounding, IReadOnlyList<int> soundingFrets, NoteEvent note)
    {
        for (var i = 0; i < sounding.Count; i++)
            if (sounding[i].StringIndex == note.StringIndex && (i < soundingFrets.Count ? soundingFrets[i] : sounding[i].Fret) == note.Fret) return true;
        return false;
    }

    private static bool SameChordAsAny(IReadOnlyList<NoteEvent> notes, NoteEvent note)
    {
        foreach (var n in notes)
            if (n.Bar == note.Bar && n.Cell == note.Cell && n.VoiceIndex == note.VoiceIndex && n.TrackIndex == note.TrackIndex) return true;
        return false;
    }
}
