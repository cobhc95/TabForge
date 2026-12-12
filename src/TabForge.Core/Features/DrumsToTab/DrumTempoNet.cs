namespace TabForge.Features.DrumsToTab;

// Owns: the tempo-map network. Every few seconds of a recording it reads how well the drum hits sit on a pulse at each of Bins tempos
//   (40 to 280 BPM, 24 steps an octave), lane by lane (kick, snare, hats and cymbals, toms), near that moment, in a wider stretch around
//   it and over the whole song, and gives per tempo how likely a tab writer counts that beat there. A path through those answers (one
//   tempo per moment, changing only when the answers clearly ask) is the song's tempo map. Trained offline on rendered tabs, with drift,
//   loose timing and tempo changes added (work/drum-eval, modes tempomapdata and traintempomap). Weights: DrumTempoNet.Weights.cs.
internal static partial class DrumTempoNet
{
    public const int Bins = 68;
    public const double LowBpm = 40, StepsPerOctave = 24;
    public const int Lanes = 4;
    public const double Hop = 4, Near = 4, Wide = 12;

    /// <summary>Inputs: the near, wide and whole-song grams (Lanes × Bins each, then per tempo how far apart kick and snare sit in the
    /// beat: 1 together, -1 half a beat apart, as a back-beat counted at half its pulse shows) and the hits per second there (log).</summary>
    public const int PerGram = (Lanes + 1) * Bins;
    public const int FeatureCount = 3 * PerGram + 3;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load(Packed, FeatureCount, Bins));

    public static bool IsAvailable => Net.Value is not null;

    public static double Bpm(double bin) => LowBpm * Math.Pow(2, bin / StepsPerOctave);
    public static double Bin(double bpm) => Math.Log2(bpm / LowBpm) * StepsPerOctave;

    private static int Lane(DrumPiece p) => p switch
    {
        DrumPiece.Kick => 0,
        DrumPiece.Snare => 1,
        DrumPiece.TomHigh or DrumPiece.TomMid or DrumPiece.TomLow or DrumPiece.TomFloor => 3,
        _ => 2,
    };

    /// <summary>Per lane and tempo, how tightly the hits from <paramref name="lo"/> to <paramref name="hi"/> (indices) sit on that pulse
    /// and its eighths and sixteenths (0 none, 1 all exactly), into <paramref name="x"/> from <paramref name="o"/>.</summary>
    private static void Gram(List<DrumHit> hits, int lo, int hi, float[] x, int o)
    {
        var total = new double[Lanes];
        for (var i = lo; i < hi; i++) total[Lane(hits[i].Piece)] += Weight(hits[i]);
        for (var b = 0; b < Bins; b++)
        {
            var p = 60 / Bpm(b);
            var c = new double[Lanes, 3];
            var s = new double[Lanes, 3];
            for (var i = lo; i < hi; i++)
            {
                var h = hits[i];
                var l = Lane(h.Piece);
                var w = Weight(h);
                var a = 2 * Math.PI * h.Seconds / p;
                c[l, 0] += w * Math.Cos(a); s[l, 0] += w * Math.Sin(a);
                c[l, 1] += w * Math.Cos(2 * a); s[l, 1] += w * Math.Sin(2 * a);
                c[l, 2] += w * Math.Cos(4 * a); s[l, 2] += w * Math.Sin(4 * a);
            }
            for (var l = 0; l < Lanes; l++)
            {
                if (total[l] <= 0) { x[o + l * Bins + b] = 0; continue; }
                double r = 0;
                for (var m = 0; m < 3; m++) r += Math.Sqrt(c[l, m] * c[l, m] + s[l, m] * s[l, m]);
                x[o + l * Bins + b] = (float)(r / (3 * total[l]));
            }
            // Kick against snare: the cosine of their phase gap on this pulse, scaled by how clearly each keeps it.
            var rk = Math.Sqrt(c[0, 0] * c[0, 0] + s[0, 0] * s[0, 0]); var rs = Math.Sqrt(c[1, 0] * c[1, 0] + s[1, 0] * s[1, 0]);
            x[o + Lanes * Bins + b] = rk <= 0 || rs <= 0 || total[0] <= 0 || total[1] <= 0 ? 0
                : (float)((c[0, 0] * c[1, 0] + s[0, 0] * s[1, 0]) / (rk * rs) * Math.Min(rk / total[0], rs / total[1]));
        }
    }

    private static double Weight(DrumHit h) => Math.Min(1.5, 0.3 + h.Strength);

    /// <summary>The moments the network reads, every Hop seconds from the first hit.</summary>
    public static double[] Moments(List<DrumHit> hits)
    {
        var list = new List<double>();
        for (var t = hits[0].Seconds + Hop / 2; t <= hits[^1].Seconds; t += Hop) list.Add(t);
        if (list.Count == 0) list.Add((hits[0].Seconds + hits[^1].Seconds) / 2);
        return list.ToArray();
    }

    /// <summary>The network's input at time <paramref name="t"/> (hits sorted by time; shared with the training tool).
    /// <paramref name="song"/> is the whole-song part, the same for every moment (from SongPart).</summary>
    public static float[] Features(List<DrumHit> hits, double t, float[] song)
    {
        var x = new float[FeatureCount];
        var o = 0;
        foreach (var half in new[] { Near, Wide })
        {
            var lo = Lower(hits, t - half);
            var hi = Lower(hits, t + half);
            Gram(hits, lo, hi, x, o);
            o += PerGram;
            x[FeatureCount - 3 + (half == Near ? 0 : 1)] = (float)Math.Log((hi - lo) / (2 * half) + 0.1);
        }
        Array.Copy(song, 0, x, o, song.Length);
        x[FeatureCount - 1] = song.Length > 0 ? (float)Math.Log(hits.Count / Math.Max(1, hits[^1].Seconds - hits[0].Seconds) + 0.1) : 0;
        return x;
    }

    public static float[] SongPart(List<DrumHit> hits)
    {
        var x = new float[PerGram];
        Gram(hits, 0, hits.Count, x, 0);
        return x;
    }

    private static int Lower(List<DrumHit> hits, double t)
    {
        int a = 0, b = hits.Count;
        while (a < b) { var m = (a + b) / 2; if (hits[m].Seconds < t) a = m + 1; else b = m; }
        return a;
    }

    /// <summary>The network's answer averaged over the recording's moments (per tempo bin), or null without a network.</summary>
    public static float[]? MeanProbs(List<DrumHit> hits)
    {
        if (Net.Value is not { } net || hits.Count < 8) return null;
        var song = SongPart(hits);
        var mean = new float[Bins];
        var moments = Moments(hits);
        foreach (var m in moments) { var p = net.Run(Features(hits, m, song)); for (var k = 0; k < Bins; k++) mean[k] += p[k] / moments.Length; }
        return mean;
    }

    /// <summary>What the octave model reads about beat <paramref name="period"/> from the tempo view: the whole-song gram per lane at that
    /// tempo, at its double and at its half, and the network's average belief in it (0 for each when out of range or no network).</summary>
    public const int OctaveInputs = 3 * (Lanes + 1) + 1;
    public static float[] OctaveView(float[] song, float[]? mean, double period)
    {
        var x = new float[OctaveInputs];
        var o = 0;
        foreach (var f in new[] { 1.0, 2.0, 0.5 })
        {
            var b = (int)Math.Round(Bin(60 / period * f));
            for (var l = 0; l <= Lanes; l++) x[o++] = b >= 0 && b < Bins ? song[l * Bins + b] : 0;
        }
        var c = (int)Math.Round(Bin(60 / period));
        if (mean is not null && c >= 0 && c < Bins) x[o] = Math.Max(mean[c], Math.Max(c > 0 ? mean[c - 1] : 0, c + 1 < Bins ? mean[c + 1] : 0));
        return x;
    }

    internal const double SwitchCost = 6;

    /// <summary>The tempo map: runs of one tempo as (from second, beat period), the first from the start; null without a network.</summary>
    public static List<(double From, double Period)>? Map(List<DrumHit> hits)
    {
        if (Net.Value is not { } net || hits.Count < 8) return null;
        var song = SongPart(hits);
        var moments = Moments(hits);
        var n = moments.Length;
        var logp = new double[n][];
        for (var i = 0; i < n; i++)
        {
            var p = net.Run(Features(hits, moments[i], song));
            logp[i] = p.Select(v => Math.Log(Math.Max(1e-6, v))).ToArray();
        }
        // Viterbi over tempo bins: a step to a neighbouring bin is cheap (drift), any other change costs SwitchCost.
        var score = (double[])logp[0].Clone();
        var back = new int[n][];
        for (var i = 1; i < n; i++)
        {
            var best = 0;
            for (var k = 1; k < Bins; k++) if (score[k] > score[best]) best = k;
            var next = new double[Bins];
            back[i] = new int[Bins];
            for (var k = 0; k < Bins; k++)
            {
                var from = k; var s = score[k];
                for (var d = -1; d <= 1; d += 2)
                    if (k + d >= 0 && k + d < Bins && score[k + d] - 1 > s) { s = score[k + d] - 1; from = k + d; }
                if (score[best] - SwitchCost > s) { s = score[best] - SwitchCost; from = best; }
                next[k] = s + logp[i][k]; back[i][k] = from;
            }
            score = next;
        }
        var path = new int[n];
        for (var k = 1; k < Bins; k++) if (score[k] > score[path[n - 1]]) path[n - 1] = k;
        for (var i = n - 1; i > 0; i--) path[i - 1] = back[i][path[i]];
        // Runs: neighbouring bins (drift) stay one run; a jump of two or more bins starts a new one, at the midpoint between moments.
        var runs = new List<(double From, double Period)>();
        var start = 0;
        for (var i = 1; i <= n; i++)
        {
            if (i < n && Math.Abs(path[i] - path[start]) <= 1) continue;
            var bins = path[start..i].Average();
            runs.Add((start == 0 ? double.NegativeInfinity : (moments[start - 1] + moments[start]) / 2, 60 / Bpm(bins)));
            start = i;
        }
        return runs;
    }
}
