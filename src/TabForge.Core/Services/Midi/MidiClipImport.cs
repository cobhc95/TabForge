using TabForge.Models;
using TabForge.Services.Files;

namespace TabForge.Services.Midi;

// Owns: turning a Standard MIDI File into one MIDI clip (every note of every track, in seconds through the file's own tempo map).
//   ReadFile is the one bounded file read for every clip path (drop, drop-length probe, take-lane import).
// Does not own: parsing the file bytes (SmfReader), placing the clip or the undo step (the take-lane menu's import), or building a song from the file (MidiToSong).
// Tests: TabForge.Avalonia.Tests.TakeLaneMenuTests, MidiClipFileReadTests, MidiFileSizeLimitTests.
/// <summary>A MIDI file as a clip for a take lane.</summary>
public static class MidiClipImport
{
    /// <summary>The largest MIDI file read as a clip (a score file is a few hundred KB; this stops a mistaken pick).</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;

    /// <summary>The clip for the file at <paramref name="path"/>, read with the size limit. Throws an <see cref="InvalidDataException"/> marked <see cref="InputLimits.IsTooLarge"/> past
    /// <see cref="MaxFileBytes"/> (its message is the user's text), <see cref="InvalidDataException"/> or <see cref="IOException"/> otherwise.</summary>
    public static AudioClip? ReadFile(string path)
    {
        byte[] data;
        try { data = InputLimits.ReadBoundedBytes(path, MaxFileBytes, "MIDI file"); }
        catch (InvalidDataException ex) when (InputLimits.IsTooLarge(ex))
        {
            // The same refusal (still marked too large), naming the clip limit and the larger song limit so the person knows the file still opens as a song.
            var clip = new InvalidDataException(TooLargeMessage, ex);
            foreach (System.Collections.DictionaryEntry entry in ex.Data) clip.Data[entry.Key] = entry.Value;
            throw clip;
        }
        return Read(data, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>The refusal for a file over <see cref="MaxFileBytes"/>: the clip limit, and that a MIDI file opened as a song may be larger
    /// (<see cref="InputLimits.MaxGuitarProFileBytes"/>).</summary>
    public static string TooLargeMessage =>
        $"The MIDI file exceeds the {MaxFileBytes / (1024 * 1024)} MiB size limit for a clip on a track (open it as a song for up to "
        + $"{InputLimits.MaxGuitarProFileBytes / (1024 * 1024)} MiB).";

    /// <summary>The clip for the file's bytes (start 0, lane 0), or null when the file holds no notes. Throws <see cref="InvalidDataException"/> for a file that is not a readable MIDI score.</summary>
    public static AudioClip? Read(byte[] data, string name)
    {
        var file = SmfReader.Read(data);
        var notes = file.Tracks.SelectMany(track => track.Notes).OrderBy(note => note.Start).ThenBy(note => note.Pitch).ToList();
        if (notes.Count == 0) return null;
        var clipNotes = notes.Select(note =>
        {
            var start = SecondsAt(file, note.Start);
            return new ClipNote(start, Math.Max(0.001, SecondsAt(file, note.End) - start), note.Pitch, note.Velocity);
        }).ToList();
        var length = Math.Max(0.001, clipNotes.Max(note => note.StartSec + note.LengthSec));
        return new AudioClip { Name = name, Notes = clipNotes, SourceLengthSec = length, FileLengthSec = length };
    }

    // Ticks to seconds through the tempo changes (500000 microseconds per quarter until the first one).
    private static double SecondsAt(SmfFile file, long tick)
    {
        double seconds = 0;
        long previous = 0;
        var mpq = 500000;
        foreach (var (at, tempo) in file.Tempos)
        {
            if (at >= tick) break;
            seconds += (at - previous) * (double)mpq / 1_000_000 / file.Division;
            previous = at;
            mpq = tempo;
        }
        return seconds + (tick - previous) * (double)mpq / 1_000_000 / file.Division;
    }
}
