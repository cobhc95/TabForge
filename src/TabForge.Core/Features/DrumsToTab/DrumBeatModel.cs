namespace TabForge.Features.DrumsToTab;

// Owns: the bar-line model, a small network trained offline on rendered tab drum parts (work/drum-eval, modes beatdata and trainbeat).
//   It reads the hits around one beat (what plays on each sixteenth of the beats before and after it) and gives how likely that beat starts
//   a bar. A path over the beats then places bar lines where the model is confident, letting a bar change length only where that pays clearly
//   (a 3/4 or 5/4 bar inside 4/4), so time-signature changes come from the drums, not from a fixed rule. Weights: Networks/DrumBeatModel.bin.
// Does not own: the beats it reads (DrumGrid) or finding hits (DrumHitDetector, DrumOnsetNet).
// Tests: TestNetworksLoad (self-test: the network loads and matches its input layout).
internal static partial class DrumBeatModel
{
    /// <summary>Beats the model sees on each side of the beat it judges.</summary>
    public const int Reach = 8;
    public const int PerBeat = 18;
    public const int FeatureCount = (2 * Reach + 1) * PerBeat;
    public const int MinBar = 2, MaxBar = 7;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load("DrumBeatModel", FeatureCount, 1));

    public static bool IsAvailable => Net.Value is not null;

    /// <summary>Per beat (beats[i] to beats[i + 1]): what plays on each sixteenth, by lane (kick, snare, hats and others, crash), the toms
    /// and the number of hits, scaled by the recording's typical beat so loud and quiet recordings read alike.</summary>
    public static float[][] BeatVectors(List<DrumHit> hits, List<double> beats)
    {
        var n = Math.Max(0, beats.Count - 1);
        var v = new float[n][];
        for (var i = 0; i < n; i++) v[i] = new float[PerBeat];
        foreach (var h in hits)
        {
            var b = beats.BinarySearch(h.Seconds);
            if (b < 0) b = ~b - 1;
            if (b < 0 || b >= n) continue;
            var frac = (h.Seconds - beats[b]) / (beats[b + 1] - beats[b]);
            var slot = (int)Math.Round(frac * 4);
            if (slot == 4) { b++; slot = 0; if (b >= n) continue; }
            var lane = h.Piece switch { DrumPiece.Kick => 0, DrumPiece.Snare => 1, DrumPiece.Crash => 3, _ => 2 };
            var s = (float)Math.Min(1.5, h.Strength);
            v[b][lane * 4 + slot] += s;
            if (h.Piece is DrumPiece.TomHigh or DrumPiece.TomMid or DrumPiece.TomLow or DrumPiece.TomFloor) v[b][16] += s;
            v[b][17] += 1;
        }
        var sums = v.Select(x => x.Take(16).Sum()).Where(x => x > 0).OrderBy(x => x).ToList();
        var typical = sums.Count == 0 ? 1 : Math.Max(1e-3f, sums[sums.Count / 2]);
        foreach (var x in v) for (var k = 0; k < 17; k++) x[k] /= typical;
        return v;
    }

    /// <summary>The model's input for beat <paramref name="i"/> (shared with the training tool): the beat vectors from Reach before to
    /// Reach after, zero beyond the recording.</summary>
    public static float[] Window(float[][] vectors, int i)
    {
        var x = new float[FeatureCount];
        for (var d = -Reach; d <= Reach; d++)
        {
            var j = i + d;
            if (j < 0 || j >= vectors.Length) continue;
            Array.Copy(vectors[j], 0, x, (d + Reach) * PerBeat, PerBeat);
        }
        return x;
    }

    /// <summary>Per beat, the chance it starts a bar; null without a model.</summary>
    public static float[]? Downbeats(float[][] vectors)
    {
        if (Net.Value is not { } net) return null;
        return Enumerable.Range(0, vectors.Length).Select(i => net.Run(Window(vectors, i))[0]).ToArray();
    }

    /// <summary>Cost of a bar changing length (in log-chance units): high enough that one doubtful beat never splits a bar.</summary>
    internal const double ChangeCost = 25;

    /// <summary>Every bar's first beat: the path through the beats that best explains the model's chances, bars of MinBar to MaxBar beats,
    /// paying <see cref="ChangeCost"/> each time the bar length changes.</summary>
    public static List<int> BarLines(float[] down, double[]? lengthPrior = null, double[]? beatBonus = null)
    {
        var n = down.Length;
        var on = down.Select((p, i) => Math.Log(Math.Clamp(p, 1e-4, 1 - 1e-4)) + (beatBonus is { } bb && i < bb.Length ? bb[i] : 0)).ToArray();
        var off = down.Select(p => Math.Log(Math.Clamp(1 - p, 1e-4, 1 - 1e-4))).ToArray();
        var offSum = new double[n + 1];
        for (var i = 0; i < n; i++) offSum[i + 1] = offSum[i] + off[i];
        double Inside(int from, int to) => offSum[Math.Min(to, n)] - offSum[Math.Min(from, n)];   // beats from..to-1 not starting a bar
        const int lengths = MaxBar - MinBar + 1;
        // best[i, L]: the best score with a bar starting at beat i whose previous bar was L beats (L index; lengths = "first bar").
        var best = new double[n + MaxBar + 1, lengths + 1];
        var from = new (int Beat, int Len)[n + MaxBar + 1, lengths + 1];
        for (var i = 0; i < best.GetLength(0); i++) for (var l = 0; l <= lengths; l++) best[i, l] = double.NegativeInfinity;
        // The first bar line falls within the first MaxBar beats; the beats before it are a pickup.
        for (var i = 0; i < Math.Min(MaxBar, n); i++) { best[i, lengths] = Inside(0, i) + on[i]; from[i, lengths] = (-1, -1); }
        for (var i = 0; i < n; i++)
            for (var prev = 0; prev <= lengths; prev++)
            {
                if (double.IsNegativeInfinity(best[i, prev])) continue;
                for (var l = 0; l < lengths; l++)
                {
                    var len = l + MinBar;
                    var next = i + len;
                    var s = best[i, prev] + Inside(i + 1, next) + (next < n ? on[next] : 0) - (prev != lengths && prev != l ? ChangeCost : 0) + (lengthPrior?[l] ?? 0);
                    if (s > best[next, l]) { best[next, l] = s; from[next, l] = (i, prev); }
                }
            }
        // The last bar line is the last one at or before the end; the bar after it runs out.
        double top = double.NegativeInfinity; (int Beat, int Len) end = (0, lengths);
        for (var i = Math.Max(0, n - MaxBar + 1); i < Math.Min(best.GetLength(0), n + MaxBar); i++)
            for (var l = 0; l <= lengths; l++)
                if (i >= n && best[i, l] > top) { top = best[i, l]; end = (i, l); }
        var lines = new List<int>();
        for (var at = end; at.Beat >= 0;)
        {
            var back = from[at.Beat, at.Len];
            if (back.Beat < 0) { if (at.Beat < n) lines.Add(at.Beat); break; }
            lines.Add(back.Beat);
            at = back;
        }
        lines.Reverse();
        return lines.Distinct().Where(x => x < n).ToList();
    }
}
