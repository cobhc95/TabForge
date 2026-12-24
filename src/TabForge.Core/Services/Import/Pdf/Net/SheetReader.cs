namespace TabForge.Services.Import;

// Owns: reading page pictures with the sheet networks from end to end: pages, staves laid on their lines, the string count, systems, text, song.
// Does not own: decoding the pictures (PdfImageRef), the networks' insides (SheetNets), which staves are one part's (SheetJoin, SheetParts) or the project made of the song (SheetSongBuilder).
// Tests: SheetReaderTests.
/// <summary>What pages show that the sheet reader does not read: parts it cannot tell apart, or words and no staff.</summary>
internal enum SheetMisfit { None, SeveralParts, OnlyWords }

/// <summary>Reads guitar, bass and piano parts from pictures of their pages.</summary>
internal static class SheetReader
{
    private const double Unsure = .2;
    private const double NoLines = .04, WrittenOn = .01;      // empty paper taken for a staff
    private const int WordyPage = 8;         // lines of text a page that make a sheet with no staff lyrics, a letter or a list
    private const int Before = 40;           // columns in front of a staff: some programs print the clef there
    private const int CountedPages = 3;      // pages with tab looked at before the string count is settled

    /// <summary>The song on <paramref name="pages"/> (taken one at a time; null: a page with no picture), or null when they hold no staff this reader
    /// can read; <paramref name="misfit"/> says what else they show.</summary>
    public static SheetSong? Read(IEnumerable<GreyImage?> pages, out SheetMisfit misfit, ImportContext? context = null, int threads = 0)
    {
        misfit = SheetMisfit.None;
        using var nets = new SheetNets(threads > 0 ? threads : Math.Max(1, Environment.ProcessorCount - 1));   // one core left for the window
        var text = new List<SheetText>();
        List<SheetText>? firstText = null;
        var waiting = new List<(SheetPage Page, int Number)>();
        var systems = new List<List<SheetSystem>>();                              // the staves played together, from the top down
        var strings = 0;
        var counts = new Dictionary<int, int>();                                  // strings of the parts, counted from the lowest up, where not as many
        var (number, together, apart) = (0, 0, 0);
        void Flush()
        {
            if (strings == 0) strings = Strings(waiting.Select(w => w.Page).ToList(), text);
            foreach (var (page, at) in waiting)
            {
                context?.Check();
                Settle(page, strings);
                var pairs = Pair(page.Staves, (a, b) => SheetJoin.Joined(page, a, b));
                foreach (var tab in pairs.Select(p => p.Tab).OfType<SheetStaff>()) tab.Lines = strings;
                var joins = SheetParts.Joins(pairs.Zip(pairs.Skip(1), (a, b) => (SheetJoin.Joined(page, Lower(a), Upper(b)), Upper(b).Y - Lower(a).Y - Lower(a).Height)).ToList());
                var groups = new List<List<int>>();
                for (var i = 0; i < pairs.Count; i++)
                {
                    var joined = i > 0 && joins[i - 1];
                    if (joined) together++; else if (i > 0) apart++;
                    if (joined) groups[^1].Add(i); else groups.Add([i]);
                }
                if (together > 0) OwnStrings(page, groups.Select(g => g.Select(i => pairs[i].Tab).ToList()).ToList(), strings, counts);
                foreach (var group in groups) systems.Add([]);
                for (var i = 0; i < pairs.Count; i++)
                {
                    var (notes, tab) = pairs[i];
                    var group = groups.FindIndex(g => g.Contains(i));
                    var bars = new List<double>();                                   // the lines through this staff and the one it is played with
                    if (i > 0 && joins[i - 1]) bars.AddRange(SheetJoin.BarLines(page, Lower(pairs[i - 1]), Upper(pairs[i])));
                    if (i + 1 < pairs.Count && joins[i]) bars.AddRange(SheetJoin.BarLines(page, Lower(pairs[i]), Upper(pairs[i + 1])));
                    var wiped = new List<(int, float)>();                            // figures on a tab stay on their strings, notes do not
                    if (i > 0 && notes is not null) wiped.AddRange(SheetApart.Wipe(page.Grey, notes, Lower(pairs[i - 1])));
                    if (i + 1 < pairs.Count && notes is not null && tab is null) wiped.AddRange(SheetApart.Wipe(page.Grey, notes, Upper(pairs[i + 1])));
                    if (Look(nets, page.Grey, notes, tab, bars) is { } answer) systems[systems.Count - groups.Count + group].Add(new SheetSystem(answer, at, group + 1, notes is not null, tab?.Lines ?? 0));
                    SheetApart.Restore(page.Grey, wiped);
                }
            }
            waiting.Clear();
        }
        foreach (var image in pages)
        {
            number++;
            if (image is null) continue;
            context?.Check();
            var page = nets.Page(image);
            var lines = page.Lines.Select(l => new SheetText(l.Y, l.X, l.Height, nets.Text(l.Ink))).Where(t => t.Text.Length > 0).ToList();
            firstText ??= lines;
            text.AddRange(lines);
            waiting.Add((page, number));
            if (strings > 0 || waiting.Count(w => w.Page.Staves.Any(s => s.Kind != SheetStaffKind.Notation)) >= CountedPages) Flush();
        }
        Flush();
        systems.RemoveAll(s => s.Count == 0);
        if (systems.Count == 0)
        {
            if (text.Count >= WordyPage * number) misfit = SheetMisfit.OnlyWords;
            return null;
        }
        var parts = SheetParts.Split(systems, together > 0 && together >= .5 * apart);
        if (parts is null) { misfit = SheetMisfit.SeveralParts; return null; }
        var decoders = parts.Select(p => new SheetDecoder(p.Select(s => s.Strings).DefaultIfEmpty(0).Max() is > 0 and var own ? own : strings)).ToList();
        var bars = decoders.Zip(parts, (d, p) => d.Read(p)).ToList();
        if (decoders.Any(d => d.Drums) || !bars.Any(p => p.Any(b => b.Beats.Any(e => !e.Rest)))) return null;
        SheetParts.Align(bars, systems);
        var (tempo, tuning, capo, spelled) = SheetHeader.Read(text, firstText!, strings);
        var words = text.Select(t => t.Text).ToList();
        var songs = parts.Select((p, i) =>
        {
            var many = decoders[i].Strings;
            var own = many != strings ? SheetHeader.FromNotes(decoders[i].Open, many, null, 0) : spelled ? tuning : SheetHeader.FromNotes(decoders[i].Open, strings, tuning, capo);
            return new SheetSong(tempo, own, many, many == strings ? capo : 0, p.All(s => s.Strings == 0), decoders[i].BassClef, bars[i], words);
        }).ToList();
        return SheetParts.Song(songs);
    }

