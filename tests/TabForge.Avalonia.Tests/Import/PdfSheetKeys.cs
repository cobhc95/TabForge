using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using TabForge.Models;
using TabForge.Services.Import;

namespace TabForge.Avalonia.Tests;

// Owns: scoring one imported sample sheet against its answer key (keys/<file>.json beside the sheets folder, or the folder
//   TABFORGE_SHEET_KEYS names). The key's bars are matched to the track and the run of song bars that fit it best: every track, starting at
//   the first song bar of the key's page (and system, when the key names one; the import's review items give each flagged bar its page)
//   or up to four bars later (a title read as a staff, a split pickup), taken only when it gets at least two notes and a tenth of the key
//   more than the key's own track (its "track" field, else the first) from that first bar (in time when the key has durations). Any such choice is stated in the log and the
//   report, so it cannot hide a misreading. A key of unbarred music ("unbarred": true, one group of its first events) is compared with
//   the song's bars from the start bar on, as many as hold the key's number of notes. A note is right when the bar holds it: the fret on its
//   string for tab and letter tab (string 1 = the highest, or the printed top line where the key says so; letters a = 0 with no j), the
//   pitch the import gave for notation, compared with the written note moved as the import moves it (a treble staff an octave down, a bass
//   staff as written or an octave down; a piano track as written, a key of one of its staves against that staff's voice where both sound;
//   other octaves only when the import says it moved the part). It is right in time when it also starts
//   where the key's durations put it (per voice; tuplets and dots exact). A tied continuation (key "tie": "stop", an imported tied note)
//   is not a new note and is left out on both sides. A bar with a wrong, missing or extra note that the import did not flag is an
//   unflagged miss; the log lists every bar with a miss or a note out of time. Bars the key marks unreadable are left out; a key with no readable bar scores nothing (shown as such, never 100%);
//   a refused import scores 0 of the key's notes; a key of kind "none" (no music) is right when the import reads no notes.
// Does not own: importing the sheet or the report table (PdfSheetSampleTests) or writing the keys (keys/README.md, written by hand).
// Tests: PdfSheetSampleTests (this is its helper).
internal sealed record SheetKeyScore(int Expected, int Right, int Timed, int TimedOf, int Extra, int Bars, int UnflaggedMissBars)
{
    /// <summary>The key says the sheet holds no music (kind "none"): right when nothing is read.</summary>
    public bool NoMusic { get; init; }

    /// <summary>The sheet facts the key states (tempo, repeats, track count, time changes) beside what the import made of them, or "".</summary>
    public string Facts { get; init; } = "";

    /// <summary>The track, start bar and octave the key was matched at, when not the key's own track from the page's first bar.</summary>
    public string Choice { get; init; } = "";

    /// <summary>The key has bars but no note in a readable bar: nothing to score.</summary>
    public bool Empty => !NoMusic && Expected == 0;

    public double Accuracy => Expected == 0 ? 0 : (double)Right / Expected;

    public double TimedAccuracy => TimedOf == 0 ? 0 : (double)Timed / TimedOf;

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
    private const int StartWindow = 4;

