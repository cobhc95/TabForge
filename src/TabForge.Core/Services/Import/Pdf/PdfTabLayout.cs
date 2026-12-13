namespace TabForge.Services.Import;

/// <summary>A staff: its horizontal extent and its line heights, top line first.</summary>
internal sealed record PdfStaff(double Left, double Right, double[] Ys, bool IsTab)
{
    /// <summary>A notation staff whose heads were read as pitches (a notation-only page picture): it gives a track of its own.</summary>
    public bool Pitched { get; init; }

    public bool SmallPiano { get; init; }

    /// <summary>A brace joins this staff to the next one down: the two are one instrument's grand staff (PdfGrandStaff).</summary>
    public bool BracedBelow { get; init; }

    public double Spacing => (Ys[0] - Ys[^1]) / (Ys.Length - 1);
    public double Top => Ys[0];
    public double Bottom => Ys[^1];
}

/// <summary>A tab staff and the notation staff paired directly above it (null when there is none): one track's part of a system.</summary>
internal sealed record PdfUnit(PdfStaff Tab, PdfStaff? Notation)
{
    /// <summary>The lower staff of a grand staff whose upper staff is <see cref="Tab"/> (a piano's two hands, read into one track), or null.</summary>
    public PdfStaff? Lower { get; init; }
}

/// <summary>One system: its page and place on the page (both 1-based), its tracks' staves top to bottom and its bar-line x positions.</summary>
internal sealed record PdfSystem(int Page, int Number, List<PdfUnit> Units, List<double> BarXs, int NotationOnlyStaves)
{
    public PdfStaff TopStaff => Units[0].Notation ?? Units[0].Tab;
    public double Left => Units[0].Tab.Left;
}

/// <summary>A fret number read from the tab staff: string (0 = top line), fret, whether its glyph is not read for certain (an inferred code,
/// an unsure picture glyph), and a dead (X) or ghost (bracketed) note. A note read from a notation staff with no tab has its MIDI
/// <paramref name="Pitch"/> instead (its string is only its place in the chord; the fingering engine chooses string and fret) and may be tied in.</summary>
internal readonly record struct PdfFret(double X, int String, int Fret, bool Unconfirmed, bool Dead = false, bool Ghost = false, int Pitch = 0, bool TiedIn = false,
    bool HopoFrom = false, bool HopoTo = false, int SlideTo = -1, bool SlideLegato = false, bool Bend = false, int Marks = 0);

// Owns: finding staves (equally spaced long horizontal strokes), grouping them into systems, the bar lines of each system, and the fret
//   numbers on a tab staff (Guitar Pro symbol-font digits, string by the nearest line, adjacent digits joined).
// Does not own: rhythm (PdfRhythm), header data (PdfHeader) or building the song (PdfScoreImport).
// Tests: PdfImportTests.
/// <summary>The geometry rules of a Guitar Pro tab PDF; every distance is scaled by the staff's own line spacing (probe: tab 6.797 pt, notation 4.406 pt).</summary>
internal static class PdfTabLayout
{
    /// <summary>Tab line spacing of the probed file: the unit the other measured distances are scaled from.</summary>
    public const double ProbeTabSpacing = 6.797;
    public const double ProbeNotationSpacing = 4.406;

    /// <summary>The systems of a page. A system with no tab staff whose notation staves carry pitches (a notation-only page picture) gives
    /// one unit per such staff, the staff standing in for the tab.</summary>
    public static List<PdfSystem> Systems(PdfPage page, int pageNumber)
    {
        var staves = page.Staves ?? Staves(page);
        var verticals = page.Lines.Where(l => l.IsVertical).ToList();
        var systems = new List<PdfSystem>();
        var current = new List<PdfStaff>();
        foreach (var staff in staves)
        {
            if (current.Count > 0 && !Joined(current[^1], staff, verticals)) { AddSystem(systems, current, verticals, pageNumber); current = new List<PdfStaff>(); }
            current.Add(staff);
        }
        AddSystem(systems, current, verticals, pageNumber);
        return systems;
    }

