namespace TabForge.Services.Fingering;

// Owns: the cost formulas of design D section 4.5: per note, per shape, per hand position and per move between two events.
// Does not own: which shapes and positions are tried (FingeringShapes, FingeringEngine) and the weight values (FingeringOptions).
// Tests: FingeringLineTests, FingeringChordTests.
internal static class FingeringCost
{
    public const double Impossible = double.PositiveInfinity;
    /// <summary>Overlaps shorter than a 32nd note are legato playing, not a ringing note.</summary>
    public const double RingTolerance = 0.125;
    /// <summary>Events closer than this (quarter notes) count as a fast line.</summary>
    public const double FastGap = 0.5;

    /// <summary>The fret of the note on string <paramref name="s"/>: a pinned note keeps its own.</summary>
    public static int FretAt(Fretboard board, in FingerNote note, int s) =>
        (note.Flags & FingerFlags.Pinned) != 0 && s == note.String ? note.Fret : note.Pitch - board.OpenPitch[s];

    /// <summary>What one note costs on one string, whatever the hand position.</summary>
    public static double Note(FingeringWeights w, Fretboard board, in FingerNote note, int s, int fret)
    {
        var c = 0.0;
        if (fret == 0)
        {
            if ((note.Flags & FingerFlags.Vibrato) != 0) c += w.OpenVibrato;
            if (w.AvoidOpen) c += w.OpenBonus;
        }
        else if (w.PreferOpen) c += w.OpenBonus;   // the open-string bonus, written as a cost on fretted notes so costs stay >= 0
        if ((note.Flags & FingerFlags.Bend) != 0 && (s >= board.StringCount - 3 || fret < 3)) c += w.BendComfort;
        if ((note.Flags & FingerFlags.PalmMute) != 0 && s < 3) c += w.PalmMute;
        return c;
    }

    /// <summary>Span, skipped strings and pitch crossings of a whole shape. <paramref name="order"/> lists the notes lowest pitch first.</summary>
    public static double Shape(FingeringWeights w, ReadOnlySpan<FingerNote> notes, ReadOnlySpan<int> strings, ReadOnlySpan<int> frets,
        ReadOnlySpan<int> order)
    {
        int fMin = int.MaxValue, fMax = 0, sMin = int.MaxValue, sMax = -1, placed = 0, crossings = 0, lastString = -1, lastPitch = 0;
        foreach (var i in order)
        {
            var s = strings[i];
            if (s < 0) continue;
            placed++;
            sMin = Math.Min(sMin, s); sMax = Math.Max(sMax, s);
            if (frets[i] > 0) { fMin = Math.Min(fMin, frets[i]); fMax = Math.Max(fMax, frets[i]); }
            if (lastString >= 0 && notes[i].Pitch > lastPitch && s > lastString) crossings++;
            lastString = s; lastPitch = notes[i].Pitch;
        }
        if (placed < 2) return 0;
        var span = fMax >= fMin ? fMax - fMin : 0;
        return span * w.Span + (sMax - sMin + 1 - placed) * w.SkippedString + crossings * w.Crossing;
    }

    /// <summary>The part of a shape's cost that depends on the hand position <paramref name="p"/> (fret under the first finger; 0 = not known).</summary>
    public static double Position(FingeringWeights w, ReadOnlySpan<int> frets, ReadOnlySpan<int> strings, int fMin, int fMax, int p, bool fast)
    {
        if (p <= 0) return 0;
        var c = Math.Max(0, p - 12) * w.High;
        if (w.RegionHigh > 0) c += (p < w.RegionLow ? w.RegionLow - p : p > w.RegionHigh ? p - w.RegionHigh : 0) * w.Region;
        if (fMax > 0) c += Math.Max(0, fMax - fMin - (w.Reach(p) - 1)) * w.SpanBeyond;
        for (var i = 0; i < frets.Length; i++)
        {
            if (strings[i] < 0) continue;
            if (frets[i] > 0) c += Math.Max(0, frets[i] - p - 2) * w.Stretch;
            else if (fast && p > 5) c += w.OpenHighFast;
        }
        return c;
    }

