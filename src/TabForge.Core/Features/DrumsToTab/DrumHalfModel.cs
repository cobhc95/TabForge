namespace TabForge.Features.DrumsToTab;

// Owns: the half-beat model, a small network that scores a beat grid against the same grid moved half a beat, so a song whose beats
//   locked onto the "and"s (every bar line half a beat out) is put back on the beat. It reads, over the whole recording, how much of
//   each lane (kick, snare, hats/ride, crash) falls on each quarter of the beat, plus toms and hit counts. Trained listwise on rendered
//   tabs against the tab's own beats (work/drum-eval, modes halfdata and trainhalf). Weights: Networks/DrumHalfModel.bin.
// Does not own: building the beat grids it compares (DrumGrid).
// Tests: TestNetworksLoad (self-test: the network loads and matches its input layout).
internal static partial class DrumHalfModel
{
    public const int FeatureCount = 16 + 2;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load("DrumHalfModel", FeatureCount, 1));

    public static bool IsAvailable => Net.Value is not null;


    /// <summary>The model's input for one grid (shared with the training tool): the song's mean beat vector.</summary>
    public static float[] Features(List<DrumHit> hits, List<double> beats)
    {
        var x = new float[FeatureCount];
        var vecs = DrumBeatModel.BeatVectors(hits, beats);
        if (vecs.Length == 0) return x;
        foreach (var v in vecs) for (var k = 0; k < DrumBeatModel.PerBeat && k < FeatureCount; k++) x[k] += v[k] / vecs.Length;
        return x;
    }

    /// <summary>The grid moved half a beat: each beat to the middle of its gap, the last moved by the gap before it.</summary>
    public static List<double> Shifted(List<double> beats)
    {
        var r = new List<double>(beats.Count);
        for (var i = 0; i < beats.Count; i++)
            r.Add(i + 1 < beats.Count ? (beats[i] + beats[i + 1]) / 2 : beats[i] + (beats[i] - beats[i - 1]) / 2);
        return r;
    }

    /// <summary>The grid itself, or moved half a beat when the model prefers that by a clear margin; unchanged without a model.</summary>
    public static List<double> Choose(List<DrumHit> hits, List<double> beats)
    {
        if (Net.Value is not { } net || beats.Count < 16) return beats;
        var moved = Shifted(beats);
        var keep = net.Run(Features(hits, beats))[0];
        var move = net.Run(Features(hits, moved))[0];
        return Logit(move) - Logit(keep) > MoveLead ? moved : beats;
    }

    internal const double MoveLead = 1.0;

    private static float Logit(float p) => MathF.Log(Math.Clamp(p, 1e-6f, 1 - 1e-6f) / (1 - Math.Clamp(p, 1e-6f, 1 - 1e-6f)));
}
