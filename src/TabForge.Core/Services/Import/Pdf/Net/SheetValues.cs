namespace TabForge.Services.Import;

/// <summary>A written note value: its denominator, dots and tuplet, and its length in ticks (960 a quarter).</summary>
internal readonly record struct SheetValue(int DenominatorIndex, int Dots, int TupletIndex, double Ticks)
{
    public int Denominator => 1 << DenominatorIndex;
    public (int Notes, int Of) Tuplet => SheetValues.Tuplets[TupletIndex];
}

// Owns: choosing the likeliest written values of a bar's beats that add up to the bar.
// Does not own: how likely each value is (the reader network, through SheetDecoder).
// Tests: SheetReaderTests.
internal static class SheetValues
{
    public static readonly System.Collections.Immutable.ImmutableArray<(int Notes, int Of)> Tuplets = [(0, 0), (3, 2), (5, 4), (6, 4), (7, 4), (9, 8), (12, 8)];

    /// <summary>Whole to 128th, plain, dotted or in a tuplet (a dotted value only in a triplet).</summary>
    public static readonly System.Collections.Immutable.ImmutableArray<SheetValue> All = Make();

    private const int Choices = 14, Kept = 400;       // values tried for a beat, and part sums carried on
    private const double Slack = 2.5, Further = 1.15;
    private const double PickUp = .75;                    // of a bar; a first bar nearly full is one with something misread
    private const double Slight = 3, Some = 5, Likely = 9;            // a bend this small needs no triplet, or no short first bar, to explain it

    private static System.Collections.Immutable.ImmutableArray<SheetValue> Make()
    {
        var all = new List<SheetValue>();
        for (var d = 0; d < 8; d++)
            for (var k = 0; k < 3; k++)
                for (var t = 0; t < Tuplets.Length; t++)
                    if (k == 0 || t <= 1)
                        all.Add(new SheetValue(d, k, t, 3840.0 / (1 << d) * (k == 2 ? 1.75 : k == 1 ? 1.5 : 1) * (t == 0 ? 1 : (double)Tuplets[t].Of / Tuplets[t].Notes)));
        return [.. all];
    }

    /// <summary>Adds to each value's cost how badly it fits the room its note was given: longer notes get more. <paramref name="others"/>: where the other
    /// voice's beats stand. A bar that adds up to <paramref name="target"/> as it is stays so.</summary>
    public static void Weigh(double[][] cost, double target, int[] columns, int[] others)
    {
        if (columns.Length < 3) return;
        var own = cost.Select(c => All[Array.IndexOf(c, c.Min())].Ticks).ToArray();
        if (Math.Abs(own.Sum() - target) < Slack) return;
        var room = new double[columns.Length];                                     // log of the room less what the likeliest value would get; NaN: not known
        for (var i = 0; i < columns.Length; i++)
        {
            var next = i + 1 < columns.Length ? columns[i + 1] : int.MaxValue;
            room[i] = next == int.MaxValue || next <= columns[i] || others.Any(o => o > columns[i] + 1 && o < next - 1) ? double.NaN : Math.Log(next - columns[i]);
        }
        var known = Enumerable.Range(0, columns.Length).Where(i => !double.IsNaN(room[i])).ToArray();
        if (known.Length < 3) return;
        const double power = .55, spread = .25, say = .6, most = 5;                   // a note four times as long gets about twice the room
        var usual = SheetPlane.Median(known.Select(i => room[i] - power * Math.Log(own[i])));
        foreach (var i in known)
            for (var d = 0; d < All.Length; d++) 
            {
                var off = (room[i] - usual - power * Math.Log(All[d].Ticks)) / spread;
                cost[i][d] += Math.Min(most, say * off * off / 2);
            }
    }

    /// <summary>For each beat the index of its value, from <paramref name="cost"/> (beat, value), and whether they fill <paramref name="target"/> ticks. A bar
    /// that would have to be bent too far to fit keeps each beat's own likeliest value. <paramref name="silent"/>: which beats are rests;
    /// <paramref name="opening"/>: the song's first bar, which may be a short one. <paramref name="places"/>: where each beat stands.</summary>
    public static (int[] Values, bool Full) Fill(double[][] cost, double target, bool[]? silent = null, bool opening = false, int[]? places = null)
    {
        var own = cost.Select(c => Array.IndexOf(c, c.Min())).ToArray();
        var sum = own.Sum(d => All[d].Ticks);
        if (Math.Abs(sum - target) < 2) return (own, true);
        var bent = Bend(cost, own, target);
        var far = bent?.Cost ?? double.MaxValue;
        if (opening && sum <= PickUp * target && far > Some)
        {
            // A pickup ends on the bar line, so it is a number of eighths long: a dotted eighth and a sixteenth, not an eighth and a sixteenth.
            var even = Math.Ceiling((sum - 2) / 480.0) * 480;
            return sum < even - 2 && Bend(cost, own, even) is { Cost: < Likely } whole ? (whole.Values, true) : (own, true);
        }
        if (far > Slight && Triplets(own, target, silent, places) is { } triplets) return (triplets, true);
        return far < Limit(cost.Length) ? (bent!.Value.Values, true) : (own, false);
    }

