using TabForge.Models;
using TabForge.Services.Midi;
using TabForge.Services.Music;

namespace TabForge.Services.Import;

// Owns: a track read from a notation staff with no tab (pitches, not frets): guitar or bass (a bass clef whose notes sit low), the octave the
//   notes are played in (guitar and bass sound an octave below the written note; a part out of reach moves by octaves, with a review item),
//   a first string and fret for each note, and then the tuning and fingering chosen by the engine as in a MIDI import.
// Does not own: reading the pitches (RasterPitch), the bars and cells (PdfSongBuilder) or the engine (MidiToSong.FingerNotation).
// Tests: PdfNotationOnlyImportTests.
/// <summary>Turns the pitches of a notation-only staff into a fretted guitar or bass track.</summary>
internal static class PdfPitchedTrack
{
    public const string OctaveMoved = "notes moved by an octave to fit the instrument", TuningChosen = "tuning chosen to fit the notes",
        OutOfRange = "a note is out of the instrument's range";
    private const int LowestGuitar = 35, LowestBass = 23, Frets = 24;

    /// <summary>Whether track <paramref name="t"/> was read as pitches.</summary>
    public static bool IsPitched(List<PdfBar> bars, int t) =>
        bars.Any(b => b.Beats.Length > t && b.Beats[t] is { } beats && beats.Any(beat => beat.Frets.Any(f => f.Pitch > 0)));

    /// <summary>The instrument and tuning for the pitches of track <paramref name="t"/>, moving them by octaves into its reach when they are
    /// not (the pitches in <paramref name="bars"/> change). A bass clef whose notes are low makes a bass, an octave below the written notes.</summary>
    public static int[] Prepare(List<PdfBar> bars, int t, RasterClef clef, List<PdfReviewItem> review)
    {
        var pitches = bars.Where(b => b.Beats.Length > t && b.Beats[t] is not null).SelectMany(b => b.Beats[t]!).SelectMany(b => b.Frets)
            .Where(f => f.Pitch > 0).Select(f => f.Pitch).ToList();
        if (pitches.Count == 0) return PdfHeader.StandardTuning(6);
        int low = pitches.Min(), high = pitches.Max();
        // A bass clef with low notes is a bass part, written an octave above how it sounds; a part below the guitar's reach (read in treble,
        // where TabForge prints a bass too) is a bass part as it stands.
        var bass = clef == RasterClef.Bass ? low - 12 >= LowestBass && high - 12 <= 43 + Frets - 7 : low < LowestGuitar && low >= LowestBass && high <= 43 + Frets - 7;
        var shift = bass && clef == RasterClef.Bass ? -12 : 0;
        var lowest = bass ? LowestBass : LowestGuitar;
        var highest = (bass ? 43 : 64) + Frets;
        var moved = false;
        while (low + shift < lowest) { shift += 12; moved = true; }
        while (high + shift > highest && low + shift - 12 >= lowest) { shift -= 12; moved = true; }
        if (moved) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, OctaveMoved));
        if (shift != 0)
            foreach (var bar in bars.Where(b => b.Beats.Length > t && b.Beats[t] is not null))
                foreach (var beat in bar.Beats[t]!)
                    for (var i = 0; i < beat.Frets.Count; i++)
                        if (beat.Frets[i].Pitch > 0) beat.Frets[i] = beat.Frets[i] with { Pitch = beat.Frets[i].Pitch + shift };
        if (!bass) return PdfHeader.StandardTuning(6);
        return low + shift < 28 ? new[] { 43, 38, 33, 28, 23 } : new[] { 43, 38, 33, 28 };
    }

    /// <summary>A first place for a pitch (the engine moves it): the string giving the lowest fret not below 0, else the nearest end of the neck.</summary>
    public static (int String, int Fret) Place(IReadOnlyList<int> tuning, int pitch)
    {
        var best = -1;
        for (var s = 0; s < tuning.Count; s++)
            if (pitch - tuning[s] is >= 0 and <= Frets && (best < 0 || pitch - tuning[s] < pitch - tuning[best])) best = s;
        if (best >= 0) return (best, pitch - tuning[best]);
        return pitch < tuning.Min() ? (tuning.Count - 1, 0) : (0, Frets);
    }

    /// <summary>Chooses the tuning and every note's string and fret with the engine, as a MIDI import with the engine fingering does.</summary>
    public static void Finger(TrackModel track, int t, List<PdfBar> bars, ImportContext context, List<PdfReviewItem> review)
    {
        var notes = new List<(double, double, int)>();
        var signatures = new List<(int, int)>();
        var barStart = 0.0;
        for (var b = 0; b < track.Measures.Count; b++)
        {
            signatures.Add((bars[b].Numerator, bars[b].Denominator));
            foreach (var (_, cell, start) in MusicTime.BeatOnsets(track.Measures[b].Cells))
                foreach (var note in cell.Notes.Where(n => !n.Tied))
                    notes.Add(((barStart + start) / 4, (barStart + start + MusicTime.CellSlots(cell)) / 4, note.MidiValue));
            barStart += MusicTime.BarSlots(bars[b].Numerator, bars[b].Denominator);
        }
        var (tuning, unplaced) = MidiToSong.FingerNotation(track, notes, signatures, context);
        if (tuning is not null) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, $"{TuningChosen}: {tuning}"));
        if (unplaced > 0) review.Add(new PdfReviewItem(t + 1, 0, 1, 1, OutOfRange));
    }
}
