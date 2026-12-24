using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace TabForge.Services.Import;

/// <summary>A line of text read on a page.</summary>
internal readonly record struct SheetText(double Y, double X, double Height, string Text);

// Owns: tempo, tuning, string count and capo from the lines of text the pages print, and the tuning the notes themselves show where notation
//   and tab stand together (a note's pitch less its fret is the open string).
// Does not own: reading the letters (SheetNets.Text).
// Tests: SheetReaderTests.
internal static class SheetHeader
{
    private const string Note = "[A-G](?:[#♯♭]|b(?![a-z]))?";
    private const RegexOptions AnyCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The usual open strings of 4 to 8 strings, high to low.</summary>
    public static int[] Standard(int strings) => strings switch
    {
        4 => [43, 38, 33, 28],
        5 => [43, 38, 33, 28, 23],
        7 => [64, 59, 55, 50, 45, 40, 35],
        8 => [64, 59, 55, 50, 45, 40, 35, 30],
        _ => [64, 59, 55, 50, 45, 40],
    };

    private static readonly FrozenDictionary<string, ImmutableArray<int>> Named = new Dictionary<string, ImmutableArray<int>>
    {
        ["standard tuning"] = [64, 59, 55, 50, 45, 40], ["dropped d tuning"] = [64, 59, 55, 50, 45, 38], ["dropped d tuning variant"] = [64, 57, 55, 50, 45, 38],
        ["double dropped d tuning"] = [62, 59, 55, 50, 45, 38], ["dropped e tuning"] = [64, 59, 55, 50, 45, 40], ["dropped c tuning"] = [62, 57, 53, 48, 43, 36],
        ["open c tuning"] = [64, 60, 55, 48, 43, 36], ["open cm tuning"] = [63, 60, 55, 48, 43, 36], ["open c6 tuning"] = [64, 57, 55, 48, 43, 36],
        ["open d tuning"] = [62, 57, 54, 50, 45, 38], ["open dm tuning"] = [62, 57, 53, 50, 45, 38], ["open d5 tuning"] = [62, 57, 50, 50, 45, 38],
        ["open d6 tuning"] = [62, 59, 54, 50, 45, 38], ["open dsus4 tuning"] = [62, 57, 55, 50, 45, 38], ["open e tuning"] = [64, 59, 56, 52, 47, 40],
        ["open em tuning"] = [64, 59, 55, 52, 47, 40], ["open g tuning"] = [62, 59, 55, 50, 43, 38], ["open a tuning"] = [64, 61, 57, 52, 45, 40],
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, int> Shifted = new Dictionary<string, int>
    {
        ["e standard"] = 0, ["half step down"] = -1, ["eb standard"] = -1, ["d standard"] = -2, ["c# standard"] = -3, ["c standard"] = -4, ["b standard"] = -5,
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, int> Dropped = new Dictionary<string, int>
    {
        ["drop d"] = 0, ["drop c#"] = -1, ["drop db"] = -1, ["drop c"] = -2, ["drop b"] = -3, ["drop a#"] = -4, ["drop bb"] = -4, ["drop a"] = -5,
    }.ToFrozenDictionary();

    private static int PitchClass(string name)
    {
        var c = "C.D.EF.G.A.B".IndexOf(char.ToUpperInvariant(name[0]));
        return (c + (name.Length < 2 ? 0 : name[1] is '#' or '♯' ? 1 : name[1] is 'b' or '♭' ? -1 : 0) + 12) % 12;
    }

    /// <summary>The pitch of class <paramref name="c"/> nearest to <paramref name="around"/>, the lower of two as near.</summary>
    private static int Near(int c, int around) =>
        Enumerable.Range(around - 8, 16).Where(p => (p + 120) % 12 == c).MinBy(p => Math.Abs(p - around + (p > around ? .1 : 0)));

    /// <summary>The notes of a line that spells out a tuning, low to high, or null.</summary>
    private static List<string>? Spelled(string text)
    {
        var body = Regex.Replace(Regex.Replace(text, @"^\W*(?:guitar\s*|bass\s*)?tun\w*\W*", "", AnyCase), @"\(.*?\)|low.*$", "").Trim();
        if (!Regex.IsMatch(Regex.Replace(body, @"[\s\-,.]+", ""), "^(?:[A-G][#b♯♭]?){4,8}$")) return null;
        return Regex.Matches(body, Note).Select(m => m.Value).ToList();
    }

    /// <summary>How many strings the text says, or null; <paramref name="counted"/> lines were seen in the tab, or none where there is no tab.</summary>
    public static int? Strings(IReadOnlyList<SheetText> lines, int? counted)
    {
        var said = lines.Any(l => l.Text.Contains("tuning", StringComparison.OrdinalIgnoreCase));
        foreach (var line in WholeRows(lines))
        {
            if (said && Spelled(line.Text) is { } spelled) return spelled.Count;
            if (Regex.Match(line.Text, @"\b([4-8])[ -]?string", AnyCase) is { Success: true } m) return m.Groups[1].Value[0] - '0';
        }
        var listed = lines.SelectMany(l => Regex.Matches(l.Text, @"([①-⑧])\s*=").Select(m => m.Groups[1].Value[0] - '①' + 1)).ToHashSet();
        // A table that names strings 1 to 6 or so with none left out, unless the tab has more; with one left out, only where there is no tab.
        var highest = lines.SelectMany(l => Regex.Matches(l.Text, "[①-⑧]").Select(m => m.Value[0] - '①' + 1)).DefaultIfEmpty(0).Max();
        if (listed.Count >= 4 && highest == listed.Count && !(counted > highest)) return highest;
        if (counted is { } seen) return seen == 5 && listed.Count >= 2 && listed.Max() == 6 ? 6 : seen;
        if (listed.Count >= 4 && highest >= 6) return highest;
        return lines.Any(l => Regex.IsMatch(l.Text, @"^\s*bass\b.*(tun|standard|drop)", AnyCase)) ? 4 : null;
    }

    /// <summary>The lines, and after them every row that was cut into pieces read as one ("Tempo:" and "140" say little apart).</summary>
    private static List<SheetText> WholeRows(IReadOnlyList<SheetText> lines)
    {
        var all = lines.ToList();
        for (var i = 0; i < lines.Count;)
        {
            var j = i + 1;
            while (j < lines.Count && Math.Abs(lines[j].Y - lines[i].Y) < .6 * Math.Max(lines[i].Height, lines[j].Height)) j++;
            if (j > i + 1) all.Add(lines[i] with { Text = string.Join(" ", lines.Skip(i).Take(j - i).OrderBy(l => l.X).Select(l => l.Text)) });
            i = j;
        }
        return all;
    }

    /// <summary>What the lines say; <c>Spelled</c>: the tuning was printed note by note in a row, or in words and in a table, which nothing else overrules.</summary>
    public static (int? Tempo, int[]? Tuning, int Capo, bool Spelled) Read(List<SheetText> lines, List<SheetText> firstPage, int strings)
    {
        int? tempo = null;
        int[]? tuning = null, printed = null;
        var capo = 0;
        var usual = Standard(strings);
        var single = new Dictionary<int, int>();
        foreach (var text in WholeRows(lines).Select(l => l.Text))
        {
            var low = text.ToLowerInvariant().Trim();
            var m = Regex.Match(text, @"[=≈]\s*([0-9]{2,3})\s*(?![0-9])");
            if (!m.Success) m = Regex.Match(low, @"(?:tempo|bpm)[^0-9]{0,3}([0-9]{2,3})");
            if (!m.Success) m = Regex.Match(low, @"([0-9]{2,3})\s*bpm");
            if (m.Success && tempo is null && Number(m) is >= 20 and <= 400 and var bpm) tempo = bpm;
            m = Regex.Match(low, @"capo[^0-9]{0,8}([0-9]{1,2})");
            if (m.Success && Number(m) <= 24) capo = Number(m);
            foreach (Match one in Regex.Matches(text, @"([①-⑧])\s*=?\s*([A-Ga-g][#b♯♭]?)")) single[one.Groups[1].Value[0] - '①'] = PitchClass(one.Groups[2].Value);
            if (printed is null && Spelled(text) is { } spelled && spelled.Count == strings)
                printed = usual.Select((u, i) => Near(PitchClass(spelled[^(i + 1)]), u)).ToArray();
            if (tuning is not null || single.Count > 0) continue;
            var name = Regex.Replace(low, @"^(guitar|bass|tuning:?)\s+", "");
            var down = Regex.Match(low, @"\S?un\S? ?\S?dow\S?\s*(1/2|½|1|2|3)");
            if (down.Success) tuning = Shift(usual, down.Groups[1].Value switch { "1" => -2, "2" => -4, "3" => -6, _ => -1 });
            else if (strings == 6 && Named.TryGetValue(name, out var known)) tuning = known.ToArray();
            else if (name == "standard tuning") tuning = usual;
            else if (Shifted.TryGetValue(name, out var shift) || Regex.Match(low, @"^.{0,10}\b([a-g][#b]? standard)\b") is { Success: true } near && Shifted.TryGetValue(near.Groups[1].Value, out shift)) tuning = Shift(usual, strings is 5 or 7 && name == "b standard" ? 0 : shift);
            else if (Dropped.TryGetValue(name, out shift)) { tuning = Shift(usual, shift); tuning[^1] -= 2; }
        }
        if (printed is not null) return (tempo, printed, capo, true);
        var table = Table(firstPage, strings);
        if (table.Count > single.Count || table.Count == single.Count && single.Count > 2) single = table;     // two entries say little by their places
        if (Usual(single, tuning, strings) is { } settled)
        {
            // Words and a table that say the same are as good as a tuning spelled out.
            if (settled == tuning && single.Count >= Math.Max(3, strings - 2)) return (tempo, tuning, capo, true);
            tuning = settled;
        }
        else if (single.Count >= Math.Max(3, strings - 2))
        {
            var around = tuning ?? usual;
            var read = around.Select((p, k) => single.TryGetValue(k, out var c) ? Near(c, p) : p).ToArray();
            // A string not read, or read as a note no neighbour allows, is as far from the usual one as most others are.
            var by = (int)Math.Round(SheetPlane.Median(single.Keys.Where(k => k < strings).Select(k => (double)(read[k] - around[k]))));
            tuning = read.Select((p, k) => single.ContainsKey(k) && (k > 0 && Between(k) || k + 1 < read.Length && Between(k + 1)) ? p : around[k] + by).ToArray();
            bool Between(int k) => read[k - 1] - read[k] is >= 2 and <= 7;
        }
        return (tempo, tuning, capo, false);
    }

    // A tuning people use that fits the strings read, when the table was not read whole or the words over it say the same; else null.
    private static int[]? Usual(Dictionary<int, int> single, int[]? said, int strings)
    {
        var read = single.Where(s => s.Key < strings).ToArray();
        if (read.Length < 2) return null;
        // A lost sharp or flat is a small matter, another note is not.
        bool Same(int[] tuning, bool lost) => read.All(s => ((tuning[s.Key] - s.Value) % 12 + 12) % 12 is var off && (off == 0 || lost && off is 1 or 11 && Natural(s.Value) && !Natural(tuning[s.Key])));
        if (said is not null && Same(said, lost: true)) return said;
        if (read.Length == strings) return null;
        var usual = Standard(strings);
        var ways = new List<(int[] Tuning, double Rare)>();
        for (var d = -7; d < 4; d++)
        {
            ways.Add((Shift(usual, d), Math.Abs(d)));
            var drop = Shift(usual, d);
            drop[^1] -= 2;
            ways.Add((drop, Math.Abs(d) + 5));
        }
        if (strings == 6) ways.AddRange(Named.Values.Select(v => (v.ToArray(), 20.0)));
        return ways.Where(w => Same(w.Tuning, lost: false)).OrderBy(w => w.Rare).Select(w => w.Tuning).FirstOrDefault()?.ToArray();
        static bool Natural(int pitch) => ((pitch % 12) + 12) % 12 is 0 or 2 or 4 or 5 or 7 or 9 or 11;
    }

    private static int Number(Match m) => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    private static int[] Shift(int[] tuning, int by) => tuning.Select(p => p + by).ToArray();

    // A printed tuning table: string number = note, in one or two columns. An entry's place says its string when its number was not read.
    private static Dictionary<int, int> Table(List<SheetText> lines, int strings)
    {
        var got = new List<(double Y, double X, double H, int? String, int Pitch)>();
        foreach (var line in lines)
            foreach (Match m in Regex.Matches(line.Text, "([①-⑧]?)[^=A-G]{0,4}=\\s*(" + Note + ")"))
                got.Add((line.Y, line.X + m.Index * line.Height * .55, line.Height, m.Groups[1].Length > 0 ? m.Groups[1].Value[0] - '①' : null, PitchClass(m.Groups[2].Value)));
        if (got.Count < 2) return new();
        var tall = SheetPlane.Median(got.Select(g => g.H));
        var columns = new List<List<(double Y, double X, double H, int? String, int Pitch)>>();
        foreach (var g in got.OrderBy(g => g.X))
            if (columns.Count > 0 && g.X - columns[^1][^1].X < 2.2 * tall) columns[^1].Add(g);
            else columns.Add([g]);
        if (columns.Count > 2) columns.RemoveRange(2, columns.Count - 2);
        var ys = columns.SelectMany(c => c).Select(g => g.Y).Order().ToArray();
        var gaps = ys.Zip(ys.Skip(1), (a, b) => b - a).Where(d => d > .6 * tall).ToArray();
        if (gaps.Length == 0) return new();
        var rows = columns.Count == 2 ? (strings + 1) / 2 : strings;
        var (most, best) = (-9.0, new Dictionary<int, int>());
        foreach (var (step, first) in new[] { gaps.Min(), gaps.Min() / 2 }.SelectMany(g => Enumerable.Range(0, rows).Select(f => (g, f))))    // every other row may not have been read
        {
            var at = new Dictionary<int, int>();
            var value = -.1 * first - (step < gaps.Min() ? .2 : 0);
            for (var c = 0; c < columns.Count; c++)
                foreach (var g in columns[c].OrderBy(g => g.Y))
                {
                    var row = first + (int)Math.Round((g.Y - ys[0]) / step);
                    var k = c * rows + row;
                    if (row >= rows || k >= strings) { value--; continue; }
                    at[k] = g.Pitch;
                    value += g.String is not { } said ? 0 : said == k ? 1 : -.5;
                }
            if (value > most) (most, best) = (value, at);
        }
        return best;
    }

    /// <summary>The tuning the notes show, helped by what the text says: <paramref name="open"/> counts the open pitches seen on each string.</summary>
    public static int[]? FromNotes(Dictionary<int, Dictionary<int, int>> open, int strings, int[]? text, int capo)
    {
        var usual = Standard(strings);
        var seen = new Dictionary<int, (int Pitch, int Many)>();
        foreach (var (k, pitches) in open)
        {
            var (pitch, many) = pitches.MaxBy(p => p.Value);
            var all = pitches.Values.Sum();
            if (k < strings && all >= 2 && many >= .55 * all) seen[k] = (pitch - capo, many);
        }
        if (seen.Count == 0) return text;
        // Some programs print the notes where they sound, others an octave above.
        var off = 12 * (int)Math.Floor(SheetPlane.Median(seen.Select(s => (double)(s.Value.Pitch - (text ?? usual)[s.Key]))) / 12 + .5);
        seen = seen.ToDictionary(s => s.Key, s => (s.Value.Pitch - off, s.Value.Many));
        if (text is not null && seen.Count(s => text[s.Key] == s.Value.Pitch) >= .6 * seen.Count) return text;
        // Every string off by the same step: the clef was misread, not the tuning.
        if (text is not null && seen.Count > 1 && seen.GroupBy(s => s.Value.Pitch - text[s.Key]).Max(g => g.Count()) >= .6 * seen.Count) return text;
        var ways = new List<(int[] Tuning, double Bonus)>();                        // plain tunings before rare ones, small shifts before large ones
        if (text is not null) ways.Add((text, .3));
        for (var d = -12; d < 6; d++)
        {
            ways.Add((Shift(usual, d), -.01 * Math.Abs(d)));
            var drop = Shift(usual, d);
            drop[^1] -= 2;
            ways.Add((drop, -.01 * Math.Abs(d) - .005));
        }
        if (strings == 6) ways.AddRange(Named.Values.Select(v => (v.ToArray(), -.2)));
        var best = ways.MaxBy(w => w.Bonus + seen.Sum(s => w.Tuning[s.Key] == s.Value.Pitch ? Math.Sqrt(s.Value.Many) : 0)).Tuning;
        return best.Select((p, k) => seen.TryGetValue(k, out var s) && s.Many >= 3 ? s.Pitch : p).ToArray();
    }
}