    private static SheetStaff Upper((SheetStaff? Notes, SheetStaff? Tab) part) => part is ({ } n, { } t) ? n.Y < t.Y ? n : t : part.Notes ?? part.Tab!;
    private static SheetStaff Lower((SheetStaff? Notes, SheetStaff? Tab) part) => part is ({ } n, { } t) ? n.Y < t.Y ? t : n : part.Tab ?? part.Notes!;

    // In a score of several parts a bass tab has fewer lines than the guitars': the parts whose staves say so are counted, and laid on their lines, by themselves.
    private static void OwnStrings(SheetPage page, List<List<SheetStaff?>> groups, int strings, Dictionary<int, int> counts)
    {
        foreach (var part in groups.Where(g => g.Count > 1).SelectMany(g => g.Select((tab, i) => (Tab: tab, Up: g.Count - 1 - i))).Where(p => p.Tab is { Kind: SheetStaffKind.Tab }).GroupBy(p => p.Up))
        {
            var tabs = part.Select(p => p.Tab!).ToList();
            if (!counts.TryGetValue(part.Key, out var own))
            {
                var votes = Enumerable.Range(0, 5).Select(k => tabs.Sum(t => t.Votes[k])).ToArray();
                counts[part.Key] = own = votes[strings - 4] > .5 * votes.Sum() ? strings : Array.IndexOf(votes, votes.Max()) + 4;
            }
            if (own == strings) continue;
            foreach (var tab in tabs) { tab.Lines = own; Lay(page, tab, own); }
        }
    }

    private static int Strings(List<SheetPage> pages, List<SheetText> text)
    {
        var tabs = pages.SelectMany(p => p.Staves).Where(s => s.Kind != SheetStaffKind.Notation).ToList();
        return SheetHeader.Strings(text, tabs.Count == 0 ? null : CountStrings(pages, tabs)) ?? 6;
    }

