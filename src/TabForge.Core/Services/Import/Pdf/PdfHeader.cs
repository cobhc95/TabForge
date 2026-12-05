using System.Text.RegularExpressions;

namespace TabForge.Services.Import;

// Owns: the text a Guitar Pro tab PDF carries around the staves: title, tuning legend ("1 = D" beside circled string numbers) or
//   "Tune down" text, tempo ("= 116"), section names above the staves, printed bar numbers and P.M. spans.
// Does not own: staves, frets or rhythm (PdfTabLayout, PdfRhythm).
// Tests: PdfImportTests.
/// <summary>Reads the header and annotation text of the pages; positions are scaled by the staff spacing like the rest of the reader.</summary>
internal static partial class PdfHeader
{
    /// <summary>The largest text on the first page (symbol-font glyphs such as the tuning legend's circles are not text).</summary>
    public static string? Title(PdfPage first, PdfPageSet set) =>
        first.Texts.Where(t => t.Font >= 0 && !set.Fonts[t.Font].IsMusic && t.Text.Trim().Length > 0).OrderByDescending(t => t.Size).Select(t => t.Text.Trim()).FirstOrDefault();

    /// <summary>The tuning legend: circled string numbers (symbol-font n = 1 ... u = 8, at least three tab spacings tall) and the "= X" label
    /// right of each. Returns open-string pitches top string first, or null when there is no complete legend.</summary>
    public static int[]? Legend(PdfPage page, PdfPageSet set, double tabSpacing)
    {
        var names = new SortedDictionary<int, string>();
        foreach (var g in page.Glyphs)
        {
            if (g.Font < 0 || !set.Fonts[g.Font].IsMusic || g.Code is < 'n' or > 'u' || g.Size < 3 * tabSpacing) continue;
            var label = page.Texts.FirstOrDefault(t => t.Font >= 0 && !set.Fonts[t.Font].IsMusic && t.Text.TrimStart().StartsWith('=')
                && t.X >= g.X + 0.15 * g.Size && t.X <= g.X + 0.6 * g.Size && t.Y >= g.Y - 0.1 * g.Size && t.Y <= g.Y + 0.25 * g.Size);
            if (label is not null) names.TryAdd(g.Code - 'n' + 1, label.Text.Trim().TrimStart('=').Trim());
        }
        if (names.Count < 4 || names.Keys.Max() != names.Count) return null;
        var standard = StandardTuning(names.Count);
        var pitches = new int[names.Count];
        foreach (var (stringNumber, name) in names)
        {
            var pc = PitchClass(name);
            if (pc < 0) return null;
            var near = standard[stringNumber - 1];
            var up = ((pc - near) % 12 + 12) % 12;
            pitches[stringNumber - 1] = up < 6 ? near + up : near + up - 12;   // the nearest pitch to standard; a tritone goes down
        }
        return pitches;
    }

    /// <summary>"Tune down 1/2 step", "Tune down 1 step", "Tune down 1 1/2 steps", "Tune down 2 steps": the semitones, or 0.</summary>
    public static int TuneDown(PdfPage page)
    {
        foreach (var t in page.Texts)
        {
            var m = TuneDownPattern().Match(t.Text);
            if (!m.Success) continue;
            var whole = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
            return Math.Clamp(whole * 2 + (m.Groups[2].Success ? 1 : 0), 0, 12);
        }
        return 0;
    }

    [GeneratedRegex(@"Tune\s+down\s+(?:(\d+)\s*)?(1/2|½)?\s*steps?", RegexOptions.IgnoreCase)]
    private static partial Regex TuneDownPattern();

    [GeneratedRegex(@"^\s*=\s*(\d{2,3})\s*$")]
    private static partial Regex TempoPattern();

    /// <summary>Open-string pitches, top string first, of standard tuning for a string count (4 and 5 strings: bass).</summary>
    public static int[] StandardTuning(int strings) => strings switch
    {
        4 => new[] { 43, 38, 33, 28 },
        5 => new[] { 43, 38, 33, 28, 23 },
        _ => new[] { 64, 59, 55, 50, 45, 40, 35, 30 }.Take(Math.Clamp(strings, 1, 8)).ToArray(),
    };