    /// <summary>Runs of at least four equally spaced horizontal strokes over 100 pt long with the same ends: 5 lines under 5.5 pt apart are a
    /// notation staff, 4 to 8 lines 5.5 to 9 pt apart a tab staff. Top of the page first.</summary>
    private static List<PdfStaff> Staves(PdfPage page)
    {
        var lines = page.Lines.Where(l => l.IsHorizontal && l.MaxX - l.MinX > 100)
            .Select(l => (Y: (l.Y1 + l.Y2) / 2, Left: l.MinX, Right: l.MaxX)).OrderByDescending(l => l.Y).ToList();
        var staves = new List<PdfStaff>();
        for (var i = 0; i < lines.Count;)
        {
            var group = new List<(double Y, double Left, double Right)> { lines[i] };
            var spacing = 0.0;
            for (var j = i + 1; j < lines.Count; j++)
            {
                var next = lines[j];
                if (Math.Abs(next.Left - group[0].Left) > 3 || Math.Abs(next.Right - group[0].Right) > 3) continue;   // a line of another column
                var gap = group[^1].Y - next.Y;
                if (gap < 0.2) continue;   // the same line drawn twice
                if (spacing == 0 && gap is >= 2 and <= 12) spacing = gap;
                else if (spacing == 0 || Math.Abs(gap - spacing) > 0.12 * spacing) break;
                group.Add(next);
            }
            var isTab = group.Count is >= 4 and <= 8 && spacing is >= 5.5 and <= 9;
            var isNotation = group.Count == 5 && spacing is >= 2 and < 5.5;
            if (!isTab && !isNotation) { i++; continue; }
            staves.Add(new PdfStaff(group[0].Left, group[0].Right, group.Select(g => g.Y).ToArray(), isTab));
            i = lines.FindIndex(i, l => l.Y < group[^1].Y - 0.2);
            if (i < 0) break;
        }
        return staves;
    }

    /// <summary>Two staves belong to one system when a vertical stroke at their left edge joins them, or a notation staff sits right above a tab staff.</summary>
    private static bool Joined(PdfStaff above, PdfStaff below, List<PdfLine> verticals)
    {
        if (above.SmallPiano && above.BracedBelow && above.Pitched && below.Pitched) return true;
        if (Math.Abs(above.Left - below.Left) > 3) return false;
        if (verticals.Any(v => Math.Abs(v.X1 - below.Left) <= 2 && v.MaxY >= above.Bottom - 0.5 && v.MinY <= below.Top + 0.5)) return true;
        return !above.IsTab && below.IsTab && above.Bottom - below.Top < 12 * above.Spacing;
    }

    private static void AddSystem(List<PdfSystem> systems, List<PdfStaff> staves, List<PdfLine> verticals, int page)
    {
        var units = new List<PdfUnit>();
        var notationOnly = 0;
        for (var i = 0; i < staves.Count; i++)
        {
            if (!staves[i].IsTab)
            {
                if (i + 1 >= staves.Count || !staves[i + 1].IsTab) notationOnly++;
                continue;
            }
            units.Add(new PdfUnit(staves[i], i > 0 && !staves[i - 1].IsTab ? staves[i - 1] : null));
        }
        if (units.Count == 0) units.AddRange(staves.Where(s => s.Pitched).Select(s => new PdfUnit(s, null)));
        if (units.Count == 0) return;
        if (!units[0].Tab.IsTab) notationOnly = 0;
        systems.Add(new PdfSystem(page, systems.Count + 1, units, BarLines(units[0].Tab, verticals), notationOnly));
    }

