namespace TabForge.Services.Import;

// Owns: a score of several parts: which staff of each system belongs to which part, the parts' bars kept level with each other, a treble and
//   a bass staff played together as one piano, and a staff of two voices written as one.
// Does not own: seeing that staves are joined (SheetReader), reading a part (SheetDecoder) or its track (SheetSongBuilder).
// Tests: SheetPartsTests.
internal static class SheetParts
{
    private const int Most = 8;
    private const double EnoughSeen = .4;

    /// <summary>Which staves of a page are played with the one after them, from where a line was <c>Seen</c> to join two and the <c>Gap</c> between them.
    /// A score repeats its staves all the way down, so a join too faint to see is known from the others.</summary>
    public static bool[] Joins(List<(bool Seen, double Gap)> between)
    {
        var seen = between.Select(b => b.Seen).ToArray();
        if (!seen.Contains(true)) return seen;
        for (var many = 2; many <= Most && many <= between.Count + 1; many++)
        {
            // The first system may have fewer staves (an introduction before the voice comes in).
            var first = (between.Count + 1) % many;
            var inside = Enumerable.Range(0, between.Count).Select(i => (i + 1 - first) % many != 0).ToArray();
            if (seen.Zip(inside).Any(s => s.First && !s.Second) || seen.Count(s => s) < EnoughSeen * inside.Count(i => i)) continue;
            return inside;
        }
        // A staff was missed, or one system has fewer: two as close as the joined ones are joined, when that tells them from the rest.
        var close = 1.1 * SheetPlane.Median(between.Where(b => b.Seen).Select(b => b.Gap));
        var apart = between.Where(b => !b.Seen && b.Gap > close).Select(b => b.Gap).DefaultIfEmpty(0).Min();
        return apart > 1.15 * close ? between.Select(b => b.Seen || b.Gap <= close).ToArray() : seen;
    }

    /// <summary>The systems of each part, from the top one down. <paramref name="several"/> false: all of them are one part's. A system with fewer staves
    /// has left out upper ones. Null when most systems have fewer than the fullest, or that has too many.</summary>
    public static List<List<SheetSystem>>? Split(List<List<SheetSystem>> systems, bool several)
    {
        if (!several) return [systems.SelectMany(s => s).ToList()];
        var most = systems.Max(s => s.Count);
        if (most > Most || 2 * systems.Count(s => s.Count == most) < systems.Count) return null;
        return Enumerable.Range(0, most).Select(p => systems.Where(s => p >= most - s.Count).Select(s => s[p - (most - s.Count)]).ToList()).ToList();
    }

    /// <summary>Gives the parts as many bars in every system: one where a bar line was missed gets an empty bar, one that is left out rests. The time
    /// signature and repeats are the same for all.</summary>
    public static void Align(List<List<SheetBar>> parts, List<List<SheetSystem>> systems)
    {
        if (parts.Count < 2) return;
        var level = parts.Select(_ => new List<SheetBar>()).ToList();
        foreach (var (page, number) in systems.Select(s => (s[0].Page, s[0].Number)))
        {
            var here = parts.Select(p => p.Where(b => b.Page == page && b.System == number).ToList()).ToList();
            var bars = here.Max(h => h.Count);
            for (var b = 0; b < bars; b++)
            {
                var there = here.Where(h => b < h.Count).Select(h => h[b]).ToList();
                var (over, under) = there.GroupBy(x => (x.Numerator, x.Denominator)).MaxBy(g => g.Count())!.Key;
                bool start = there.Any(x => x.RepeatStart), end = there.Any(x => x.RepeatEnd);
                var silence = new SheetBeat(0, 0, 3840 * over / under, 1, 0, (0, 0), true, false, []);
                var played = there.Any(x => x.Beats.Count > 0);
                for (var p = 0; p < parts.Count; p++)
                {
                    // Nothing on one staff while another plays is a rest; a bar too few on a staff is one that was missed.
                    var bar = b < here[p].Count ? here[p][b] with { Numerator = over, Denominator = under, RepeatStart = start, RepeatEnd = end }
                        : new SheetBar(page, number, over, under, start, end, false, false, here[p].Count > 0 ? [] : [silence]);
                    level[p].Add(played && b < here[p].Count && bar.Beats.Count == 0 ? bar with { Beats = [silence], Unsure = false } : bar);
                }
            }
        }
        for (var p = 0; p < parts.Count; p++) parts[p] = level[p];
    }

    /// <summary>The song of <paramref name="parts"/>, where notation in the treble with notation in the bass under it is a piano.</summary>
    public static SheetSong Song(List<SheetSong> parts)
    {
        var songs = new List<SheetSong>();
        for (var i = 0; i < parts.Count; i++)
        {
            var piano = i + 1 < parts.Count && parts[i] is { FromNotation: true, BassClef: false } && parts[i + 1] is { FromNotation: true, BassClef: true };
            songs.Add(piano ? parts[i] with { LowerStaff = parts[i + 1].Bars } : parts[i]);
            if (piano) i++;
        }
        return songs[0] with { Others = songs.Skip(1).ToList() };
    }

    /// <summary>A staff's beats as <paramref name="voice"/> alone: where two voices sound together, the longer notes are tied on under the shorter ones.</summary>
    public static List<SheetBeat> OneVoice(List<SheetBeat> beats, int voice)
    {
        const int near = 2;
        var notes = beats.Where(b => b is { Rest: false, Grace: false }).ToList();
        if (notes.Select(b => b.Voice).Distinct().Count() < 2)
        {
            var own = notes.Count > 0 ? notes[0].Voice : beats.Select(b => b.Voice).DefaultIfEmpty(0).Min();
            return beats.Where(b => b.Voice == own).Select(b => b with { Voice = voice }).ToList();
        }
        var one = new List<SheetBeat>();
        var cuts = new List<int>();
        foreach (var at in beats.Where(b => !b.Grace).SelectMany(b => new[] { b.Onset, b.Onset + b.Length }).Order()) if (cuts.Count == 0 || at > cuts[^1] + near) cuts.Add(at);
        foreach (var (from, to) in cuts.Zip(cuts.Skip(1)))
        {
            one.AddRange(beats.Where(b => b.Grace && Math.Abs(b.Onset - from) <= near).Select(b => b with { Voice = voice }));
            var sounding = notes.Where(b => b.Onset <= from + near && b.Onset + b.Length > from + near).ToList();
            var at = from;
            foreach (var value in Pieces(to - from))
            {
                var here = sounding.SelectMany(b => b.Notes.Select(n => at <= b.Onset + near ? n : n with { Marks = n.Marks | SheetMarks.Tied })).ToList();
                one.Add(new SheetBeat(voice, at, (int)Math.Round(value.Ticks), value.Denominator, value.Dots, value.Tuplet, here.Count == 0, false, here));
                at += (int)Math.Round(value.Ticks);
            }
        }
        return one;
    }

    // One note value of that length, or the longest ones that fill it.
    private static IEnumerable<SheetValue> Pieces(int ticks)
    {
        const int near = 2;
        while (ticks > near)
        {
            var one = SheetValues.All.Where(v => Math.Abs(v.Ticks - ticks) <= near).OrderBy(v => v.TupletIndex).ThenBy(v => v.Dots).Select(v => (SheetValue?)v).FirstOrDefault();
            one ??= SheetValues.All.Where(v => v.Ticks < ticks && v.TupletIndex == 0).OrderByDescending(v => v.Ticks).Select(v => (SheetValue?)v).FirstOrDefault();
            if (one is not { } value) yield break;
            yield return value;
            ticks -= (int)Math.Round(value.Ticks);
        }
    }
}