    /// <summary>True when a fretted note at <paramref name="fret"/> lies under the hand at position <paramref name="p"/>.</summary>
    public static bool InReach(FingeringWeights w, int p, int fret) => fret <= 0 || p <= 0 || (fret >= p && fret <= p + w.Reach(p));

    /// <summary>The part of the move from one event's state to the next shape that does not depend on the new hand position; <see cref="Finish"/>
    /// adds the rest. Hard rules give <see cref="Impossible"/>, or <see cref="FingeringWeights.BrokenRule"/> when <paramref name="relaxed"/> (the
    /// event had no state otherwise). Carried notes are earlier notes still ringing at this event.</summary>
    public static MovePart Part(FingeringWeights w, Fretboard board, in Move m, bool relaxed)
    {
        var part = new MovePart();
        var broken = relaxed ? w.BrokenRule : Impossible;
        for (var c = 0; c < m.CarriedStrings.Length; c++)
        {
            var s = m.CarriedStrings[c];
            if (s < 0) continue;
            var reused = m.Strings.IndexOf(s);
            if (reused < 0) part.Released |= 1 << c;
            else if (m.Notes[reused].Pitch != m.CarriedPitches[c]) part.Fixed += broken;   // the same pitch again is a restrike
        }
        if (double.IsInfinity(part.Fixed)) return part;

        for (var i = 0; i < m.Notes.Length; i++)
        {
            var s = m.Strings[i];
            if (s < 0) continue;
            var flags = m.Notes[i].Flags;
            if ((flags & FingerFlags.TieFromPrevious) != 0) part.Fixed += TieCost(m, i, broken);
            if ((flags & (FingerFlags.LegatoFromPrevious | FingerFlags.SlideFromPrevious)) == 0) continue;
            part.Glide = true;
            var onString = m.PrevStrings.IndexOf(s) >= 0;
            var legato = (flags & FingerFlags.LegatoFromPrevious) != 0 && (flags & FingerFlags.SlideFromPrevious) == 0;
            if (!onString || (legato && !InReach(w, m.PrevPos, FretAt(board, m.Notes[i], s)))) part.Fixed += relaxed ? w.LegatoRun : Impossible;
            if (double.IsInfinity(part.Fixed)) return part;
        }

        var ps = Single(m.PrevStrings);
        var cs = Single(m.Strings);
        if (ps >= 0 && cs >= 0)
        {
            var skip = Math.Abs(m.Strings[cs] - m.PrevStrings[ps]);
            part.Single = true;
            part.StringSkip = Math.Max(0, skip - 1) * Speed(m.Dt) * w.StringChange;
            part.Repeated = m.Notes[cs].Pitch == m.PrevNotes[ps].Pitch && skip != 0;
            var f = FretAt(board, m.Notes[cs], m.Strings[cs]);
            part.Roll = skip == 1 && f > 0 && f == FretAt(board, m.PrevNotes[ps], m.PrevStrings[ps]) && m.Dt < FastGap;
        }
        else if (Placed(m.Strings) > 1 && Placed(m.PrevStrings) > 1)
        {
            for (var i = 0; i < m.Notes.Length; i++)
            {
                var s = m.Strings[i];
                if (s < 0) continue;
                var f = FretAt(board, m.Notes[i], s);
                if (f > 0 && !Holds(board, m, s, f)) part.ChordChanges++;
            }
        }
        return part;
    }

    /// <summary>The whole move to hand position <paramref name="pos"/>, given its <see cref="Shift"/>. The fixed part is a sum of whole weights, so adding the released
    /// notes after it gives the same number as adding them in note order.</summary>
    public static double Finish(FingeringWeights w, in MovePart part, ReadOnlySpan<int> carriedFrets, int pos, double shift)
    {
        var cost = part.Fixed;
        if (part.Released != 0)
            for (var c = 0; c < carriedFrets.Length; c++)
                if (((part.Released >> c) & 1) != 0 && !InReach(w, pos, carriedFrets[c])) cost += w.CarryRelease;
        if (double.IsInfinity(cost)) return cost;
        if (!part.Glide) cost += shift;
        if (part.Single)
        {
            cost += part.StringSkip;
            if (part.Repeated) cost += w.RepeatedPitch;
            if (part.Roll) cost += w.FingerRoll;
        }
        else for (var c = 0; c < part.ChordChanges; c++) cost += w.ChordFingerChange;
        return cost;
    }