    private static SheetSnapped Snap(SheetPage page, SheetStaff s, int lines) => SheetSnap.Snap(page.Grey, s.Top, s.Bottom, s.Left, s.Right, lines, s.Kind == SheetStaffKind.Typed);

    // What the network says, checked against the printed lines of the widest tab staves.
    private static int CountStrings(List<SheetPage> pages, List<SheetStaff> tabs)
    {
        var votes = Enumerable.Range(0, 5).Select(k => tabs.Sum(t => t.Votes[k])).ToArray();
        var best = Array.IndexOf(votes, votes.Max()) + 4;
        var all = votes.Sum();
        var widest = pages.SelectMany(p => p.Staves.Where(s => s.Kind != SheetStaffKind.Notation).Select(s => (Page: p, Staff: s))).OrderByDescending(s => s.Staff.Width).Take(4).ToList();
        if (widest.Count == 0) return best;
        var some = Enumerable.Range(4, 5).Where(m => votes[m - 4] > .03 * all || Math.Abs(m - best) <= 1).ToList();
        var sure = some.ToDictionary(m => m, m => widest.Sum(w => Filled(w.Staff, Snap(w.Page, w.Staff, m), m)) + (m == best ? .02 * widest.Count : 0));
        var top = sure.MaxBy(s => s.Value);
        if (top.Value > .25 * widest.Count) best = top.Key;
        var printed = widest.Select(w => Snap(w.Page, w.Staff, best).Printed).Where(m => m is >= 4 and <= 8).GroupBy(m => m).OrderByDescending(g => g.Count()).ThenBy(g => Math.Abs(g.Key - best)).ToList();
        if (printed.Count == 0 || 2 * printed[0].Count() < widest.Count) return best;
        // A line more than thought is one that was overlooked; a line fewer may only be a faint one.
        var count = printed[0].Key;
        return count > best || sure.GetValueOrDefault(count) >= sure.GetValueOrDefault(best) ? count : best;
    }

    // How clearly the lines were seen, less where they leave a part of the staff empty or run out of it: six of seven lines are as clear as all seven.
    internal static double Filled(SheetStaff staff, SheetSnapped on, int lines)
    {
        var x = (staff.Left + staff.Right) / 2;
        double Off(double a, double b) => Math.Min(1, Math.Abs(a - b) * (lines - 1) / staff.Height);
        return on.Sure - .2 * (Off(on.Top(x), staff.Top(x)) + Off(on.Bottom(x), staff.Bottom(x)));
    }

    private static void Lay(SheetPage page, SheetStaff s, int lines)
    {
        var on = SheetSnap.Snap(page.Grey, s.FoundTop!, s.FoundBottom!, s.FoundLeft, s.FoundRight, lines, s.Kind == SheetStaffKind.Typed);
        if (s.Kind == SheetStaffKind.Typed && on.Sure < Unsure) return;
        (s.Top, s.Bottom, s.Left, s.Right, s.Sure) = (on.Top, on.Bottom, on.Left, on.Right, on.Sure);
        var xs = Enumerable.Range(0, 9).Select(i => on.Left + (on.Right - on.Left) * i / 8).ToArray();
        s.Y = SheetPlane.Median(xs.Select(on.Top));
        s.Height = SheetPlane.Median(xs.Select(x => on.Bottom(x) - on.Top(x)));
    }

    // Every staff onto its printed lines; the pieces of one staff become one, and a short piece whose lines are not seen goes.
    private static void Settle(SheetPage page, int strings)
    {
        foreach (var s in page.Staves)
        {
            (s.FoundTop, s.FoundBottom, s.FoundLeft, s.FoundRight) = (s.Top, s.Bottom, s.Left, s.Right);
            Lay(page, s, s.Kind == SheetStaffKind.Notation ? 5 : strings);
        }
        var widest = page.Staves.Select(s => s.Width).DefaultIfEmpty(0).Max();
        var kept = new List<SheetStaff>();
        foreach (var s in page.Staves.OrderByDescending(s => s.Width * s.Height))
            if (!kept.Any(s.Covers) && (s.Kind == SheetStaffKind.Typed || s.Sure >= Unsure || s.Width > .5 * widest && (s.Sure > NoLines || Written(page.Grey, s)))) kept.Add(s);
        page.Staves.Clear();
        page.Staves.AddRange(InOrder(kept));
    }

