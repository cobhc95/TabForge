using TabForge.Models;

namespace TabForge.Services.Fingering;

// Owns: the neck the engine fingers on: sounding open pitch per string (capo included) and the highest fret.
// Does not own: the track's tuning editing. It does not reuse InstrumentLayout, which would make this namespace name Services.Editing.
// Tests: FingeringModelTests.

/// <summary>Open pitch per string, index 0 = highest string, full and partial capo included; frets count from the capo.</summary>
public readonly record struct Fretboard(int[] OpenPitch, int MaxFret)
{
    public int StringCount => OpenPitch.Length;

    public static Fretboard Of(TrackModel track) => new(
        Enumerable.Range(0, track.StringTunings.Count).Select(s => track.StringTunings[s] + track.EffectiveCapo(s)).ToArray(),
        track.NumberOfFrets > 0 ? track.NumberOfFrets : 24);

    /// <summary>The fret that sounds <paramref name="pitch"/> on string <paramref name="s"/>, or -1 when the string cannot play it.</summary>
    public int FretOf(int s, int pitch)
    {
        var f = pitch - OpenPitch[s];
        return f >= 0 && f <= MaxFret ? f : -1;
    }
}
