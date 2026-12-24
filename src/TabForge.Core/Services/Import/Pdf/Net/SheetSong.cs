namespace TabForge.Services.Import;

// Owns: what the reader hands on: notes, beats, bars and the song, as plain data.
// Does not own: finding them (SheetReader, SheetDecoder) or making the score of them (SheetSongBuilder).
// Tests: SheetReaderTests.
[Flags]
internal enum SheetMarks
{
    None = 0, Hopo = 1, Slide = 2, Bend = 4, Vibrato = 8, Harmonic = 16, PalmMute = 32, LetRing = 64, Ghost = 128, Accent = 256, Staccato = 512, Dead = 1024, Tied = 2048,
}

/// <summary>A note as read: a string and fret, or a pitch (<see cref="Midi"/> above 0) where only notation stands.</summary>
internal readonly record struct SheetNote(int String, int Fret, int Midi, SheetMarks Marks);

/// <summary>A beat as read: its voice (0 or 1), onset and length in ticks (960 a quarter), and written value (a tuplet of 0 is none).</summary>
internal sealed record SheetBeat(int Voice, int Onset, int Length, int Denominator, int Dots, (int Notes, int Of) Tuplet, bool Rest, bool Grace, List<SheetNote> Notes);

/// <summary>A bar as read. <see cref="Unsure"/>: its note values do not add up to its time signature. <see cref="Doubtful"/>: a figure, note head or beat in it was
/// not read with certainty.</summary>
internal sealed record SheetBar(int Page, int System, int Numerator, int Denominator, bool RepeatStart, bool RepeatEnd, bool Unsure, bool Doubtful, List<SheetBeat> Beats);

/// <summary>The song the sheet reader read: its first part. Tempo and tuning are null when the pages do not say them.</summary>
internal sealed record SheetSong(int? Tempo, int[]? Tuning, int Strings, int Capo, bool FromNotation, bool BassClef, List<SheetBar> Bars, List<string> Text)
{
    /// <summary>A piano: the bars of its lower staff, as many as <see cref="Bars"/>.</summary>
    public List<SheetBar>? LowerStaff { get; init; }

    /// <summary>The parts under this one in a score of several, each with as many bars.</summary>
    public List<SheetSong> Others { get; init; } = [];
}
