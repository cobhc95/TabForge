using TabForge.Audio.Contracts;
using TabForge.Services.Music;

namespace TabForge.Playback;

// Owns: the canonical timeline: MIDI events at absolute time (ScoreEvent), notes (NoteEvent), bars (ScoreBar) and the timeline queries.
// Does not own: compiling the timeline (ScoreToMidiCompiler) and the playback engine (PlaybackEngine, app).
// Tests: no dedicated test class.

/// <summary>
/// One MIDI message at an absolute musical time (milliseconds) on one output device.
/// Status is the full status byte including the channel nibble.
/// </summary>
public sealed class ScoreEvent
{
    public double TimeMs;
    public int DeviceId;
    public int Channel;
    public int Status;
    public int Data1;
    public int Data2;
    /// <summary>Track that produced the event, or -1 for metronome/global events.</summary>
    public int TrackIndex = -1;
    /// <summary>A copy of the event that belongs to track number <paramref name="track"/> (a refresh numbering the tracks in another order).</summary>
    internal ScoreEvent WithTrack(int track) { var copy = (ScoreEvent)MemberwiseClone(); copy.TrackIndex = track; return copy; }
    /// <summary>
    /// Channel setup (program / volume / pan / reverb / chorus). Setup events are re-sent after a
    /// panic or a loop wrap, because <c>midiOutReset</c> clears device state.
    /// </summary>
    public bool IsSetup;
    /// <summary>A setup message that carries the mix value chased at the start position (a mix point of the skipped bars), not the track's base; a live push keeps it.</summary>
    public bool IsChased;
    /// <summary>A mix point's volume (CC7) or pan (CC10) as written, before its track's trim (<see cref="Models.MixPointLevels"/>); -1 for every other event.
    /// The live send trims it again from the live track, so a slider move is heard on the points at once.</summary>
    public int MixRaw = -1;
    /// <summary>Marks a metronome click whose note/velocity/subdivision can be selected at dispatch time.</summary>
    public bool IsMetronome;
    /// <summary>Count-in clicks remain enabled even when the playback metronome is toggled off.</summary>
    public bool IsCountInClick;
    public bool IsMetronomeAccent;
    /// <summary>An articulation keyswitch or controller the compiler sent before a note (see ScoreToMidiCompiler.Articulations): it belongs to its track's
    /// instrument, so a muted track still sends it (the latched state stays right); a MIDI file export leaves it out unless the dialog's articulation-map
    /// option is on.</summary>
    public bool IsArticulation;
    /// <summary>Tick within the beat on a 12-tick grid, allowing 1, 2, 3 or 4 subdivisions per beat.</summary>
    public int MetronomeTick;
    /// <summary>Matching note-on/off identifier, unique within this timeline.</summary>
    public int MetronomePairId;
    /// <summary>
    /// A compiled attack that was cut away (a repeated tremolo/trill attack after its note was shortened): kept while
    /// event indices are still in use, removed by the final sort so it is never sent.
    /// </summary>
    internal bool Dropped;

    public bool IsNoteOn => (Status & 0xF0) == MidiStatus.NoteOn && Data2 > 0;
    public bool IsNoteOff => (Status & 0xF0) == MidiStatus.NoteOff || ((Status & 0xF0) == MidiStatus.NoteOn && Data2 == 0);
}

/// <summary>
/// A single sounding note in absolute time, produced by the same compiler that generates MIDI.
/// This is the canonical stream consumed by the fretboard/score visualisation - views never
/// re-read the score.
/// </summary>
public sealed class NoteEvent
{
    public double OnsetMs;
    public double DurationMs;
    public int TrackIndex;
    public int Bar;
    public int Cell;
    public int VoiceIndex;
    public int StringIndex;
    public int Fret;
    public int Midi;
    public int Velocity = 100;
    public bool Dead;
    public bool Ghost;
    public bool LetRing;
    /// <summary>Bent or whammied note: these play on a second (effect) channel so a bend does not detune other notes.</summary>
    public bool UsesEffectChannel;
    /// <summary>The MIDI channel the note really plays on (its track's effect channel when <see cref="UsesEffectChannel"/> and one was free), or -1 when unknown.</summary>
    public int Channel = -1;
    /// <summary>Fade-in expression belongs to the merged sounding note, including tied continuations.</summary>
    public bool FadeIn;
    public string? ChordName;
    /// <summary>Short playing-technique tag shown on the fretboard (e.g. "TAP", "H/P"), or null.</summary>
    public string? Technique;
    /// <summary>Strummed chord: 1 = down-stroke (toward the high strings), -1 = up-stroke, 0 = not strummed.</summary>
    public sbyte Strum;
    /// <summary>The compact TF1 technique payload a "Keep techniques for TabForge" export writes at this note's tick; null when it has none.</summary>
    public string? TechniqueMarker;

