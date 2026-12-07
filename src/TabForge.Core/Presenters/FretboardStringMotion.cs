using System;
using System.Collections.Generic;
using TabForge.Playback;

namespace TabForge.Presenters;

// Owns: how far a string moves on the fretboard for the techniques that change its pitch while it sounds: a bend pushes the string sideways at
//   the fretting finger, as far as the pitch it plays needs; vibrato shakes it a little at the speed heard; a tremolo bar dive slackens every
//   string so it sways gently until the bar comes back. The movement is read from the note's own pitch curve (NoteEvent.Motion), the one the
//   audio plays, eased over a short window so it follows the sound in time without snapping.
// Does not own: the curve (ScoreToMidiCompiler.PitchCurves.cs), the drawing (FretboardArtist.DrawStrings) or the frame loop (InstrumentPanelView.StringVibration.cs).
// Tests: TabForge.Avalonia.Tests.FretboardStringMotionTests.
public static class FretboardStringMotion
{
    /// <summary>How far a whole-tone bend (2 semitones) pushes the string at the finger, in string gaps: about one and a third, as on a real neck.</summary>
    public const double WholeToneReach = 1.3;

    /// <summary>The furthest a bend pushes the string, in string gaps.</summary>
    public const double MaxReach = 2;

    /// <summary>How far vibrato shakes the string per semitone, and at most, in string gaps: a small shake, not a bend.</summary>
    public const double VibratoPerSemitone = 0.25, MaxVibrato = 0.25;

    /// <summary>The window the movement is eased over, in milliseconds: a quick change takes about this long, still in time with the song.</summary>
    public const double EaseMs = 100;
    private const int EaseSteps = 5;

    /// <summary>Below this many semitones the push grows in a straight line, so a vibrato passes smoothly through the rest position.</summary>
    private const double LinearBelow = 0.5;

    /// <summary>How far a full dive (12 semitones down) lets the strings sway, in string gaps.</summary>
    public const double FullDiveSway = 0.3;

    /// <summary>How fast a slack string sways, in cycles a second: the thinnest string the fastest.</summary>
    private const double SwayHzThin = 2.4, SwayHzThick = 1.6;

    /// <summary>
    /// The finger, bar and vibrato semitones of <paramref name="motion"/> at <paramref name="ms"/>: straight between samples, the last sample held until
    /// <paramref name="endMs"/> (a tied bend stays up), and nothing before the first sample or after the note ends.
    /// </summary>
    public static (double Finger, double Bar, double Vibrato) At(IReadOnlyList<StringMotionSample>? motion, double ms, double endMs)
    {
        if (motion is not { Count: > 0 } || ms < motion[0].Ms || ms >= endMs) return default;
        var last = motion[^1];
        if (ms >= last.Ms) return (last.Finger, last.Bar, last.Vibrato);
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
        return (a.Finger + (b.Finger - a.Finger) * t, a.Bar + (b.Bar - a.Bar) * t, a.Vibrato + (b.Vibrato - a.Vibrato) * t);
    }

    /// <summary>
    /// <see cref="At"/> averaged over the last <see cref="EaseMs"/>: a bend that snaps up or down moves over about a tenth of a second, a vibrato's
    /// shake is softened, and the string still follows the song's time. Nothing once the note has ended.
    /// </summary>
    public static (double Finger, double Bar, double Vibrato) Eased(IReadOnlyList<StringMotionSample>? motion, double ms, double endMs)
    {
        if (motion is not { Count: > 0 } || ms >= endMs) return default;
        double finger = 0, bar = 0, vibrato = 0;
        for (var k = 0; k < EaseSteps; k++)
        {
            var (f, b, v) = At(motion, ms - EaseMs * k / (EaseSteps - 1), endMs);
            finger += f; bar += b; vibrato += v;
        }
        return (finger / EaseSteps, bar / EaseSteps, vibrato / EaseSteps);
    }

    /// <summary>How far vibrato shakes the string sideways for <paramref name="semitones"/> of it, in string gaps: a small, even shake.</summary>
    public static double VibratoReach(double semitones) => Math.Clamp(semitones * VibratoPerSemitone, -MaxVibrato, MaxVibrato);

    /// <summary>
    /// How far the finger pushes the string sideways for <paramref name="semitones"/> of bend, in string gaps (signed like the semitones).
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
    /// at <paramref name="ms"/> song time. A pulled-up bar tightens the strings: they stay straight. Each string sways gently at its own pace (the
    /// thin ones a little faster), so the strings look loose rather than moving as one.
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
