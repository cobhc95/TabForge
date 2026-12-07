using System;
using System.Collections.Generic;
using TabForge.Playback;

namespace TabForge.Presenters;

// Owns: how far a string moves on the fretboard for the techniques that change its pitch while it sounds: a bend or finger vibrato pushes the
//   string sideways at the fretting finger, as far as the pitch it plays needs, and a tremolo bar dive slackens every string so it sways loosely
//   until the bar comes back. The movement is read from the note's own pitch curve (NoteEvent.Motion), the one the audio plays, so the string
//   moves as far and as fast as the sound changes.
// Does not own: the curve (ScoreToMidiCompiler.PitchCurves.cs), the drawing (FretboardArtist.DrawStrings) or the frame loop (InstrumentPanelView.StringVibration.cs).
// Tests: TabForge.Avalonia.Tests.FretboardStringMotionTests.
public static class FretboardStringMotion
{
    /// <summary>How far a whole-tone bend (2 semitones) pushes the string at the finger, in string gaps: about one and a third, as on a real neck.</summary>
    public const double WholeToneReach = 1.3;

    /// <summary>The furthest a bend pushes the string, in string gaps.</summary>
    public const double MaxReach = 3;

    /// <summary>Below this many semitones the push grows in a straight line, so a vibrato passes smoothly through the rest position.</summary>
    private const double LinearBelow = 0.5;

    /// <summary>How far a full dive (12 semitones down) lets the strings sway, in string gaps.</summary>
    public const double FullDiveSway = 0.6;

    /// <summary>How fast a slack string sways, in cycles a second: the thinnest string the fastest.</summary>
    private const double SwayHzThin = 4.6, SwayHzThick = 3.0;

    /// <summary>
    /// The finger and bar semitones of <paramref name="motion"/> at <paramref name="ms"/>: straight between samples, the last sample held until
    /// <paramref name="endMs"/> (a tied bend stays up), and nothing before the first sample or after the note ends.
    /// </summary>
    public static (double Finger, double Bar) At(IReadOnlyList<StringMotionSample>? motion, double ms, double endMs)
    {
        if (motion is not { Count: > 0 } || ms < motion[0].Ms || ms >= endMs) return default;
        var last = motion[^1];
        if (ms >= last.Ms) return (last.Finger, last.Bar);
        // The first sample after ms: binary search, the curve is in time order.
        int lo = 0, hi = motion.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (motion[mid].Ms <= ms) lo = mid + 1; else hi = mid;
        }
        var b = motion[lo];
        var a = motion[lo - 1];
        var span = b.Ms - a.Ms;
        var t = span <= 0 ? 1 : (ms - a.Ms) / span;
        return (a.Finger + (b.Finger - a.Finger) * t, a.Bar + (b.Bar - a.Bar) * t);
    }

    /// <summary>
    /// How far the finger pushes the string sideways for <paramref name="semitones"/> of bend or vibrato, in string gaps (signed like the semitones).
    /// The pitch rises with the string's stretch, which grows with the square of the push, so the push grows with the square root of the bend.
    /// </summary>
    public static double BendReach(double semitones)
    {
        var size = Math.Abs(semitones);
        if (size <= 0) return 0;
        var unit = WholeToneReach / Math.Sqrt(2);
        var reach = size < LinearBelow ? unit * size / Math.Sqrt(LinearBelow) : unit * Math.Sqrt(size);
        return Math.Sign(semitones) * Math.Min(MaxReach, reach);
    }

    /// <summary>
    /// The sideways sway of a slack string while the tremolo bar is pushed down by <paramref name="barSemitones"/> (negative), in string gaps,
    /// at <paramref name="ms"/> song time. A pulled-up bar tightens the strings: they stay straight. Each string sways at its own pace (the thin
    /// ones faster), so the strings look loose rather than moving as one.
    /// </summary>
    public static double Sway(double barSemitones, double ms, int stringIndex, int strings)
    {
        if (barSemitones >= 0) return 0;
        var depth = FullDiveSway * Math.Sqrt(Math.Min(12, -barSemitones) / 12);
        var thickness = strings <= 1 ? 0 : Math.Clamp(stringIndex / (double)(strings - 1), 0, 1);
        var hz = SwayHzThin + (SwayHzThick - SwayHzThin) * thickness;
        return depth * Math.Sin(2 * Math.PI * hz * ms / 1000 + stringIndex * 1.7);
    }

}
