namespace TabForge.Features.DrumsToTab;

// Owns: songs that change tempo or time signature part way: tempo sections (a steady pulse per section, found window by window and joined
//   by a Viterbi path that only switches tempo when the hits clearly ask for it), bar lines that may change length (a path over the beats
//   that prefers the song's main bar length and only changes it where downbeats and bar-to-bar likeness agree), and each bar's tempo.
// Does not own: a song in one steady tempo and metre (DrumGrid.cs) or the networks it asks (DrumTempoNet, DrumBeatModel).
// Tests: none of its own.
public static partial class DrumGrid
{
    private const double SectionWindow = 8, SectionHop = 2, SectionStep = 1 / 96.0;
    internal const double SectionSwitch = 0.25;
    private const int SectionReach = 48;   // candidate tempos: ±48 steps of 1/96 octave (about ×0.71 to ×1.41) around the main tempo
    private const int MinSectionWindows = 3;

    internal sealed record TempoSections(List<double> Beats, List<(double Start, double Bpm)> Parts);

    // One steady pulse per section, or null when the recording is too short or one tempo explains it throughout.
    internal static TempoSections? Sections(List<DrumHit> hits, double period)
    {
        var t0 = hits[0].Seconds;
        var t1 = hits[^1].Seconds;
        var n = (int)Math.Floor((t1 - t0 - SectionWindow) / SectionHop) + 1;
        if (n < 2 * MinSectionWindows) return null;
        var width = 2 * SectionReach + 1;
        var emit = new double[n][];
        var lo = 0;
        for (var w = 0; w < n; w++)
        {
            var a = t0 + w * SectionHop;
            while (lo < hits.Count && hits[lo].Seconds < a) lo++;
            var hi = lo;
            while (hi < hits.Count && hits[hi].Seconds < a + SectionWindow) hi++;
            var slice = hits.GetRange(lo, hi - lo);
            var total = Math.Max(1e-9, slice.Sum(Weight));
            emit[w] = new double[width];
            for (var k = 0; k < width; k++) emit[w][k] = CircularFit(slice, period * Math.Pow(2, (k - SectionReach) * SectionStep), out _) / total;
        }
        // Viterbi: staying on a tempo is free, switching costs SectionSwitch.
        var score = (double[])emit[0].Clone();
        var back = new int[n][];
        for (var w = 1; w < n; w++)
        {
            var bestK = 0;
            for (var k = 1; k < width; k++) if (score[k] > score[bestK]) bestK = k;
            var next = new double[width];
            back[w] = new int[width];
            for (var k = 0; k < width; k++)
            {
                var stay = score[k];
                var jump = score[bestK] - SectionSwitch;
                if (stay >= jump) { next[k] = stay + emit[w][k]; back[w][k] = k; }
                else { next[k] = jump + emit[w][k]; back[w][k] = bestK; }
            }
            score = next;
        }
        var path = new int[n];
        for (var k = 1; k < width; k++) if (score[k] > score[path[n - 1]]) path[n - 1] = k;
        for (var w = n - 1; w > 0; w--) path[w - 1] = back[w][path[w]];

        // Runs of one tempo; short runs and near-equal neighbours (within 2 steps, about 1.5%) join the run before them.
        var runs = new List<(int From, int To, int K)>();
        for (var w = 0; w < n; w++)
            if (runs.Count > 0 && runs[^1].K == path[w]) runs[^1] = (runs[^1].From, w, runs[^1].K);
            else runs.Add((w, w, path[w]));
        for (var changed = true; changed && runs.Count > 1;)
        {
            changed = false;
            for (var i = 0; i < runs.Count; i++)
            {
                var len = runs[i].To - runs[i].From + 1;
                var near = i > 0 && Math.Abs(runs[i].K - runs[i - 1].K) <= 2;
                if (len >= MinSectionWindows && !near) continue;
                var into = i > 0 ? i - 1 : i + 1;
                if (into >= runs.Count) continue;
                var keep = runs[into].To - runs[into].From + 1 >= len ? runs[into].K : runs[i].K;
                runs[Math.Min(i, into)] = (Math.Min(runs[i].From, runs[into].From), Math.Max(runs[i].To, runs[into].To), keep);
                runs.RemoveAt(Math.Max(i, into));
                changed = true;
                break;
            }
        }
        if (runs.Count < 2) return null;

        var spans = new List<(double From, double Period)>();
        for (var r = 0; r < runs.Count; r++)
            spans.Add((r == 0 ? double.NegativeInfinity : t0 + runs[r].From * SectionHop + SectionWindow / 2, period * Math.Pow(2, (runs[r].K - SectionReach) * SectionStep)));
        return SectionBeats(hits, spans);
    }