    private static int PitchClass(string name)
    {
        if (name.Length == 0) return -1;
        var letter = char.ToUpperInvariant(name[0]) switch { 'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, 'B' => 11, _ => -1 };
        if (letter < 0) return -1;
        var accidental = name.Length > 1 ? name[1] : ' ';
        return (letter + (accidental is '#' or '♯' ? 1 : accidental is 'b' or '♭' ? -1 : 0) + 12) % 12;
    }

    /// <summary>"= N" tempo marks above a system (within ten notation spacings of its top staff) as (x, bpm); within 20..400 only.</summary>
    public static List<(double X, int Bpm)> Tempos(PdfPage page, PdfSystem system, double above)
    {
        var top = system.TopStaff.Top;
        return page.Texts.Where(t => t.Y > top && t.Y <= top + above).Select(t => (t.X, Match: TempoPattern().Match(t.Text)))
            .Where(t => t.Match.Success).Select(t => (t.X, Bpm: int.Parse(t.Match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)))
            .Where(t => t.Bpm is >= 20 and <= 400).OrderBy(t => t.X).ToList();
    }

    /// <summary>Section names: bold text 2.5 to 5 notation spacings above the top staff, starting at a bar line (within 1.5 spacings after it).</summary>
    public static List<(int Bar, string Name)> Sections(PdfPage page, PdfPageSet set, PdfSystem system)
    {
        var staff = system.TopStaff;
        var s = system.Units[0].Notation?.Spacing ?? staff.Spacing * PdfTabLayout.ProbeNotationSpacing / PdfTabLayout.ProbeTabSpacing;
        var found = new List<(int, string)>();
        foreach (var t in page.Texts)
        {
            if (t.Font < 0 || !set.Fonts[t.Font].IsBold || t.Y < staff.Top + 2.5 * s || t.Y > staff.Top + 5 * s) continue;
            var name = t.Text.Trim();
            if (name.Length == 0 || name.StartsWith('=')) continue;
            var bar = system.BarXs.FindIndex(x => t.X >= x - 0.5 * s && t.X <= x + 1.5 * s + 1.5);
            if (bar >= 0 && bar < system.BarXs.Count - 1) found.Add((bar, name.Length > 256 ? name[..256] : name));
        }
        return found;
    }

    /// <summary>The bar number printed at the start of a system (small digits just above its top staff, at its left edge), or null.</summary>
    public static int? PrintedBarNumber(PdfPage page, PdfSystem system)
    {
        var staff = system.TopStaff;
        foreach (var t in page.Texts)
            if (t.Y >= staff.Top && t.Y <= staff.Top + 2 * staff.Spacing && t.X >= system.Left - 1 && t.X <= system.Left + 3 * staff.Spacing
                && int.TryParse(t.Text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
                return number;
        return null;
    }

    /// <summary>Palm-mute spans over a tab staff: "P.M." text about 1.6 spacings above its top line, carried on by the short dashes after it.
    /// "P.M." without dashes (Guitar Pro's mark for a single beat, 74 of 175 marks in the probed file) covers the beat under it and comes back
    /// with <c>Single</c> set.</summary>
    public static List<(double From, double To, bool Single)> PalmMutes(PdfPage page, PdfStaff tab)
    {
        var sp = tab.Spacing;
        var spans = new List<(double, double, bool)>();
        var dashes = page.Lines.Where(l => l.IsHorizontal && l.MaxX - l.MinX < sp && l.Y1 >= tab.Top + 1.6 * sp && l.Y1 <= tab.Top + 2.4 * sp).OrderBy(l => l.MinX).ToList();
        foreach (var t in page.Texts)
        {
            if (!t.Text.TrimStart().StartsWith("P.M", StringComparison.Ordinal) || t.Y < tab.Top + sp || t.Y > tab.Top + 2.5 * sp || t.X < tab.Left || t.X > tab.Right) continue;
            var end = t.X + 1.5 * sp;
            var dashed = false;
            foreach (var d in dashes)
            {
                if (d.MinX < t.X) continue;
                if (d.MinX > end + 1.2 * sp) break;
                end = Math.Max(end, d.MaxX);
                dashed = true;
            }
            spans.Add((t.X - 0.2 * sp, end + 0.2 * sp, !dashed));
        }
        return spans;
    }
}
