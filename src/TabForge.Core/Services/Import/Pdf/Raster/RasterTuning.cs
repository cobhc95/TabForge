using System.Text.RegularExpressions;
using TabForge.Services.Instruments;

namespace TabForge.Services.Import;

/// <summary>A tuning read from a page picture: the open strings high to low (null when only the name was read), the printed name, and
/// whether the name and the string notes agree (or the notes carry their octaves, which needs no check).</summary>
internal sealed record RasterTuningLabel(int[]? HighToLow, string? Name, bool Confirmed)
{
    /// <summary>The capo fret printed with the label ("Capo 2"), 0 when none was read.</summary>
    public int Capo { get; init; }
}

// Owns: turning label text into a tuning: TabForge's own label ("Tuning  D standard" over "D  G  C  F  A  D  low → high"), with the
//   name checked against the notes the way TuningLabel names them; the "1 = E4" legend (octaves given); and string letters printed left
//   of a tab staff. Octaves of bare letters come from a preset with those notes, else the nearest pitch to standard (as PdfHeader.Legend).
// Does not own: reading the text (RasterText) or which track a tuning belongs to (PdfSongBuilder).
// Tests: PdfRasterImportTests.
/// <summary>Reads tunings from text lines of a page picture.</summary>
internal static partial class RasterTuning
{
    /// <summary>The tuning label among the header lines of the first page, or null when there is none.</summary>
    public static RasterTuningLabel? FromHeader(List<RasterTextLine> lines)
    {
        var capo = lines.Select(l => Capo(l.Text)).FirstOrDefault(c => c > 0);
        return FromLines(lines) is { } label ? label with { Capo = capo } : capo > 0 ? new RasterTuningLabel(null, null, false) { Capo = capo } : null;
    }

    /// <summary>"Capo 2" (or "capo: 2") in a line of text, else 0.</summary>
    private static int Capo(string text)
    {
        var m = CapoPattern().Match(text);
        return m.Success && int.TryParse(m.Groups[1].Value, out var fret) && fret is > 0 and <= 24 ? fret : 0;
    }