    /// <summary>The keys folder: TABFORGE_SHEET_KEYS, else "keys" beside the sheets folder (null when there is none).</summary>
    public static string? Folder(string sheets)
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } named) return Directory.Exists(named) ? named : null;
        var parent = Path.GetDirectoryName(Path.GetFullPath(sheets).TrimEnd(Path.DirectorySeparatorChar));
        var folder = parent is null ? null : Path.Combine(parent, "keys");
        return folder is not null && Directory.Exists(folder) ? folder : null;
    }

    private sealed record Match(SheetKeyScore Score, int Track, int Start, int Shift);

    /// <summary>The key of <paramref name="file"/> scored against <paramref name="song"/> (null when the folder has no key for it or the key
    /// holds no bars). <paramref name="review"/> is the import's review list (null for a refused import: every bar counts as told); a bar with
    /// a miss is described in <paramref name="log"/> when one is given.</summary>
    public static SheetKeyScore? Score(string? folder, string file, SongProject? song, IReadOnlyList<PdfReviewItem>? review, List<string>? log = null)
    {
        var path = folder is null ? null : Path.Combine(folder, file + ".json");
        if (path is null || !File.Exists(path)) return null;
        using var key = JsonDocument.Parse(File.ReadAllText(path));
        var root = key.RootElement;
        // A sheet no one could key yet (README: "NEEDS MANUAL KEY") is left out; a sheet with no music is right when nothing is read.
        if ((Text(root, "notes") ?? "").Contains("NEEDS MANUAL KEY", StringComparison.OrdinalIgnoreCase)) return null;
        var tracks = song?.Tracks.Where(t => !t.IsAudio).ToList() ?? new List<TrackModel>();
        if (Text(root, "kind") == "none")
        {
            var read = tracks.Sum(t => t.Measures.Sum(m => m.Cells.Concat(m.Voice2Cells).Sum(c => c.Notes.Count)));
            log?.Add($"  no music in the key; {read} notes read");
            return new SheetKeyScore(0, 0, 0, 0, read, 1, read > 0 ? 1 : 0) { NoMusic = true };
        }
        if (!root.TryGetProperty("bars", out var bars) || bars.ValueKind != JsonValueKind.Array || bars.GetArrayLength() == 0) return null;
        var clef = Text(root, "clef") ?? "";
        var pitched = Text(root, "kind") == "notation";
        // A key of one voice of two ("upper voice only") does not hold the other voice's notes, so notes read beyond it are not counted.
        var oneVoice = (Text(root, "staff") ?? "").Contains("voice only", StringComparison.OrdinalIgnoreCase);
        // Unbarred music ("unbarred": true) is keyed as one group of its first events; the import may cut it into bars of its own.
        var unbarred = root.TryGetProperty("unbarred", out var u) && u.ValueKind == JsonValueKind.True;
        var page = Number(root, "page") ?? 1;
        var system = Number(root, "system") ?? 1;
        var first = FirstBar(review, page, system);
        // The staff of the system the key holds (1 = the top one): the import gives each staff its own track.
        var keyTrack = Math.Max(0, (Number(root, "track") ?? 1) - 1);
        // Per track and start bar, the octave the import's notes fit best (the reader's own, or one the import says it moved the part by).
        // A piano track (a grand staff read as one instrument) holds its notes as written; a key of one of its staves is compared with that
        // staff's voice (the upper staff the first) in bars where both staves sound.
        bool Piano(int t) => t < tracks.Count && tracks[t].Kind == TrackKind.Keys && !clef.StartsWith("grand", StringComparison.OrdinalIgnoreCase);
        var lowerStaff = (Text(root, "staff") ?? "").Contains("lower staff", StringComparison.OrdinalIgnoreCase);
        (bool, bool, int?) Form(int t) => (oneVoice, unbarred, Piano(t) ? (lowerStaff ? 1 : 0) : null);
        int Nominal(int t) => Shifts(pitched, clef, false, Piano(t))[0];
        var timedKey = KeyHasDurations(bars);
        int Metric(SheetKeyScore s) => timedKey ? s.Timed : s.Right;
        var candidates = new List<Match>();
        for (var t = 0; t < Math.Max(1, tracks.Count); t++)
        {
            var track = t < tracks.Count ? tracks[t] : null;
            var flagged = review is null ? null : review.Where(r => r.Bar > 0 && (r.Track == 0 || r.Track == t + 1)).Select(r => r.Bar).ToHashSet();
            var moved = review?.Any(r => r.Bar == 0 && r.Track == t + 1 && r.Reason == PdfPitchedTrack.OctaveMoved) == true;
            var last = track is null ? first : Math.Max(first, Math.Min(first + StartWindow, track.Measures.Count));
            for (var start = first; start <= last; start++)
                candidates.Add(Shifts(pitched, clef, moved, Piano(t)).Select(shift => new Match(Score(bars, track, start, pitched, shift, Form(t), flagged, null), t, start, shift))
                    .OrderByDescending(c => Metric(c.Score)).ThenByDescending(c => c.Score.Right).ThenBy(c => c.Score.Extra)
                    .ThenBy(c => c.Shift == Nominal(t) ? 0 : 1).First());
        }
        // Another track or start bar is taken only when it gets clearly more of the key (in time when the key has durations) than the key's
        // track from the page's first bar: a chance match of a note or two in a crowded import does not move the key.
        var nominal = candidates.FirstOrDefault(c => c.Track == keyTrack && c.Start == first) ?? candidates[0];
        var margin = Math.Max(2, (int)Math.Ceiling(0.1 * nominal.Score.Expected));
        var other = candidates.Where(c => c != nominal).OrderByDescending(c => Metric(c.Score)).ThenByDescending(c => c.Score.Right).ThenBy(c => c.Score.Extra).FirstOrDefault();
        var best = other is not null && nominal.Score.Expected > 0 && Metric(other.Score) >= Metric(nominal.Score) + margin ? other : nominal;
        var choice = new List<string>();
        if (best.Track != nominal.Track) choice.Add($"track {best.Track + 1} of {tracks.Count}");
        if (best.Start != first) choice.Add($"key bars from song bar {best.Start} (page {page}{(system > 1 ? $" system {system}" : "")} starts at {first})");
        if (best.Shift != Nominal(best.Track)) choice.Add($"notes {best.Shift - Nominal(best.Track):+0;-0} semitones from the reader's octave (the import moved the part)");
        var text = string.Join(", ", choice);
        if (log is not null)
        {
            if (text.Length > 0) log.Add("  matched at " + text);
            var flaggedBest = review is null ? null : review.Where(r => r.Bar > 0 && (r.Track == 0 || r.Track == best.Track + 1)).Select(r => r.Bar).ToHashSet();
            Score(bars, best.Track < tracks.Count ? tracks[best.Track] : null, best.Start, pitched, best.Shift, Form(best.Track), flaggedBest, log);
        }
        return best.Score with { Choice = text, Facts = Facts(root, song, tracks, best.Start) };
    }

    /// <summary>The key's facts (tempo, repeats, tracks, time changes) each as key/import, e.g. "tempo 220/120, tracks 1/2"; "" when it states none.</summary>
    private static string Facts(JsonElement root, SongProject? song, List<TrackModel> tracks, int start)
    {
        var facts = new List<string>();
        var bars = tracks.Count == 0 ? new List<MeasureModel>() : tracks[0].Measures;
        if (Number(root, "tempo") is { } tempo) facts.Add($"tempo {tempo}/{(song is null ? "-" : song.Tempo.ToString(CultureInfo.InvariantCulture))}");
        if (root.TryGetProperty("repeats", out var repeats) && repeats.ValueKind == JsonValueKind.Array)
        {
            var read = new List<string>();
            int? open = null;
            for (var i = 0; i < bars.Count; i++)
            {
                if (bars[i].RepeatStart) open = i + 1;
                if (bars[i].RepeatEnd) { read.Add($"{open ?? 1}-{i + 1}"); open = null; }
            }
            var keyed = string.Join(" ", repeats.EnumerateArray().Select(r => $"{Number(r, "start")}-{Number(r, "end")}"));
            facts.Add($"repeats {keyed}/{(read.Count == 0 ? "none" : string.Join(" ", read))}");
        }
        if (Number(root, "tracks") is { } count) facts.Add($"tracks {count}/{tracks.Count}");
        if (song is not null && root.TryGetProperty("time_changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
        {
            // The key's bar n is song bar start + n - 1; a bar with no signature of its own has the song's.
            string Sig(int i) => i + start - 1 is var at && at >= 0 && at < bars.Count
                ? $"{bars[at].TimeSigNum ?? song.TimeSignatureNumerator}/{bars[at].TimeSigDenom ?? song.TimeSignatureDenominator}" : "-";
            var keyed = string.Join(" ", changes.EnumerateArray().Select(c => $"bar {Number(c, "bar")} {Text(c, "time")}"));
            var read = string.Join(" ", changes.EnumerateArray().Select(c => $"bar {Number(c, "bar")} {Sig((Number(c, "bar") ?? 1) - 1)}"));
            facts.Add($"time {Text(root, "time")} {keyed}/{Sig(0)} {read}");
        }
        return string.Join(", ", facts);
    }

    /// <summary>The octave moves to try for a notation key: the reader's own (treble an octave down; bass as written, or an octave down for a
    /// bass part; a piano's grand staff, or a staff of it read into a piano track, as written), and further octaves only when the import says
    /// it moved the part.</summary>
    private static int[] Shifts(bool pitched, string clef, bool moved, bool piano = false)
    {
        if (!pitched) return new[] { 0 };
        var bass = clef.StartsWith("bass", StringComparison.OrdinalIgnoreCase);
        var own = piano || clef.StartsWith("grand", StringComparison.OrdinalIgnoreCase) ? new[] { 0 } : bass ? new[] { 0, -12 } : new[] { -12 };
        return moved ? own.Concat(own.SelectMany(s => new[] { s + 12, s - 12, s + 24, s - 24 })).Distinct().ToArray() : own;
    }

    /// <summary>Whether most of the key's events carry a duration (an unbarred or rhythm-less key is matched on notes alone).</summary>
    private static bool KeyHasDurations(JsonElement bars)
    {
        var events = bars.EnumerateArray().Where(b => b.TryGetProperty("events", out _)).SelectMany(b => b.GetProperty("events").EnumerateArray()).ToList();
        return events.Count(e => e.TryGetProperty("dur", out var d) && d.ValueKind != JsonValueKind.Null) * 2 > events.Count;
    }

    /// <summary>The first song bar (1-based) of the key's page and system: one past the last flagged bar read before it, else 1.</summary>
    private static int FirstBar(IReadOnlyList<PdfReviewItem>? review, int page, int system)
    {
        if (review is null || (page == 1 && system == 1)) return 1;
        var before = review.Where(r => r.Bar > 0 && (r.Page < page || (r.Page == page && r.System < system))).Select(r => r.Bar).DefaultIfEmpty(0).Max();
        return before + 1;
    }

    private static SheetKeyScore Score(JsonElement bars, TrackModel? track, int start, bool pitched, int shift, (bool OneVoice, bool Unbarred, int? Staff) form,
        IReadOnlySet<int>? flagged, List<string>? log)
    {
        var oneVoice = form.OneVoice;
        int expected = 0, right = 0, timed = 0, timedOf = 0, extra = 0, misses = 0, count = 0, scored = 0;
        if (log is not null && pitched) log.Add($"  (key pitches compared {shift:+0;-0} semitones from the written note)");
        foreach (var bar in bars.EnumerateArray())
        {
            // The key's bars in order against the song's from the start bar (a key numbers a pickup bar 0; the import makes it a bar).
            var number = start + count++;
            if (bar.TryGetProperty("unreadable", out var unreadable) && unreadable.ValueKind == JsonValueKind.True) continue;
            scored++;
            var want = Wanted(bar, pitched, shift);
            // An unbarred key's one bar is read on through the song's bars from the start bar until they hold as many notes as the key.
            var (got, through) = Read(track, number, form.Unbarred ? want.Count : 0, pitched, form.Staff);
            var pool = got.Select(g => g.Value).ToList();
            var barRight = 0;
            foreach (var w in want)
                if (pool.Remove(w.Value)) barRight++;
            if (oneVoice) pool.Clear();
            var timedPool = got.ToList();
            var barLate = false;
            foreach (var w in want.Where(w => w.At is not null))
            {
                timedOf++;
                var hit = timedPool.FindIndex(g => g.Value == w.Value && g.At is { } at && Math.Abs(at - w.At!.Value) < Slack);
                if (hit < 0) { barLate = true; continue; }
                timed++;
                timedPool.RemoveAt(hit);
            }
            expected += want.Count;
            right += barRight;
            extra += pool.Count;
            var told = flagged is null || flagged.Contains(number);
            if ((barRight < want.Count || pool.Count > 0) && !told) misses++;
            if (log is not null && (barRight < want.Count || pool.Count > 0 || barLate))
                log.Add($"  bar {number - start + 1} (song bar {number}{(through > number ? $"-{through}" : "")}{(told ? ", flagged" : "")}): key {Show(want, pitched)}; "
                    + $"read {Show(got, pitched)}");
        }
        return new SheetKeyScore(expected, right, timed, timedOf, extra, scored, misses);
    }

    private static string Show(List<(double? At, int Value)> notes, bool pitched)
        => string.Join(" ", notes.Select(n => FormattableString.Invariant($"{(n.At is { } at ? at.ToString("0.##", CultureInfo.InvariantCulture) : "?")}:")
            + (pitched ? n.Value.ToString(CultureInfo.InvariantCulture) : $"s{n.Value / 100}f{n.Value % 100}")));

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;

    /// <summary>The key's notes in one bar with their start (quarters from the bar line, per voice; null after an event with no duration).
    /// A tied continuation ("tie": "stop") moves the clock but is not a new note.</summary>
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
            if (Text(e, "tie") == "stop") continue;
            if (!e.TryGetProperty("notes", out var notes)) continue;
            foreach (var note in notes.EnumerateArray())
                if (Value(note, pitched, shift) is { } value) list.Add((at, value));
        }
        return list;
    }

    /// <summary>A key note as a number: the pitch, or string * 100 + fret (string 1 = the highest).</summary>
    private static int? Value(JsonElement note, bool pitched, int shift)
    {
        var written = note.ValueKind == JsonValueKind.String ? note.GetString() : note.ValueKind == JsonValueKind.Object ? Text(note, "pitch") : null;
        if (pitched) return written is { } name && Midi(name) is { } midi ? midi + shift : null;
        if (note.ValueKind != JsonValueKind.Object) return null;
        if (!note.TryGetProperty("string", out var s) || !s.TryGetInt32(out var line)) return null;
        if (note.TryGetProperty("fret", out var f) && f.TryGetInt32(out var fret)) return line * 100 + fret;
        if (Text(note, "letter") is { Length: 1 } letter)
        {
            // French and Spanish tablature letters: a = open, b = 1, ... with no j (i and j are one letter).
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

    /// <summary>The imported notes of song bar <paramref name="number"/>, joined with the bars after it (each one's start moved on by the bar
    /// before it, from its time signature) until they hold <paramref name="need"/> notes; returns the last song bar read.</summary>
    private static (List<(double? At, int Value)> Notes, int Through) Read(TrackModel? track, int number, int need, bool pitched, int? staff = null)
    {
        var list = new List<(double? At, int Value)>();
        if (track is null) return (list, number);
        int num = 4, den = 4;
        for (var i = 0; i < number - 1 && i < track.Measures.Count; i++)
            (num, den) = (track.Measures[i].TimeSigNum ?? num, track.Measures[i].TimeSigDenom ?? den);
        var offset = 0.0;
        var through = number;
        for (var n = number; n - 1 < track.Measures.Count; n++)
        {
            var measure = track.Measures[n - 1];
            (num, den) = (measure.TimeSigNum ?? num, measure.TimeSigDenom ?? den);
            list.AddRange(Got(track, measure, pitched, staff).Select(g => (g.At + offset, g.Value)));
            through = n;
            if (list.Count >= need) break;
            offset += 4.0 * num / den;
        }
        return (list, through);
    }

    /// <summary>The imported notes of one bar (both voices) with their start in quarters (a cell's index is its sixteenth unless it carries an
    /// exact position); grace notes and tied continuations left out. A notation key compares the pitch the import stored for the note. With
    /// <paramref name="staff"/> (a piano track) a bar whose two voices both hold notes gives that staff's voice only.</summary>
    private static List<(double? At, int Value)> Got(TrackModel track, MeasureModel measure, bool pitched, int? staff = null)
    {
        var list = new List<(double? At, int Value)>();
        var both = measure.Cells.Any(c => c.Notes.Count > 0) && measure.Voice2Cells.Any(c => c.Notes.Count > 0);
        foreach (var cells in staff is { } s && both ? new[] { s == 0 ? measure.Cells : measure.Voice2Cells } : new[] { measure.Cells, measure.Voice2Cells })
            for (var i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                if (cell.IsGrace) continue;
                var at = (cell.RhythmicPosition ?? i) / 4;
                foreach (var note in cell.Notes.Where(n => !n.IsGraceNote && !n.Tied))
                    list.Add((at, pitched ? note.MidiValue > 0 ? note.MidiValue : track.PitchOf(note.StringIndex, note.Fret) : (note.StringIndex + 1) * 100 + note.Fret));
            }
        return list;
    }
}