    // From the top down; of an open book, or a page in two columns, the left side first.
    internal static IEnumerable<SheetStaff> InOrder(List<SheetStaff> staves)
    {
        const int least = 3;
        foreach (var edge in staves.Select(s => s.Right).Order())
        {
            var left = staves.Where(s => (s.Left + s.Right) / 2 < edge).ToList();
            var right = staves.Except(left).ToList();
            if (left.Count < least || right.Count < least || left.Max(s => s.Right) >= right.Min(s => s.Left)) continue;
            double top = Math.Max(left.Min(s => s.Y), right.Min(s => s.Y)), bottom = Math.Min(left.Max(s => s.Y), right.Max(s => s.Y));
            if (bottom - top > .5 * (staves.Max(s => s.Y) - staves.Min(s => s.Y))) return left.OrderBy(s => s.Y).Concat(right.OrderBy(s => s.Y));
        }
        return staves.OrderBy(s => s.Y);
    }

    // A black and white copy can lose every pale line and keep the notes; empty paper has nothing on it.
    private static bool Written(SheetPlane grey, SheetStaff s)
    {
        const int across = 600, down = 30;
        var seen = new float[across * down];
        for (var i = 0; i < across; i++)
        {
            var x = s.Left + (i + .5) * s.Width / across;
            double top = s.Top(x), high = s.Bottom(x) - top;
            for (var r = 0; r < down; r++) seen[i * down + r] = grey.At(x, top + (r + .5) * high / down, 255);
        }
        var paper = SheetPlane.Quantile(seen, .7);
        return seen.Count(v => v < .6f * paper) > WrittenOn * seen.Length;
    }

    // A notation staff with a tab staff close below it over most of its width is one system; so is a tab with notation under it when a line joins them.
    internal static List<(SheetStaff? Notes, SheetStaff? Tab)> Pair(List<SheetStaff> staves, Func<SheetStaff, SheetStaff, bool> joined)
    {
        bool Over(SheetStaff a, SheetStaff b) => Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > .6 * a.Width && b.Y - a.Y - a.Height < 5.5 * a.Height;
        var pairs = new List<(SheetStaff?, SheetStaff?)>();
        for (var i = 0; i < staves.Count; i++)
        {
            var a = staves[i];
            var b = i + 1 < staves.Count ? staves[i + 1] : null;
            if (a.Kind != SheetStaffKind.Notation)
            {
                var under = a.Kind == SheetStaffKind.Tab && b?.Kind == SheetStaffKind.Notation && Over(a, b) && joined(a, b)
                    && !(i + 2 < staves.Count && staves[i + 2].Kind == SheetStaffKind.Tab && joined(b, staves[i + 2]));
                pairs.Add((under ? b : null, a));
                if (under) i++;
                continue;
            }
            var together = b?.Kind == SheetStaffKind.Tab && Over(a, b);
            pairs.Add((a, together ? b : null));
            if (together) i++;
        }
        return pairs;
    }

    private static SheetAnswer? Look(SheetNets nets, SheetPlane page, SheetStaff? notes, SheetStaff? tab, List<double> bars)
    {
        var lead = tab ?? notes!;
        var typed = tab?.Kind == SheetStaffKind.Typed;
        var step = lead.Height / (lead.Lines - 1) / (tab is null ? SheetStrips.NotePitch : SheetStrips.TabPitch) / (typed ? 1.4 : 1);
        double left = Math.Min(notes?.Left ?? double.MaxValue, tab?.Left ?? double.MaxValue) - Before * step, right = Math.Max(notes?.Right ?? 0, tab?.Right ?? 0) + 24 * step;
        if (!(step is > .15 and < 12)) return null;
        var width = (int)Math.Ceiling((right - left) / step / 16) * 16;
        if (width is < 48 or > 6000) return null;
        var xs = Enumerable.Range(0, width).Select(i => left + (i + .5) * step).ToArray();
        var answer = nets.System(notes is null ? null : SheetStrips.Cut(page, notes, SheetStrips.NoteRows, SheetStrips.NoteTop, SheetStrips.NotePitch, xs),
            tab is null ? null : SheetStrips.Cut(page, tab, SheetStrips.TabRows, SheetStrips.TabTop, SheetStrips.TabPitch, xs), typed, width);
        foreach (var x in bars) answer.SeeBar((int)((x - left) / step / width * answer.Columns));
        return answer;
    }
}
