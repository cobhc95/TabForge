namespace TabForge.Services.Fingering;

// Owns: the engine's input and output records: events of notes in quarter-note time, with no model types.
// Does not own: reading a track into events (TrackFingering) and the search (FingeringEngine).
// Tests: FingeringModelTests.

/// <summary>What the engine knows about a note besides its pitch. Pinned notes keep the string and fret they came with.</summary>
[Flags]
public enum FingerFlags : ushort
{
    None = 0, Pinned = 1, TieFromPrevious = 2, LegatoFromPrevious = 4, SlideFromPrevious = 8, Bend = 16, Vibrato = 32, Dead = 64,
    PalmMute = 128, Grace = 256,
}

/// <summary>One note of an event. <see cref="String"/> and <see cref="Fret"/> are read when <see cref="FingerFlags.Pinned"/> and always written;
/// String -1 means the note could not be placed. <see cref="End"/> is where it stops sounding, in quarter notes.</summary>
public struct FingerNote
{
    public int Pitch;
    public int String;
    public int Fret;
    public FingerFlags Flags;
    public double End;
}

/// <summary>Notes that start together, at <see cref="Start"/> quarter notes. <see cref="Confidence"/> (0..1) is written by the engine:
/// low means another fingering was nearly as good. <see cref="Flagged"/> is set when a rule had to be broken to place the event.</summary>
public sealed class FingerEvent
{
    public double Start;
    public FingerNote[] Notes = [];
    public float Confidence;
    public bool Flagged;
}

/// <summary>What <see cref="TrackFingering.Apply"/> did: notes read, notes moved, notes left where they were because no string fits,
/// and events whose confidence is low (worth a look).</summary>
public sealed record FingeringReport(int Notes, int Changed, int Unplaced, int LowConfidenceEvents);