    // A steady pulse per span (each from its start second to the next one's, near the given beat period, refined to the hits), joined
    // into one beat list; null when a span has too few hits.
    internal static TempoSections? SectionBeats(List<DrumHit> hits, List<(double From, double Period)> spans)
    {
        var t1 = hits[^1].Seconds;
        var beats = new List<double>();
        var parts = new List<(double Start, double Bpm)>();
        for (var r = 0; r < spans.Count; r++)
        {
            var from = r == 0 ? double.NegativeInfinity : spans[r].From;
            var to = r == spans.Count - 1 ? double.PositiveInfinity : spans[r + 1].From;
            var slice = hits.Where(h => h.Seconds >= from && h.Seconds < to).ToList();
            if (slice.Count < 8) return null;
            var (fine, pull) = FinePeriod(slice, spans[r].Period);
            var phase = SnapPhase(slice, fine, pull);
            double t;
            if (beats.Count == 0)
            {
                t = phase;
                while (t > slice[0].Seconds - fine * 0.25) t -= fine;
                while (t + fine <= slice[0].Seconds - fine * 0.25) t += fine;
            }
            else
            {
                var after = beats[^1] + 0.5 * fine;
                t = phase + Math.Ceiling((after - phase) / fine) * fine;
            }
            var end = r == spans.Count - 1 ? t1 + fine : to;
            parts.Add((t, 60 / fine));
            for (; t < end; t += fine) beats.Add(t);
        }
        return beats.Count < 8 ? null : new TempoSections(beats, parts);
    }

    internal const double BarSwitch = 3.0, OffMeter = 2.0, BarLikeness = 1.0, BarMargin = 10.0;

    // Every bar's first beat. The song's main bar length and downbeat unless a path that changes length somewhere scores clearly better.
    private static List<int> BarLines(double[][] features, int meter, int downbeat)
    {
        var n = features.Length;
        var uniform = new List<int>();
        for (var i = downbeat; i < Math.Max(n, downbeat + 1); i += meter) uniform.Add(i);
        if (n < 4 * meter) return uniform;
        double Down(int i) => i >= n ? 0 : 3 * features[i][12] + features[i][0] - 0.8 * features[i][4];
        double Like(int a, int len)
        {
            // Likeness of the bar starting at a and the one before it, both len beats.
            if (a - len < 0 || a + len > n) return 0;
            double dot = 0, x = 0, y = 0;
            for (var j = 0; j < len; j++)
                for (var k = 0; k < 16; k++)
                {
                    var u = features[a + j][k]; var v = features[a - len + j][k];
                    dot += u * v; x += u * u; y += v * v;
                }
            return x == 0 || y == 0 ? 0 : dot / Math.Sqrt(x * y);
        }
        double Step(int from, int len, int previous) =>
            Down(from + len) + (len == previous ? BarLikeness * Like(from + len, len) : -BarSwitch) - (len == meter ? 0 : OffMeter);

        var best = new double[n + 8];
        var from_ = new int[n + 8];
        var lenAt = new int[n + 8];
        Array.Fill(best, double.NegativeInfinity);
        for (var j = 0; j < Math.Min(meter, n); j++) { best[j] = Down(j); from_[j] = -1; lenAt[j] = meter; }
        for (var i = 0; i < n; i++)
        {
            if (double.IsNegativeInfinity(best[i])) continue;
            for (var len = 2; len <= 7 && i + len < n + 8; len++)
            {
                var s = best[i] + Step(i, len, lenAt[i]);
                if (s > best[i + len]) { best[i + len] = s; from_[i + len] = i; lenAt[i + len] = len; }
            }
        }
        var end = -1;
        for (var i = n; i < n + 8; i++) if (end < 0 || best[i] > best[end]) end = i;
        // The uniform path's own score, the same way.
        var u = Down(uniform[0]);
        for (var k = 0; k + 1 < uniform.Count; k++) u += Step(uniform[k], meter, meter);
        u += Step(uniform[^1], meter, meter);
        if (best[end] < u + BarMargin) return uniform;
        var lines = new List<int>();
        for (var i = from_[end]; i >= 0; i = from_[i]) lines.Add(i);
        lines.Reverse();
        return lines.Count == 0 ? uniform : lines;
    }

    // Each bar's tempo: the steady tempo, its section's tempo, or (a drifting beat) the bar's own pace, changed only when it moves 3% or more.
    private static List<DrumBar> BarTempos(List<(int First, int Beats)> map, List<double> beats, double? steadyBpm, List<(double Start, double Bpm)>? parts)
    {
        var result = new List<DrumBar>(map.Count);
        double running = 0;
        foreach (var (first, count) in map)
        {
            var start = beats[Math.Min(first, beats.Count - 1)];
            double bpm;
            if (steadyBpm is { } s) bpm = s;
            else if (parts is not null) bpm = parts.LastOrDefault(p => p.Start <= start + 0.05, parts[0]).Bpm;
            else
            {
                var endBeat = Math.Min(first + count, beats.Count - 1);
                var own = endBeat > first ? 60 * (endBeat - first) / (beats[endBeat] - start) : running;
                if (running == 0 || Math.Abs(own - running) / running >= 0.03) running = own;
                bpm = running;
            }
            result.Add(new DrumBar(count, Math.Round(bpm, 2), start));
        }
        return result;
    }
}
