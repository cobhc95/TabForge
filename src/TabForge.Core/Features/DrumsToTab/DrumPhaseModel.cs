namespace TabForge.Features.DrumsToTab;

// Owns: the bar-phase model, a small network that, for a song's bar length, scores each of the length's beats as the one bars start on.
//   It reads the whole recording: how the bar-line network's downbeat chances, crashes, kicks, snares and hi-hats fall on that beat
//   against the others, whether a tom fill ends just before it, and whether the song's first hit and first crash fall on it. Its log
//   chance is added to every beat of that phase in the bar-line path (DrumBeatModel.BarLines), so bars stop starting a beat or two late
//   when single downbeats are unclear. Trained listwise on rendered tabs (work/drum-eval, modes phasedata and trainphase).
//   Weights: Networks/DrumPhaseModel.bin.
// Does not own: the bar-line path that uses its answer (DrumBeatModel.BarLines).
// Tests: TestNetworksLoad (self-test: the network loads and matches its input layout).
internal static partial class DrumPhaseModel
{
    public const int FeatureCount = 16 + DrumMeterModel.Lengths;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load("DrumPhaseModel", FeatureCount, 1));

    public static bool IsAvailable => Net.Value is not null;

    internal const double Weight = 1.0;

    /// <summary>The model's input for bars of <paramref name="length"/> beats starting on beats ≡ <paramref name="phase"/> (shared with
    /// the training tool).</summary>
    public static float[] Features(float[][] vectors, float[] down, int length, int phase)
    {
        var n = vectors.Length;
        var x = new float[FeatureCount];
        // Mean of a per-beat signal on this phase, less its mean over all beats.
        float On(Func<int, double> f, int shift = 0)
        {
            double at = 0, all = 0; int ca = 0;
            for (var i = 0; i < n; i++)
            {
                var v = f(i); all += v;
                if (((i - shift) % length + length) % length == phase) { at += v; ca++; }
            }
            return ca == 0 || n == 0 ? 0 : (float)(at / ca - all / n);
        }
        var o = 0;
        x[o++] = On(i => i < down.Length ? down[i] : 0);
        x[o++] = On(i => vectors[i][12]);          // crash on the beat
        x[o++] = On(i => vectors[i][0]);           // kick on the beat
        x[o++] = On(i => vectors[i][4]);           // snare on the beat
        x[o++] = On(i => vectors[i][8]);           // hats / ride on the beat
        x[o++] = On(i => vectors[i][16], 1);       // toms on the beat before (a fill ending into the bar)
        x[o++] = On(i => vectors[i][17]);          // hits in the beat
        x[o++] = On(i => vectors[i][17], 1);       // hits in the beat before
        x[o++] = On(i => vectors[i][0], -1);       // kick on the beat after
        x[o++] = On(i => vectors[i][4], -1);       // snare on the beat after (a backbeat on 2)
        x[o++] = On(i => i < down.Length ? down[i] : 0, 1);    // downbeat chance one beat before (bars a beat late)
        x[o++] = On(i => i < down.Length ? down[i] : 0, -1);   // and one beat after (bars a beat early)
        var first = Array.FindIndex(vectors, v => v[17] > 0);
        x[o++] = first >= 0 && first % length == phase ? 1 : 0;
        var firstCrash = Array.FindIndex(vectors, v => v[12] > 0.3f);
        x[o++] = firstCrash >= 0 && firstCrash % length == phase ? 1 : 0;
        // Bar-to-bar likeness when bars start here (a fill sits at a bar's end, so the right phase repeats best inside bars).
        double dot = 0, a = 0, b = 0;
        for (var s = phase; s + 2 * length <= n; s += length)
            for (var j = 0; j < length - 1; j++)
                for (var k = 0; k < 16; k++) { var u = vectors[s + j][k]; var v = vectors[s + length + j][k]; dot += u * v; a += u * u; b += v * v; }
        x[o++] = a > 0 && b > 0 ? (float)(dot / Math.Sqrt(a * b)) : 0;
        x[o++] = (float)Math.Log(1 + n / (double)length);
        x[o + length - DrumBeatModel.MinBar] = 1;
        return x;
    }

    /// <summary>Per beat, the log chance (scaled by Weight) that bars of <paramref name="length"/> beats start on beats of its phase;
    /// null without a model or for lengths out of range.</summary>
    public static double[]? BeatBonus(float[][] vectors, float[] down, int length)
    {
        if (Net.Value is not { } net || length < DrumBeatModel.MinBar || length > DrumBeatModel.MaxBar || vectors.Length < 2 * length) return null;
        var scores = Enumerable.Range(0, length).Select(ph => (double)Logit(net.Run(Features(vectors, down, length, ph))[0])).ToArray();
        var top = scores.Max();
        var logSum = top + Math.Log(scores.Sum(s => Math.Exp(s - top)));
        var bonus = new double[vectors.Length];
        for (var i = 0; i < bonus.Length; i++) bonus[i] = Weight * (scores[i % length] - logSum);
        return bonus;
    }

    // TinyNet gives a sigmoid; listwise training ranks by the raw score, so undo it.
    private static float Logit(float p) => MathF.Log(Math.Clamp(p, 1e-6f, 1 - 1e-6f) / (1 - Math.Clamp(p, 1e-6f, 1 - 1e-6f)));
}
