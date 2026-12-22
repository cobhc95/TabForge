namespace TabForge.Features.DrumsToTab;

// Owns: the tempo-octave model, a small network trained offline on rendered tab drum parts (work/drum-eval, modes tempodata and
//   traintempo). For each candidate beat (the detected pulse, its half, double, 2:3 and 3:2) it reads how the drums lay out on that beat:
//   the earlier hand-made measures, the average beat and the average pair of beats (what falls on each sixteenth, by lane), and the tempo.
//   It gives how likely a tab writer would count that beat; the likeliest wins. Weights: Networks/DrumTempoModel.bin.
// Does not own: finding the pulse it is given (DrumGrid).
// Tests: TestNetworksLoad (self-test: the network loads and matches its input layout).
internal static partial class DrumTempoModel
{
    public const int FeatureCount = DrumGrid.OctaveFeatureCount + 3 * DrumBeatModel.PerBeat + 1;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load("DrumTempoModel", FeatureCount, 1));

    public static bool IsAvailable => Net.Value is not null;

    /// <summary>The model's input for beat period <paramref name="period"/> (shared with the training tool).</summary>
    public static float[] Features(List<DrumHit> hits, double period) => Features(hits, period, DrumTempoNet.SongPart(hits), DrumTempoNet.MeanProbs(hits));

    /// <summary>As above, with the tempo network's whole-song gram and average answer already worked out (they do not depend on the period).</summary>
    public static float[] Features(List<DrumHit> hits, double period, float[] song, float[]? mean)
    {
        var x = new float[FeatureCount];
        var o = 0;
        foreach (var v in DrumGrid.OctaveFeatures(hits, period)) x[o++] = (float)v;
        var (fine, phase) = DrumGrid.FinePeriod(hits, period);
        var beats = new List<double>();
        var first = phase;
        while (first > hits[0].Seconds - fine * 0.25) first -= fine;
        while (first + fine <= hits[0].Seconds - fine * 0.25) first += fine;
        for (var t = first; t <= hits[^1].Seconds + fine; t += fine) beats.Add(t);
        var vectors = DrumBeatModel.BeatVectors(hits, beats);
        // The average beat, then the average of even and odd beats (a back-beat shows as a difference between them).
        for (var part = 0; part < 3; part++)
        {
            var sum = new float[DrumBeatModel.PerBeat];
            var count = 0;
            for (var i = 0; i < vectors.Length; i++)
            {
                if (part == 1 && i % 2 != 0 || part == 2 && i % 2 != 1) continue;
                for (var k = 0; k < sum.Length; k++) sum[k] += vectors[i][k];
                count++;
            }
            for (var k = 0; k < sum.Length; k++) x[o++] = count == 0 ? 0 : sum[k] / count;
        }
        x[o] = (float)Math.Log2(60 / fine / 120);
        return x;
    }

    /// <summary>How likely a tab would count <paramref name="period"/> as its beat; null without a model.</summary>
    public static double? Score(List<DrumHit> hits, double period, float[] song, float[]? mean) => Net.Value is { } net ? net.Run(Features(hits, period, song, mean))[0] : null;

    internal static double? ScoreFeatures(float[] x) => Net.Value is { } net ? net.Run(x)[0] : null;
}
