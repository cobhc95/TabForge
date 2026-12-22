namespace TabForge.Features.DrumsToTab;

// Owns: the bar-length model, a small network that reads a whole recording on its beat grid and gives, per bar length (MinBar to
//   MaxBar beats), how likely the song's bars are that long. It reads how alike the beats are a given number of beats apart (a drum
//   pattern repeats every bar), how sharply the bar-line network's downbeat chances fall at one place in every so many beats, and how
//   crashes and kicks line up that way. The bar-line path (DrumBeatModel.BarLines) adds it for every bar, so soft downbeat chances no
//   longer let six- or seven-beat bars win in a song played in four. Trained on rendered tabs, labelled with the tab's most common bar
//   length (work/drum-eval, modes meterdata and trainmeter). Weights: Networks/DrumMeterModel.bin.
// Does not own: the bar-line path that uses its answer (DrumBeatModel.BarLines).
// Tests: TestNetworksLoad (self-test: the network loads and matches its input layout).
internal static partial class DrumMeterModel
{
    public const int Lengths = DrumBeatModel.MaxBar - DrumBeatModel.MinBar + 1;
    public const int FeatureCount = 8 + 4 * Lengths;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load("DrumMeterModel", FeatureCount, Lengths));

    public static bool IsAvailable => Net.Value is not null;

    internal const double Weight = 1.0;

    /// <summary>The model's input (shared with the training tool) from the beat vectors and the bar-line network's downbeat chances.</summary>
    public static float[] Features(float[][] vectors, float[] down)
    {
        var x = new float[FeatureCount];
        var n = vectors.Length;
        // Likeness of beats lag apart, lags 1 to 8 (cosine over the 16 lane slots).
        for (var lag = 1; lag <= 8; lag++)
        {
            double dot = 0, a = 0, b = 0;
            for (var i = 0; i + lag < n; i++)
                for (var k = 0; k < 16; k++) { var u = vectors[i][k]; var v = vectors[i + lag][k]; dot += u * v; a += u * u; b += v * v; }
            x[lag - 1] = a == 0 || b == 0 ? 0 : (float)(dot / Math.Sqrt(a * b));
        }
        var o = 8;
        for (var len = DrumBeatModel.MinBar; len <= DrumBeatModel.MaxBar; len++)
        {
            // For this length, the phase where each signal stands out most: its mean there less its mean elsewhere.
            float Contrast(Func<int, double> f)
            {
                double bestC = 0;
                for (var ph = 0; ph < len; ph++)
                {
                    double on = 0, off = 0; int c1 = 0, c2 = 0;
                    for (var i = 0; i < n; i++) if (i % len == ph) { on += f(i); c1++; } else { off += f(i); c2++; }
                    bestC = Math.Max(bestC, on / Math.Max(1, c1) - off / Math.Max(1, c2));
                }
                return (float)bestC;
            }
            x[o++] = Contrast(i => i < down.Length ? down[i] : 0);
            x[o++] = Contrast(i => vectors[i][12]);   // crash on the beat
            x[o++] = Contrast(i => vectors[i][0]);    // kick on the beat
            // Likeness of whole bars of this length to the next one (pattern repeats per bar), best phase.
            double bestLike = 0;
            for (var ph = 0; ph < len; ph++)
            {
                double dot = 0, a = 0, b = 0;
                for (var s = ph; s + 2 * len <= n; s += len)
                    for (var j = 0; j < len; j++)
                        for (var k = 0; k < 16; k++) { var u = vectors[s + j][k]; var v = vectors[s + len + j][k]; dot += u * v; a += u * u; b += v * v; }
                if (a > 0 && b > 0) bestLike = Math.Max(bestLike, dot / Math.Sqrt(a * b));
            }
            x[o++] = (float)bestLike;
        }
        return x;
    }

    /// <summary>Per bar length (index 0 = MinBar), the log of the model's chance, scaled by Weight; null without a model.</summary>
    public static double[]? LogPrior(float[][] vectors, float[] down)
    {
        if (Net.Value is not { } net || vectors.Length < 8) return null;
        var p = net.Run(Features(vectors, down));
        return p.Select(v => Weight * Math.Log(Math.Clamp(v, 1e-4, 1))).ToArray();
    }
}