    /// <summary>Indices into <see cref="ScoreTimeline.Events"/> of every note-off for this note.</summary>
    public List<int> OffEventIndices { get; } = new();

    /// <summary>
    /// Note-off indices that represent the end of a sustained articulation. Repeated attacks such as
    /// tremolo picking keep all releases in <see cref="OffEventIndices"/>, but only the final release
    /// should be moved by let-ring.
    /// </summary>
    public List<int> SustainOffEventIndices { get; } = new();

    /// <summary>The beats that merged into this note without an attack of their own (a tie destination, a legato slide target); null for most notes. The score lights them at their own beat.</summary>
    public List<NoteContinuation>? Continuations;

    /// <summary>
    /// The fret this note's own slide lands on when the landing beat merged into it (a legato slide target, a slide into a tied note), or -1.
    /// A slide whose target is picked again is a note of its own and leaves this at -1. The fretboard moves the dot here at <see cref="SlideEndMs"/>
    /// (FretboardSlideRules).
    /// </summary>
    public int SlideToFret = -1;
    /// <summary>The glide of that slide in absolute song time: the same window the pitch wheel glides in. Unused while <see cref="SlideToFret"/> is -1.</summary>
    public double SlideStartMs;
    public double SlideEndMs;
    /// <summary>Palm-muted (either spelling of the technique), whatever tag the note shows: the fretboard draws its string's muted ring.</summary>
    public bool PalmMuted;

    /// <summary>
    /// How the string itself moves the pitch while the note sounds, sampled with the pitch wheel it plays: the fretting finger's bend
    /// (<see cref="StringMotionSample.Finger"/>), its vibrato (<see cref="StringMotionSample.Vibrato"/>) and the tremolo bar
    /// (<see cref="StringMotionSample.Bar"/>), in song time order; a tie chain's links
    /// follow on. Slides are not in it (the fretboard moves the dot for those). Null when the note has no such movement.
    /// </summary>
    public List<StringMotionSample>? Motion;

    public double EndMs => OnsetMs + DurationMs;
}

/// <summary>One moment of a string's movement: song time, and the semitones the finger's bend, its vibrato and the tremolo bar move the pitch.</summary>
public readonly record struct StringMotionSample(double Ms, float Finger, float Bar, float Vibrato = 0);

/// <summary>A beat sustained by an earlier note instead of attacking again: where it sits in the score and the time it spans.</summary>
public sealed class NoteContinuation
{
    public double OnsetMs;
    public double EndMs;
    public int Bar;
    public int Cell;
    public int StringIndex;
    /// <summary>The fret the beat is written on (the slid-to fret for a legato slide target), or -1 when unknown.</summary>
    public int Fret = -1;
    /// <summary>This beat's own slide, when the beat after it merged too (a chain of legato slides): the fret it lands on, or -1, and its glide in absolute song time.</summary>
    public int SlideToFret = -1;
    public double SlideStartMs;
    public double SlideEndMs;
}