    public static double Speed(double dt) => 1 / (0.25 + Math.Max(0, dt));

    /// <summary>What moving the hand costs (0 when it stays or a position is not known). Every other part of a move costs >= 0, so this is
    /// also a lower bound of a move without hammer-on, pull-off or slide.</summary>
    public static double Shift(FingeringWeights w, int prevPos, bool prevAllOpen, int pos, double speed) =>
        prevPos > 0 && pos > 0 && prevPos != pos ? (1.5 + Math.Abs(pos - prevPos)) * speed * w.Shift * (prevAllOpen ? 0.5 : 1) : 0;

    /// <summary>True when a note of the event starts with a hammer-on, pull-off or slide (the move then may not pay a shift).</summary>
    public static bool Glides(ReadOnlySpan<FingerNote> notes)
    {
        foreach (var n in notes) if ((n.Flags & (FingerFlags.LegatoFromPrevious | FingerFlags.SlideFromPrevious)) != 0) return true;
        return false;
    }

    private static double TieCost(in Move m, int i, double broken)
    {
        var pitch = m.Notes[i].Pitch;
        for (var k = 0; k < m.PrevNotes.Length; k++)
            if (m.PrevStrings[k] >= 0 && m.PrevNotes[k].Pitch == pitch)
                return m.PrevStrings[k] == m.Strings[i] ? 0 : broken;
        for (var c = 0; c < m.CarriedStrings.Length; c++)
            if (m.CarriedStrings[c] >= 0 && m.CarriedPitches[c] == pitch) return m.CarriedStrings[c] == m.Strings[i] ? 0 : broken;
        return 0;   // the note it continues is not in reach of the search: nothing to keep
    }

    private static bool Holds(Fretboard board, in Move m, int s, int f)
    {
        for (var k = 0; k < m.PrevNotes.Length; k++)
            if (m.PrevStrings[k] == s && FretAt(board, m.PrevNotes[k], s) == f) return true;
        return false;
    }

    /// <summary>The note index when exactly one note is placed, else -1.</summary>
    private static int Single(ReadOnlySpan<int> strings)
    {
        var index = -1;
        for (var i = 0; i < strings.Length; i++)
        {
            if (strings[i] < 0) continue;
            if (index >= 0) return -1;
            index = i;
        }
        return index;
    }

    private static int Placed(ReadOnlySpan<int> strings)
    {
        var n = 0;
        foreach (var s in strings) if (s >= 0) n++;
        return n;
    }
}

/// <summary>What the position-free part of a move looks at: the earlier event's notes, strings and hand position, this event's notes and
/// strings, the notes still ringing from before, and the time between the two events in quarter notes.</summary>
internal ref struct Move
{
    public ReadOnlySpan<FingerNote> PrevNotes;
    public ReadOnlySpan<int> PrevStrings;
    public int PrevPos;
    public ReadOnlySpan<FingerNote> Notes;
    public ReadOnlySpan<int> Strings;
    public ReadOnlySpan<int> CarriedStrings;
    public ReadOnlySpan<int> CarriedFrets;
    public ReadOnlySpan<int> CarriedPitches;
    public double Dt;
}

/// <summary>The position-free part of a move (<see cref="FingeringCost.Part"/>): hard-rule and ringing costs, the ringing notes (bit per
/// carried note) that are cut unless the new hand reaches them, whether a hammer-on or slide waives the shift, and the string-change terms.</summary>
internal struct MovePart
{
    public double Fixed;
    public int Released;
    public bool Glide, Single, Repeated, Roll;
    public double StringSkip;
    public int ChordChanges;
}
