using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using TabForge.Models;

namespace TabForge.Avalonia.Tests;

// Owns: scoring one imported sample sheet against its answer key (keys/<file>.json beside the sheets folder, or the folder
//   TABFORGE_SHEET_KEYS names): the first bars of the key's staff against the first bars of the first track. A note is right when the
//   bar holds it (the fret on its string for tab and letter tab, the sounding pitch for notation: a treble clef is read as guitar, an
//   octave down); it is right in time when it also starts where the key's durations put it. A bar with a wrong, missing or extra note
//   that the import did not flag is counted as an unflagged miss. The key's bars are taken in order (its pickup bar 0 is the song's bar 1).
//   Bars the key marks unreadable are left out; a key of kind "none" (no music) is right when the import reads no notes.
// Does not own: importing the sheet or the report table (PdfSheetSampleTests) or writing the keys (keys/README.md, written by hand).
// Tests: PdfSheetSampleTests (this is its helper).
internal sealed record SheetKeyScore(int Expected, int Right, int Timed, int TimedOf, int Extra, int Bars, int UnflaggedMissBars)
{
    /// <summary>The key says the sheet holds no music (kind "none"): right when nothing is read.</summary>
    public bool NoMusic { get; init; }

    public double Accuracy => Expected == 0 ? 1 : (double)Right / Expected;

    public double TimedAccuracy => TimedOf == 0 ? 1 : (double)Timed / TimedOf;

    public static SheetKeyScore Sum(IEnumerable<SheetKeyScore> scores)
    {
        var list = scores.ToList();
        return new SheetKeyScore(list.Sum(s => s.Expected), list.Sum(s => s.Right), list.Sum(s => s.Timed), list.Sum(s => s.TimedOf), list.Sum(s => s.Extra),
            list.Sum(s => s.Bars), list.Sum(s => s.UnflaggedMissBars));
    }
}

internal static class PdfSheetKeys
{
    private const string Variable = "TABFORGE_SHEET_KEYS";
    private const double Slack = 1.0 / 64;