/// <summary>A performed bar in the playback order. <see cref="Bar"/> is the source bar index.</summary>
public readonly record struct ScoreBar(int Bar, double StartMs, double EndMs, int Slots, int Tempo, FermataSpan[]? Fermatas = null)
{
    /// <summary>Fraction (0..1) of the bar's slots reached at an absolute time, skipping the time a fermata holds the music.</summary>
    public double SlotFraction(double ms)
    {
        var length = Math.Max(1.0, EndMs - StartMs);
        if (Fermatas is null) return Math.Clamp((ms - StartMs) / length, 0, 1);
        var baseLength = Math.Max(1.0, length - FermataSpan.TotalExtraMs(Fermatas));
        return Math.Clamp(FermataSpan.Unwarp(Fermatas, ms - StartMs) / baseLength, 0, 1);
    }

    /// <summary>Absolute time at a fraction of the bar's slots (inverse of <see cref="SlotFraction"/>).</summary>
    public double MsAtFraction(double fraction)
    {
        var length = Math.Max(1.0, EndMs - StartMs);
        if (Fermatas is null) return StartMs + length * fraction;
        var baseLength = Math.Max(1.0, length - FermataSpan.TotalExtraMs(Fermatas));
        return StartMs + FermataSpan.Warp(Fermatas, baseLength * fraction);
    }
}

/// <summary>
/// Absolute-time MIDI event list compiled from a score: the single source of truth for playback,
/// visualisation and MIDI export.
/// </summary>
public sealed class ScoreTimeline
{
    public readonly List<ScoreEvent> Events = new();
    public readonly List<ScoreBar> Bars = new();
    public readonly List<NoteEvent> Notes = new();

    /// <summary>Per-channel program/controller messages; re-sent after a device reset.</summary>
    public readonly List<ScoreEvent> ChannelSetup = new();
    /// <summary>The ids of the tracks, in the order this timeline numbers them (<see cref="ScoreEvent.TrackIndex"/>); set when it is published, or when a refresh splices it from a differently ordered one. Null until then.</summary>
    public Guid[]? TrackIds;

    public double TotalMs;
    /// <summary>Length of the count-in (0 when disabled); music begins at this time when there is one.</summary>
    public double CountInMs;
    /// <summary>Absolute time of the first *sounding* event (start cell offset included).</summary>
    public double PlayFromMs;
    /// <summary>The start skipped performed bars or lane (clip controller) points, so the setup carries the mix and lane values chased from them (<see cref="ScoreEvent.IsChased"/>).</summary>
    public bool StartedAfterMixPoints;
    /// <summary>
    /// The trim of this timeline's mix points by track number, from the live song at the last live push (null until one): written on the owner thread,
    /// read by the engine's Outgoing on the scheduler thread through one volatile read. A later timeline has the levels compiled in and starts without.
    /// </summary>
    public TabForge.Models.MixTrim?[]? LiveMixTrims;

    /// <summary>
    /// Number of same-pitch releases that still land on the next attack after gap correction.
    /// Non-zero means a synth may swallow those retriggers. Computed before the event sort.
    /// </summary>
    public int RetriggerCollisions { get; set; }

    // Diagnostics for the sustain logic (tie/let-ring merging).
    public int TieMerges { get; set; }
    public int TieOrphans { get; set; }
    public int LetRingExtensions { get; set; }
    public double MaxLetRingExtensionMs { get; set; }
    public double LongestSoundingNoteMs { get; set; }
    public double LongestSoundingNoteAtBar { get; set; }

    private readonly Dictionary<int, NoteEvent[]> _byTrack = new();

    /// <summary>Per-track note array sorted by onset, cached for the visualiser and editor.</summary>
    public NoteEvent[] NotesFor(int trackIndex)
    {
        if (_byTrack.TryGetValue(trackIndex, out var cached)) return cached;
        var array = Notes.Where(n => n.TrackIndex == trackIndex).OrderBy(n => n.OnsetMs).ToArray();
        _byTrack[trackIndex] = array;
        return array;
    }

    /// <summary>The performed bar containing <paramref name="ms"/> (binary search).</summary>
    public ScoreBar BarAt(double ms) => Bars.Count == 0 ? default : Bars[BarIndexAt(ms)];

    /// <summary>The index in <see cref="Bars"/> (the performed position, not the source bar) of the bar containing <paramref name="ms"/>; -1 when there are no bars.</summary>
    public int BarIndexAt(double ms)
    {
        if (Bars.Count == 0) return -1;
        var lo = 0;
        var hi = Bars.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Bars[mid].StartMs <= ms + 1e-6) lo = mid; else hi = mid - 1;
        }
        return lo;
    }
}
