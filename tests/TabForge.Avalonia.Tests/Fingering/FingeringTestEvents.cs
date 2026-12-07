using System.Linq;
using TabForge.Services.Fingering;

namespace TabForge.Avalonia.Tests;

// Owns: building fingering-engine events for the Fingering tests.
// Does not own: any assertion (the Fingering test classes make them).
// Tests: the Fingering test classes that call it.
internal static class FingeringTestEvents
{
    public static Fretboard Standard => new([64, 59, 55, 50, 45, 40], 24);

    /// <summary>One event at <paramref name="start"/> whose notes sound for <paramref name="length"/> quarter notes.</summary>
    public static FingerEvent Ev(double start, double length, params int[] pitches) => new()
    {
        Start = start,
        Notes = pitches.Select(p => new FingerNote { Pitch = p, String = -1, End = start + length }).ToArray(),
    };

    /// <summary>A single-note line, one note every <paramref name="step"/> quarter notes.</summary>
    public static FingerEvent[] Line(double step, params int[] pitches) => pitches.Select((p, i) => Ev(i * step, step, p)).ToArray();

    public static FingerEvent Pinned(FingerEvent ev, int note, int s, int fret)
    {
        ev.Notes[note].String = s;
        ev.Notes[note].Fret = fret;
        ev.Notes[note].Flags |= FingerFlags.Pinned;
        return ev;
    }
}