    /// <summary>The keys folder: TABFORGE_SHEET_KEYS, else "keys" beside the sheets folder (null when there is none).</summary>
    public static string? Folder(string sheets)
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } named) return Directory.Exists(named) ? named : null;
        var parent = Path.GetDirectoryName(Path.GetFullPath(sheets).TrimEnd(Path.DirectorySeparatorChar));
        var folder = parent is null ? null : Path.Combine(parent, "keys");
        return folder is not null && Directory.Exists(folder) ? folder : null;
    }

    /// <summary>The key of <paramref name="file"/> scored against <paramref name="song"/> (null when the folder has no key for it or the key
    /// holds no bars). <paramref name="flagged"/> are the 1-based bars of the first track the import flagged; a bar with a miss is described in
    /// <paramref name="log"/> when one is given.</summary>
    public static SheetKeyScore? Score(string? folder, string file, SongProject? song, IReadOnlySet<int> flagged, List<string>? log = null)
    {
        var path = folder is null ? null : Path.Combine(folder, file + ".json");
        if (path is null || !File.Exists(path)) return null;
        using var key = JsonDocument.Parse(File.ReadAllText(path));
        var root = key.RootElement;
        // A sheet no one could key yet (README: 60-other, "NEEDS MANUAL KEY") is left out; a sheet with no music is right when nothing is read.
        if ((Text(root, "notes") ?? "").Contains("NEEDS MANUAL KEY", StringComparison.OrdinalIgnoreCase)) return null;
        if (Text(root, "kind") == "none")
        {
            var read = song?.Tracks.Where(t => !t.IsAudio).Sum(t => t.Measures.Sum(m => m.Cells.Sum(c => c.Notes.Count))) ?? 0;
            log?.Add($"  no music in the key; {read} notes read");
            return new SheetKeyScore(0, 0, 0, 0, read, 1, read > 0 ? 1 : 0) { NoMusic = true };
        }
        if (!root.TryGetProperty("bars", out var bars) || bars.ValueKind != JsonValueKind.Array || bars.GetArrayLength() == 0) return null;
        var clef = Text(root, "clef") ?? "";
        var pitched = Text(root, "kind") == "notation";
        var track = song?.Tracks.FirstOrDefault(t => !t.IsAudio);
        // A key of one voice of two ("upper voice only") does not hold the other voice's notes, so notes read beyond it are not counted.
        var oneVoice = (Text(root, "staff") ?? "").Contains("voice only", StringComparison.OrdinalIgnoreCase);
        // The octave TabForge gives notation is its choice (a treble staff is read as guitar, an octave down, and moved to fit the
        // instrument), so the sheet's notes are compared at the octave that matches best; the written octave wins a tie.
        var shifts = pitched ? new[] { clef.StartsWith("treble", StringComparison.Ordinal) ? -12 : 0, 0, -12, 12, -24, 24 } : new[] { 0 };
        var best = shifts.Select(s => Score(bars, track, pitched, s, oneVoice, flagged, null)).MaxBy(s => s.Right)!;
        var shift = shifts[Array.FindIndex(shifts, s => Score(bars, track, pitched, s, oneVoice, flagged, null) == best)];
        return Score(bars, track, pitched, shift, oneVoice, flagged, log);
    }

    private static SheetKeyScore Score(JsonElement bars, TrackModel? track, bool pitched, int shift, bool oneVoice, IReadOnlySet<int> flagged, List<string>? log)
    {
        int expected = 0, right = 0, timed = 0, timedOf = 0, extra = 0, misses = 0, count = 0, scored = 0;
        if (log is not null && shift != 0) log.Add($"  (key pitches compared {shift:+0;-0} semitones from the written note)");
        foreach (var bar in bars.EnumerateArray())
        {
            // The key's bars in order against the song's (a key numbers a pickup bar 0; the import makes it the first bar).
            var number = ++count;
            if (bar.TryGetProperty("unreadable", out var unreadable) && unreadable.ValueKind == JsonValueKind.True) continue;
            scored++;
            var want = Wanted(bar, pitched, shift);
            var got = track is not null && number - 1 < track.Measures.Count ? Got(track, track.Measures[number - 1], pitched) : new List<(double? At, int Value)>();
            var pool = got.Select(g => g.Value).ToList();
            var barRight = 0;
            foreach (var w in want)
                if (pool.Remove(w.Value)) barRight++;
            if (oneVoice) pool.Clear();
            var timedPool = got.ToList();
            foreach (var w in want.Where(w => w.At is not null))
            {
                timedOf++;
                var hit = timedPool.FindIndex(g => g.Value == w.Value && g.At is { } at && Math.Abs(at - w.At!.Value) < Slack);
                if (hit < 0) continue;
                timed++;
                timedPool.RemoveAt(hit);
            }
            expected += want.Count;
            right += barRight;
            extra += pool.Count;
            if ((barRight < want.Count || pool.Count > 0) && !flagged.Contains(number)) misses++;
            if (log is not null && (barRight < want.Count || pool.Count > 0))
                log.Add($"  bar {number}{(flagged.Contains(number) ? " (flagged)" : "")}: key {Show(want, pitched)}; read {Show(got, pitched)}");
        }
        return new SheetKeyScore(expected, right, timed, timedOf, extra, scored, misses);
    }

    private static string Show(List<(double? At, int Value)> notes, bool pitched)
        => string.Join(" ", notes.Select(n => FormattableString.Invariant($"{(n.At is { } at ? at.ToString("0.##", CultureInfo.InvariantCulture) : "?")}:")
            + (pitched ? n.Value.ToString(CultureInfo.InvariantCulture) : $"s{n.Value / 100}f{n.Value % 100}")));

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The key's notes in one bar with their start (quarters from the bar line, per voice; null after an event with no duration).</summary>
    private static List<(double? At, int Value)> Wanted(JsonElement bar, bool pitched, int shift)
    {
        var list = new List<(double? At, int Value)>();
        var clocks = new Dictionary<int, double?>();
        foreach (var e in bar.GetProperty("events").EnumerateArray())
        {
            var voice = e.TryGetProperty("voice", out var v) && v.TryGetInt32(out var vn) ? vn : 1;
            var at = clocks.TryGetValue(voice, out var clock) ? clock : 0;
            var length = Quarters(e.TryGetProperty("dur", out var dur) ? dur.ValueKind == JsonValueKind.Number ? dur.GetRawText() : Text(e, "dur") : null);
            clocks[voice] = at is { } a && length is { } l ? a + l : null;
            if (e.TryGetProperty("rest", out var rest) && rest.ValueKind == JsonValueKind.True) continue;
            if (!e.TryGetProperty("notes", out var notes)) continue;
            foreach (var note in notes.EnumerateArray())
                if (Value(note, pitched, shift) is { } value) list.Add((at, value));
        }
        return list;
    }

    /// <summary>A key note as a number: the sounding pitch, or string * 100 + fret (string 1 = the highest).</summary>
    private static int? Value(JsonElement note, bool pitched, int shift)
    {
        var written = note.ValueKind == JsonValueKind.String ? note.GetString() : note.ValueKind == JsonValueKind.Object ? Text(note, "pitch") : null;
        if (pitched) return written is { } name && Midi(name) is { } midi ? midi + shift : null;
        if (note.ValueKind != JsonValueKind.Object) return null;
        if (!note.TryGetProperty("string", out var s) || !s.TryGetInt32(out var line)) return null;
        if (note.TryGetProperty("fret", out var f) && f.TryGetInt32(out var fret)) return line * 100 + fret;
        if (Text(note, "letter") is { Length: 1 } letter)
        {
            // French lute letters: a = open, b = 1, ... with no j.
            var at = "abcdefghiklmnop".IndexOf(char.ToLowerInvariant(letter[0]), StringComparison.Ordinal);
            return at < 0 ? null : line * 100 + at;
        }
        return null;
    }

    /// <summary>A written note name ("C5", "F#4", "Bb3") as MIDI (C4 = 60); null when it does not parse.</summary>
    private static int? Midi(string name)
    {
        var steps = "C D EF G A B";
        if (name.Length < 2) return null;
        var step = steps.IndexOf(char.ToUpperInvariant(name[0]), StringComparison.Ordinal);
        if (step < 0) return null;
        var i = 1;
        for (; i < name.Length && name[i] is '#' or 'b'; i++) step += name[i] == '#' ? 1 : -1;
        return int.TryParse(name[i..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var octave) ? 12 * (octave + 1) + step : null;
    }

    /// <summary>A key duration ("4", "8.", "16t", "4..") in quarters; null when there is none.</summary>
    private static double? Quarters(string? dur)
    {
        if (string.IsNullOrEmpty(dur)) return null;
        var body = dur.TrimEnd('.', 't');
        if (!int.TryParse(body, NumberStyles.Integer, CultureInfo.InvariantCulture, out var den) || den <= 0) return null;
        var length = 4.0 / den;
        var dots = dur.Count(c => c == '.');
        var total = length;
        for (var d = 1; d <= dots; d++) total += length / Math.Pow(2, d);
        return dur.EndsWith('t') ? total * 2 / 3 : total;
    }

    /// <summary>The imported notes of one bar with their start in quarters (a cell's index is its sixteenth unless it carries an exact
    /// position; grace notes left out).</summary>
    private static List<(double? At, int Value)> Got(TrackModel track, MeasureModel measure, bool pitched)
    {
        var list = new List<(double? At, int Value)>();
        for (var i = 0; i < measure.Cells.Count; i++)
        {
            var cell = measure.Cells[i];
            if (cell.IsGrace) continue;
            var at = (cell.RhythmicPosition ?? i) / 4;
            foreach (var note in cell.Notes.Where(n => !n.IsGraceNote))
                list.Add((at, pitched ? track.PitchOf(note.StringIndex, note.Fret) : (note.StringIndex + 1) * 100 + note.Fret));
        }
        return list;
    }
}