    /// <summary>The x of every vertical stroke spanning the tab staff, the staff's left edge first; strokes closer than 1.5 line spacings (a double or final bar,
    /// whose staff lines run on past the thin line) count once.</summary>
    private static List<double> BarLines(PdfStaff tab, List<PdfLine> verticals)
    {
        var sp = tab.Spacing;
        var xs = verticals.Where(v => v.X1 >= tab.Left - 1 && v.X1 <= tab.Right + 1 && v.MinY <= tab.Bottom + 0.3 * sp && v.MaxY >= tab.Top - 0.3 * sp)
            .Select(v => v.X1).Append(tab.Left).Append(tab.Right).OrderBy(x => x).ToList();
        var bars = new List<double>();
        foreach (var x in xs)
            if (bars.Count == 0 || x - bars[^1] > 1.5 * sp) bars.Add(x);
            else if (bars.Count > 1 && x >= tab.Right - 0.5) bars[^1] = Math.Max(bars[^1], x);
        return bars;
    }

    /// <summary>The fret numbers on <paramref name="tab"/>: symbol-font codes 33..42 ("!" = 0 ... "*" = 9) near fret size, on the line nearest to
    /// the glyph's baseline plus 0.515 line spacings; digits closer than 0.9 of their size on one string are one number.</summary>
    public static List<PdfFret> Frets(PdfPage page, PdfPageSet set, PdfStaff tab, List<int> unknown)
    {
        var sp = tab.Spacing;
        var digits = new List<(double X, int String, int Digit, double Size, bool Unconfirmed)>();
        for (var g = 0; g < page.Glyphs.Count; g++)
        {
            var glyph = page.Glyphs[g];
            if (glyph.Font < 0 || !set.Fonts[glyph.Font].IsMusic || glyph.Code is < 33 or > 42) continue;
            if (glyph.X < tab.Left || glyph.X > tab.Right || glyph.Y < tab.Bottom - 1.2 * sp || glyph.Y > tab.Top + 0.2 * sp) continue;
            if (glyph.Size < 0.8 * sp || glyph.Size > 1.7 * sp) { unknown.Add(g); continue; }
            var target = glyph.Y + 3.5 / ProbeTabSpacing * sp;
            var line = Enumerable.Range(0, tab.Ys.Length).MinBy(k => Math.Abs(tab.Ys[k] - target));
            if (Math.Abs(tab.Ys[line] - target) > 0.4 * sp) { unknown.Add(g); continue; }
            digits.Add((glyph.X, line, glyph.Code - 33, glyph.Size, glyph.Code is 34 or 39 or 41));
        }
        var frets = new List<PdfFret>();
        foreach (var run in digits.GroupBy(d => d.String))
        {
            PdfFret? open = null;
            var lastX = 0.0;
            var size = 0.0;
            foreach (var d in run.OrderBy(d => d.X))
            {
                if (open is { } joined && d.X - lastX < 0.9 * size && joined.Fret < 10)
                    open = joined with { Fret = joined.Fret * 10 + d.Digit, Unconfirmed = joined.Unconfirmed || d.Unconfirmed };
                else
                {
                    if (open is { } done) frets.Add(done);
                    open = new PdfFret(d.X, d.String, d.Digit, d.Unconfirmed);
                }
                lastX = d.X;
                size = d.Size;
            }
            if (open is { } last) frets.Add(last);
        }
        return frets.OrderBy(f => f.X).ThenBy(f => f.String).ToList();
    }

    /// <summary>Frets whose x lie within 0.3 line spacings (2 pt in the probe) of a column's first fret form one beat.</summary>
    public static List<List<PdfFret>> Columns(IEnumerable<PdfFret> frets, double spacing)
    {
        var columns = new List<List<PdfFret>>();
        foreach (var fret in frets.OrderBy(f => f.X))
        {
            if (columns.Count > 0 && fret.X - columns[^1][0].X <= 0.3 * spacing) columns[^1].Add(fret);
            else columns.Add(new List<PdfFret> { fret });
        }
        return columns;
    }
}