    private static RasterTuningLabel? FromLines(List<RasterTextLine> lines)
    {
        if (Legend(lines) is { } legend) return new RasterTuningLabel(legend, null, true);
        for (var i = 0; i < lines.Count; i++)
        {
            var words = lines[i].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            string? name;
            if (Distance(words[0].ToLowerInvariant(), "tuning") <= 2)
            {
                // The name is the first stretch after the caption; a shift chip ("1 step down") follows after a wider gap or starts with a digit.
                var rest = lines[i].Text[(lines[i].Text.IndexOf(words[0], StringComparison.Ordinal) + words[0].Length)..];
                name = rest.Split("  ", StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().TrimStart(':').Trim()).FirstOrDefault(s => s.Length > 0);
            }
            else if (words.Length > 1 && Distance(words[1].TrimEnd(':').ToLowerInvariant(), "tuning") <= 2) name = words[0];   // "Standard Tuning: Capo 2"
            else continue;
            if (name is not null && CapoPattern().Match(name) is { Success: true } capo) name = capo.Index > 0 ? name[..capo.Index].Trim() : null;
            if (name is not null && Regex.Match(name, @"\s\d") is { Success: true } chip) name = name[..chip.Index];
            var below = lines.Where(l => l.Top > lines[i].Bottom && l.Top - lines[i].Bottom < 3 * lines[i].CapHeight).OrderBy(l => l.Top).FirstOrDefault();
            var notes = below is null ? new List<int>() : Notes(below.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (notes.Count < 4) return name is null ? null : new RasterTuningLabel(null, name, false);
            var pitches = Octaves(notes);
            return new RasterTuningLabel(pitches, name, name is not null && Distance(Squash(name), Squash(NameOf(pitches))) <= Math.Max(1, name.Length / 4));
        }
        // No caption read (grey text lost in a scan's grain): a line that starts with four to nine lone note letters is the string notes.
        foreach (var line in lines)
        {
            var words = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var notes = Notes(words.TakeWhile(w => w.Length <= 2));
            if (notes.Count is >= 4 and <= 9) return new RasterTuningLabel(Octaves(notes), null, false);
        }
        return null;
    }

    /// <summary>String letters printed left of a tab staff, one level with each line (top line = highest string), or null unless every line has one.</summary>
    public static int[]? FromStaffLetters(RasterPage page, RasterStaff tab, DigitClassifier text)
    {
        var sp = tab.Spacing;
        var lines = RasterText.Lines(page, text, (int)(tab.Left - 3 * sp), (int)(tab.Top - 0.6 * sp), (int)(tab.Left - 0.1 * sp), (int)(tab.Bottom + 0.6 * sp) + 1);
        var lowToHigh = new List<int>();
        foreach (var y in tab.Ys.Reverse())
        {
            var line = lines.FirstOrDefault(l => Math.Abs((l.Top + l.Bottom) / 2.0 - y) <= 0.4 * sp);
            var note = line is null ? new List<int>() : Notes(new[] { line.Text.Replace(" ", "", StringComparison.Ordinal) });
            if (note.Count != 1) return null;
            lowToHigh.Add(note[0]);
        }
        return Octaves(lowToHigh);
    }

    /// <summary>The pitch classes of the leading note-name words ("D", "C#", "Bb"), stopping at the first other word ("low").</summary>
    private static List<int> Notes(IEnumerable<string> words)
    {
        var classes = new List<int>();
        foreach (var word in words)
        {
            var m = NotePattern().Match(word);
            if (!m.Success) break;
            var pc = "C D EF G A B".IndexOf(m.Groups[1].Value[0], StringComparison.Ordinal);
            classes.Add((pc + (m.Groups[2].Value == "#" ? 1 : m.Groups[2].Value == "b" ? -1 : 0) + 12) % 12);
        }
        return classes;
    }

    /// <summary>"1 = E4" pairs (string number, note, octave; spaces dropped) for strings 1 to n with no gap, at least four: exact pitches, string 1 first.</summary>
    private static int[]? Legend(List<RasterTextLine> lines)
    {
        var found = new SortedDictionary<int, int>();
        foreach (var line in lines)
            foreach (Match m in LegendPattern().Matches(line.Text.Replace(" ", "", StringComparison.Ordinal)))
            {
                var pc = Notes(new[] { m.Groups[2].Value });
                if (pc.Count == 1) found.TryAdd(m.Groups[1].Value[0] - '0', (m.Groups[3].Value[0] - '0' + 1) * 12 + pc[0]);
            }
        return found.Count >= 4 && found.Keys.Max() == found.Count ? found.Values.ToArray() : null;
    }

    /// <summary>Open strings (high to low) for pitch classes low to high: a preset with exactly those notes, else the nearest pitch to standard.</summary>
    internal static int[] Octaves(List<int> lowToHigh)
    {
        var n = lowToHigh.Count;
        var highToLow = lowToHigh.AsEnumerable().Reverse().ToArray();
        var preset = TuningPresets.For(n, n <= 5).FirstOrDefault(p => p.HighToLow.Length == n && p.HighToLow.Select(v => v % 12).SequenceEqual(highToLow));
        if (preset is not null) return preset.HighToLow.ToArray();
        var standard = PdfHeader.StandardTuning(n);
        return highToLow.Select((pc, i) =>
        {
            var near = standard[Math.Min(i, standard.Length - 1)];
            var up = ((pc - near) % 12 + 12) % 12;
            return up < 6 ? near + up : near + up - 12;   // a tritone goes down
        }).ToArray();
    }

    /// <summary>The name TabForge's label prints for a tuning (the same rule as Presenters.TuningLabel): the preset's short name, else "Custom".</summary>
    internal static string NameOf(int[] highToLow)
    {
        var bass = highToLow.Length <= 5 && highToLow[^1] < 35;
        var match = TuningPresets.For(highToLow.Length, bass).FirstOrDefault(p => p.HighToLow.SequenceEqual(highToLow))
                    ?? TuningPresets.Catalog.Select(e => e.Preset).FirstOrDefault(p => p.HighToLow.SequenceEqual(highToLow));
        if (match is null) return "Custom";
        var cut = match.Name.IndexOf(" (", StringComparison.Ordinal);
        var name = cut > 0 ? match.Name[..cut] : match.Name;
        return name.StartsWith("Standard ", StringComparison.Ordinal) && name.Length > 9 && name.IndexOf(' ', 9) < 0 ? name[9..] + " standard" : name;
    }

    /// <summary>The preset of <paramref name="strings"/> strings whose printed name is close to <paramref name="name"/>, or null.</summary>
    internal static int[]? ByName(string name, int strings)
    {
        var squashed = Squash(name);
        return TuningPresets.For(strings, strings <= 5).Where(p => p.HighToLow.Length == strings)
            .Select(p => (Preset: p, Distance: Distance(squashed, Squash(NameOf(p.HighToLow)))))
            .Where(p => p.Distance <= Math.Max(1, squashed.Length / 4)).OrderBy(p => p.Distance).Select(p => p.Preset.HighToLow.ToArray()).FirstOrDefault();
    }

    private static string Squash(string text) => new(text.Where(c => !char.IsWhiteSpace(c)).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Edit distance (insert, delete, replace), for names read glyph by glyph.</summary>
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var keep = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = keep;
            }
        }
        return row[b.Length];
    }

    [GeneratedRegex(@"(?i)\bcap[o0]\s*:?\s*(\d{1,2})\b")]
    private static partial Regex CapoPattern();

    [GeneratedRegex("^([A-G])([#b]?)$")]
    private static partial Regex NotePattern();

    // The = may be missing: its bars are thinner than the smallest glyph the text reader keeps.
    [GeneratedRegex("([1-9])=?([A-G][#b]?)([0-8])")]
    private static partial Regex LegendPattern();
}