    /// <summary>How far so many beats may be bent from their own likeliest values.</summary>
    public static double Limit(int beats) => 9 + 1.5 * Math.Sqrt(beats);

    // The likeliest values that fill the bar, and how much less likely they are than each beat's own; null when none do.
    private static (int[] Values, double Cost)? Bend(double[][] cost, int[] own, double target)
    {
        // Part sums in half ticks, each with its cheapest way there (a link to the sum before and the value taken).
        var steps = new List<Dictionary<int, (double Cost, int From, int Value)>> { new() { [0] = (0, 0, 0) } };
        foreach (var c in cost)
        {
            var order = Enumerable.Range(0, c.Length).OrderBy(d => c[d]).Take(Choices).ToArray();
            var next = new Dictionary<int, (double Cost, int From, int Value)>();
            foreach (var (at, (spent, _, _)) in steps[^1])
                foreach (var d in order)
                {
                    var sum = (int)Math.Round(at + All[d].Ticks * 2);
                    if (sum > (target + 2) * 2) continue;
                    var total = spent + c[d];
                    if (!next.TryGetValue(sum, out var known) || total < known.Cost) next[sum] = (total, at, d);
                }
            if (next.Count == 0) return null;
            steps.Add(next.Count <= Kept ? next : next.OrderBy(n => n.Value.Cost).Take(Kept).ToDictionary(n => n.Key, n => n.Value));
        }
        var ends = steps[^1].Where(e => Math.Abs(e.Key / 2.0 - target) < Slack).ToArray();
        if (ends.Length == 0) return null;
        var end = ends.MinBy(e => e.Value.Cost);
        var values = new int[cost.Length];
        var place = end.Key;
        for (var i = cost.Length; i > 0; i--) (_, place, values[i - 1]) = steps[i][place];
        return (values, end.Value.Cost - own.Select((d, i) => cost[i][d]).Sum());
    }

    // The 3 over or under a triplet can stand far from its notes, or be left out: a bar that is too long by just what its runs of three (six, nine) equal
    // notes would save as triplets has triplets there. So has one where just one choice of three equal notes from a beat on makes it fit.
    private static int[]? Triplets(int[] own, double target, bool[]? silent, int[]? places)
    {
        var over = own.Sum(d => All[d].Ticks) - target;
        if (over < Slack) return null;
        // The note before three such notes is no further from them than they are from each other: it is as short as they are, and the four are no triplet.
        bool AsFar(int i) => places is not null && i > 0 && All[own[i - 1]].Ticks > All[own[i]].Ticks && places[i] - places[i - 1] <= Further * (places[i + 2] - places[i]) / 2.0;
        foreach (var plain in own.Distinct().Where(d => All[d].Dots == 0 && All[d].TupletIndex == 0))
        {
            var values = own.ToArray();
            var saved = 0.0;
            for (var from = 0; from < own.Length;)
            {
                var to = from;
                while (to < own.Length && own[to] == plain) to++;
                if (to > from && (to - from) % 3 == 0 && !AsFar(from))
                {
                    saved += (to - from) / 3 * All[plain].Ticks;
                    Array.Fill(values, plain + 1, from, to - from);       // the same value as a triplet comes next in the list
                }
                from = Math.Max(to, from + 1);
            }
            if (saved > 0 && Math.Abs(over - saved) < Slack) return values;
        }
        int[]? only = null;
        var ways = 0;
        var tried = own.ToArray();
        void Try(int i, double at, double left)
        {
            if (ways > 1 || left < -Slack) return;
            if (Math.Abs(left) < Slack) { ways++; only = tried.ToArray(); return; }
            if (i >= own.Length) return;
            var value = All[own[i]];
            var plain = value.Dots == 0 && value.TupletIndex == 0;
            if (plain && i + 2 < own.Length && own[i + 1] == own[i] && own[i + 2] == own[i] && !AsFar(i) && Math.Abs(Math.IEEERemainder(at, 2 * value.Ticks)) < Slack
                && !(silent is not null && (silent[i] || silent[i + 1] || silent[i + 2])))
            {
                for (var k = 0; k < 3; k++) tried[i + k]++;
                Try(i + 3, at + 2 * value.Ticks, left - value.Ticks);
                for (var k = 0; k < 3; k++) tried[i + k]--;
            }
            Try(i + 1, at + value.Ticks, left);
        }
        Try(0, 0, over);
        return ways == 1 ? only : null;
    }
}
