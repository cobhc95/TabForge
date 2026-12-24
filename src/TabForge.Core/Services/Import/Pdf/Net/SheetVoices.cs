namespace TabForge.Services.Import;

// Owns: the note values of a bar's two voices when what stands above each other must sound together.
// Does not own: one voice by itself (SheetValues), or which beats there are (SheetDecoder).
// Tests: SheetReaderTests.
internal static class SheetVoices
{
    private const int Choices = 10, Kept = 300;       // values tried for a beat, and ways carried on
    private const double Hole = 6;                    // what it costs that a voice's rest is not printed
    private const double Slack = 2.5;

    /// <summary>One voice's beats of a bar: where each stands, how unlikely each value is for it, and the values and onsets chosen.</summary>
    internal sealed record Voice(int[] Columns, double[][] Cost, int[] Values, double[] Onsets);

    // Where a bar has come to: the end of each voice's last beat and the onset of the last one, in half ticks; what it cost, and the way there.
    private sealed record Way(int Upper, int Lower, int Last, double Cost, Way? Before, int UpperValue, int LowerValue, int At);

    /// <summary>Whether the two voices' onsets go with their places: together where they stand together, and in the same order.</summary>
    public static bool Agree(Voice upper, Voice lower)
    {
        var all = upper.Columns.Zip(upper.Onsets).Concat(lower.Columns.Zip(lower.Onsets)).OrderBy(x => x.First).ToList();
        for (var i = 1; i < all.Count; i++)
        {
            var together = all[i].First - all[i - 1].First <= 1;
            if (together ? Math.Abs(all[i].Second - all[i - 1].Second) > Slack : all[i].Second < all[i - 1].Second + Slack) return false;
        }
        return true;
    }

    /// <summary>The likeliest values of both voices that fill <paramref name="target"/> ticks and agree; null when that would bend them too far.</summary>
    public static (Voice Upper, Voice Lower)? Together(Voice upper, Voice lower, double target)
    {
        var (first, second) = (Cheapest(upper), Cheapest(lower));
        var goal = (int)Math.Round(target * 2);
        var ways = new List<Way> { new(0, 0, -1, 0, null, -1, -1, 0) };
        for (int i = 0, k = 0; i < upper.Columns.Length || k < lower.Columns.Length;)
        {
            var (a, b) = (i < upper.Columns.Length ? upper.Columns[i] : int.MaxValue, k < lower.Columns.Length ? lower.Columns[k] : int.MaxValue);
            var (up, low) = (a <= b || a - b <= 1, b <= a || b - a <= 1);
            var next = new Dictionary<(int, int, int), Way>();
            foreach (var way in ways)
            {
                var at = up && low ? Math.Max(way.Upper, way.Lower) : up ? way.Upper : way.Lower;
                if (at <= way.Last) continue;
                var spent = way.Cost + (up && low && Math.Abs(way.Upper - way.Lower) > 2 * Slack ? Hole : 0);
                foreach (var d in up ? first[i] : [-1])
                    foreach (var e in low ? second[k] : [-1])
                    {
                        var (x, y) = (d < 0 ? way.Upper : at + Half(d), e < 0 ? way.Lower : at + Half(e));
                        if (Math.Max(x, y) > goal + 4) continue;
                        var cost = spent + (d < 0 ? 0 : upper.Cost[i][d]) + (e < 0 ? 0 : lower.Cost[k][e]);
                        if (!next.TryGetValue((x, y, at), out var known) || cost < known.Cost) next[(x, y, at)] = new Way(x, y, at, cost, way, d, e, at);
                    }
            }
            if (next.Count == 0) return null;
            ways = next.Count <= Kept ? [.. next.Values] : next.Values.OrderBy(w => w.Cost).Take(Kept).ToList();
            if (up) i++;
            if (low) k++;
        }
        bool Ends(int at) => Math.Abs(at - goal) <= 2 * Slack;
        var end = ways.Where(w => Ends(w.Upper) || Ends(w.Lower)).Select(w => w with { Cost = w.Cost + (Ends(w.Upper) && Ends(w.Lower) ? 0 : Hole) }).MinBy(w => w.Cost);
        var own = upper.Cost.Concat(lower.Cost).Sum(c => c.Min());
        if (end is null || end.Cost - own > SheetValues.Limit(upper.Columns.Length + lower.Columns.Length)) return null;
        var (one, two) = (new List<(int Value, double Onset)>(), new List<(int Value, double Onset)>());
        for (var way = end; way?.Before is not null; way = way.Before)
        {
            if (way.UpperValue >= 0) one.Insert(0, (way.UpperValue, way.At / 2.0));
            if (way.LowerValue >= 0) two.Insert(0, (way.LowerValue, way.At / 2.0));
        }
        return (upper with { Values = [.. one.Select(x => x.Value)], Onsets = [.. one.Select(x => x.Onset)] }, lower with { Values = [.. two.Select(x => x.Value)], Onsets = [.. two.Select(x => x.Onset)] });
    }

    /// <summary>How much less likely the voice's values are than each beat's own likeliest, with what its holes cost.</summary>
    public static double Bent(Voice voice, double target)
    {
        var bent = 0.0;
        for (var i = 0; i < voice.Values.Length; i++)
        {
            bent += voice.Cost[i][voice.Values[i]] - voice.Cost[i].Min();
            var next = i + 1 < voice.Values.Length ? voice.Onsets[i + 1] : target;
            if (Math.Abs(next - voice.Onsets[i] - SheetValues.All[voice.Values[i]].Ticks) > Slack) bent += Hole;
        }
        return bent + (voice.Onsets is [> Slack, ..] ? Hole : 0);
    }

    private static int Half(int value) => (int)Math.Round(SheetValues.All[value].Ticks * 2);

    private static int[][] Cheapest(Voice voice) => voice.Cost.Select(c => Enumerable.Range(0, c.Length).OrderBy(d => c[d]).Take(Choices).ToArray()).ToArray();
}
