using System.Collections.Immutable;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using TabForge.Audio.Contracts.Builtin;

namespace TabForge.Features.DrumsToTab;

// Owns: finding drum hits with the bundled network (Models/drums-onsets.onnx, TabForge's own, trained offline), run by ONNX Runtime: two log
//   spectra every 10 ms in, the chance and loudness of nine kit pieces out, and the chance of any cymbal and of any tom.
// Does not own: the older onset engine (DrumHitDetector: the Classic method, and the fallback when the network file is missing) or the beat grid (DrumGrid).
// Tests: TestDrumSeparatorLoads (self-test: the bundled network loads and answers).
internal static class DrumOnsetNet
{
    public const string ModelFile = "drums-onsets.onnx";
    private const int Rate = 44100, Size = 2048, Short = 512, Hop = 441, Bands = 84;
    private const int Window = 800, Edge = 100;          // frames read at once, and the extra context on each side
    private const double LowHz = 30, HighHz = 16000, FrameSec = Hop / (double)Rate;

    // The network's outputs in order. Its middle tom covers both middle toms (47 and 45): a kit's second tom has no fixed pitch.
    private static readonly ImmutableArray<DrumPiece> Pieces =
    [
        DrumPiece.Kick, DrumPiece.Snare, DrumPiece.HatClosed, DrumPiece.HatOpen, DrumPiece.Crash, DrumPiece.Ride, DrumPiece.TomHigh, DrumPiece.TomMid, DrumPiece.TomFloor,
    ];

    private const int Outputs = 11, AnyCymbal = 9, AnyTom = 10;   // the nine pieces, then "some cymbal" and "some tom"
    private static readonly ImmutableArray<int> Cymbals = [2, 3, 4, 5], Toms = [6, 7, 8];
    private const float SecondPiece = 0.6f;              // a second cymbal or tom in the same stroke must be this sure on its own

    public static string ModelPath => Path.Combine(AppContext.BaseDirectory, "Models", ModelFile);

    /// <summary>True when the network ships with this build.</summary>
    public static bool IsAvailable => Present.Value;
    private static readonly Lazy<bool> Present = new(() => File.Exists(ModelPath));   // shipped with the app: checked once, off the hot path

    /// <summary>The hits in <paramref name="mono"/> in time order. The network lives only for this call. Off the UI thread.</summary>
    public static List<DrumHit> Detect(float[] mono, int rate, IProgress<double>? progress, CancellationToken cancel)
    {
        var input = rate == Rate ? mono : DrumSeparator.Resample(mono, rate);
        if (input.Length < Size) return new List<DrumHit>();
        var spectra = Features(input, cancel);
        var frames = spectra.Length / (2 * Bands);
        progress?.Report(0.3);
        // ONNX Runtime's official build sends usage telemetry to Microsoft unless the app turns it off; TabForge sends nothing.
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions { EnableCpuMemArena = false, IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount - 1) };   // one core left for the window
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");   // workers sleep between steps instead of spinning
        using var session = new InferenceSession(ModelPath, options);
        // The cuts (kick, snare, any cymbal, any tom) were chosen with the weights, so they travel in the model file.
        var cuts = session.ModelMetadata.CustomMetadataMap["cuts"].Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var chance = new float[Outputs][];
        var level = new float[Pieces.Length][];
        for (var k = 0; k < Outputs; k++) chance[k] = new float[frames];
        for (var k = 0; k < Pieces.Length; k++) level[k] = new float[frames];
        for (var at = 0; at < frames; at += Window)
        {
            cancel.ThrowIfCancellationRequested();
            var from = Math.Max(0, at - Edge);
            var count = Math.Min(frames, at + Window + Edge) - from;
            var chunk = new float[2 * count * Bands];
            for (var view = 0; view < 2; view++) Array.Copy(spectra, (view * frames + from) * Bands, chunk, view * count * Bands, count * Bands);
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor("spectra", new DenseTensor<float>(chunk, new[] { 1, 2, count, Bands })) });
            var p = ((DenseTensor<float>)results.First(r => r.Name == "chance").Value).Buffer.Span;
            var v = ((DenseTensor<float>)results.First(r => r.Name == "level").Value).Buffer.Span;
            for (var t = at; t < Math.Min(frames, at + Window); t++)
            {
                for (var k = 0; k < Outputs; k++) chance[k][t] = p[(t - from) * Outputs + k];
                for (var k = 0; k < Pieces.Length; k++) level[k][t] = v[(t - from) * Pieces.Length + k];
            }
            progress?.Report(0.3 + 0.7 * Math.Min(1, (at + Window) / (double)frames));
        }
        return Collect(chance, level, cuts, input);
    }

    private readonly record struct Peak(double Seconds, int Frame, DrumPiece Piece, float Chance, float Level);

    // Kick and snare stand on their own. For cymbals and toms, whether something was struck is decided first and which one second: in a dense
    // mix a cymbal is easy to hear and hard to name, and naming first would lose it to a split vote.
    private static List<DrumHit> Collect(float[][] chance, float[][] level, float[] cuts, float[] mono)
    {
        var peaks = new List<Peak>();
        foreach (var (t, sec) in Peaks(chance[0], cuts[0])) peaks.Add(new Peak(sec, t, DrumPiece.Kick, chance[0][t], level[0][t]));
        foreach (var (t, sec) in Peaks(chance[1], cuts[1])) peaks.Add(new Peak(sec, t, DrumPiece.Snare, chance[1][t], level[1][t]));
        AddGroup(peaks, chance, level, AnyCymbal, cuts[2], Cymbals);
        AddGroup(peaks, chance, level, AnyTom, cuts[3], Toms);
        peaks.Sort((a, b) => a.Seconds.CompareTo(b.Seconds));
        NameToms(peaks, chance, mono);
        // Loudness against the piece's own typical loud hit in this recording, as the grid networks expect it (1 = typical).
        var loud = peaks.GroupBy(p => p.Piece).ToDictionary(g => g.Key, g =>
        {
            var levels = g.Select(p => p.Level).Order().ToArray();
            return Math.Max(0.05f, levels[Math.Min(levels.Length - 1, (int)(levels.Length * 0.9))]);
        });
        var hits = new List<DrumHit>(peaks.Count);
        for (var i = 0; i < peaks.Count;)
        {
            // Pieces struck together (within 15 ms) are one stroke: one time for all, as a drummer means it.
            var end = i + 1;
            while (end < peaks.Count && peaks[end].Seconds - peaks[i].Seconds <= 0.015) end++;
            double sum = 0, weight = 0;
            for (var j = i; j < end; j++) { sum += peaks[j].Chance * peaks[j].Seconds; weight += peaks[j].Chance; }
            for (; i < end; i++)
            {
                var strength = peaks[i].Level / loud[peaks[i].Piece];
                hits.Add(new DrumHit(sum / weight, peaks[i].Piece, strength, DrumTemplates.Velocity(strength)));
            }
        }
        return hits;
    }

    // Toms get their names together, by pitch.
    private static void NameToms(List<Peak> peaks, float[][] chance, float[] mono)
    {
        var at = Enumerable.Range(0, peaks.Count).Where(i => IsTom(peaks[i].Piece)).ToList();
        if (at.Count == 0) return;
        var drums = peaks.Where(p => p.Piece is DrumPiece.Kick or DrumPiece.Snare || IsTom(p.Piece)).ToList();
        var hits = at.Select(i =>
        {
            var p = peaks[i];
            var votes = Toms.Select(k => Math.Max(chance[k][p.Frame], Math.Max(chance[k][p.Frame - 1], chance[k][p.Frame + 1]))).ToArray();
            var kick = drums.Any(o => o.Piece == DrumPiece.Kick && Math.Abs(o.Seconds - p.Seconds) < 0.03);
            var next = drums.Where(o => o.Seconds > p.Seconds + 0.03).Select(o => o.Seconds - p.Seconds).DefaultIfEmpty(1).Min();
            return new DrumTomNames.Hit(p.Seconds, votes, next, kick);
        }).ToList();
        var names = DrumTomNames.Name(hits, mono, Rate);
        for (var i = 0; i < at.Count; i++) peaks[at[i]] = peaks[at[i]] with { Piece = names[i] };
        static bool IsTom(DrumPiece p) => p is DrumPiece.TomHigh or DrumPiece.TomMid or DrumPiece.TomLow or DrumPiece.TomFloor;
    }

    // Each peak of the group's own output becomes its likeliest piece, plus any other piece that is sure by itself. Never
    // both hi-hats, and never two neighbouring toms: that is one tom between two names, which NameToms settles.
    private static void AddGroup(List<Peak> peaks, float[][] chance, float[][] level, int any, float cut, ImmutableArray<int> pieces)
    {
        foreach (var (t, sec) in Peaks(chance[any], cut))
        {
            float Near(int k) => Math.Max(chance[k][t], Math.Max(chance[k][Math.Max(0, t - 1)], chance[k][Math.Min(chance[k].Length - 1, t + 1)]));
            var best = pieces.MaxBy(Near);
            foreach (var k in pieces)
                if (k == best || (Near(k) >= SecondPiece && !Alike(k, best))) peaks.Add(new Peak(sec, t, Pieces[k], k == best ? chance[any][t] : Near(k), level[k][t]));
        }
        static bool Alike(int a, int b) => Math.Abs(a - b) == 1 && (a >= Toms[0] || a + b == Cymbals[0] + Cymbals[1]);
    }

    // Local maxima at or above the cut, at most one per 30 ms, placed between frames by a parabola through the log-odds.
    private static List<(int Frame, double Seconds)> Peaks(float[] p, float cut)
    {
        static double LogOdds(float x) => Math.Log(Math.Clamp(x, 1e-6, 1 - 1e-6));
        var found = new List<(int Frame, double Seconds)>();
        for (var t = 1; t < p.Length - 1; t++)
        {
            if (p[t] < cut || p[t] < p[t - 1] || p[t] <= p[t + 1]) continue;
            double a = LogOdds(p[t - 1]), b = LogOdds(p[t]), c = LogOdds(p[t + 1]), bend = a - 2 * b + c;
            var shift = bend < 0 ? Math.Clamp(0.5 * (a - c) / bend, -0.5, 0.5) : 0;
            var peak = (t, Math.Max(0, (t + shift) * FrameSec));
            if (found.Count == 0 || t - found[^1].Frame >= 3) found.Add(peak);
            else if (p[t] > p[found[^1].Frame]) found[^1] = peak;
        }
        return found;
    }

    // Two views of the sound every 10 ms, [view, frame, band]: a 46 ms window that tells pitches apart and a 12 ms one that shows attacks, as
    // log levels in 84 bands. The recording is first scaled to its own peak level. Must match the training tool (its Features and bank).
    private static float[] Features(float[] mono, CancellationToken cancel)
    {
        var gain = 0.9f / (PeakLevel(mono) + 1e-6f);
        var frames = mono.Length / Hop + 1;
        var output = new float[2 * frames * Bands];
        var bank = Bank();
        var (wide, narrow) = (Hann(Size), Hann(Short));
        var workers = Math.Max(1, Environment.ProcessorCount - 1);
        Parallel.For(0, workers, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = workers }, worker =>
        {
            var fft = new Fft(Size);
            var (re, im) = (new float[Size], new float[Size]);
            var (long_, short_) = (new float[Size / 2 + 1], new float[Size / 2 + 1]);
            for (var t = worker; t < frames; t += workers)
            {
                if ((t & 255) == 0) cancel.ThrowIfCancellationRequested();
                // Both windows in one transform: one as the real part, the other as the imaginary part, told apart by symmetry after it.
                var start = t * Hop - Size / 2;
                for (var i = 0; i < Size; i++)
                {
                    var x = start + i >= 0 && start + i < mono.Length ? mono[start + i] * gain : 0;
                    re[i] = x * wide[i]; im[i] = x * narrow[i];
                }
                fft.Forward(re, im);
                for (var k = 0; k <= Size / 2; k++)
                {
                    var m = (Size - k) % Size;
                    float ar = re[k] + re[m], ai = im[k] - im[m], br = im[k] + im[m], bi = re[m] - re[k];
                    long_[k] = 0.5f * MathF.Sqrt(ar * ar + ai * ai); short_[k] = 0.5f * MathF.Sqrt(br * br + bi * bi);
                }
                for (var b = 0; b < Bands; b++)
                {
                    float l = 0, s = 0;
                    var (from, weights) = bank[b];
                    for (var i = 0; i < weights.Length; i++) { l += weights[i] * long_[from + i]; s += weights[i] * short_[from + i]; }
                    output[t * Bands + b] = MathF.Log10(l + 1e-5f) + 3;
                    output[(frames + t) * Bands + b] = MathF.Log10(s + 1e-5f) + 3;
                }
            }
        });
        return output;
    }

    // The level 99.95 % of the samples stay under, so one stray click does not set the scale.
    private static float PeakLevel(float[] mono)
    {
        // The bits of positive floats sort like the floats, so counting their upper and then their lower halves finds the value without a sorted copy.
        var left = (int)((mono.Length - 1) * 0.9995);
        var counts = new int[1 << 16];
        foreach (var x in mono) counts[BitConverter.SingleToInt32Bits(MathF.Abs(x)) >> 16]++;
        var high = 0;
        while (left >= counts[high]) left -= counts[high++];
        Array.Clear(counts);
        foreach (var x in mono) if (BitConverter.SingleToInt32Bits(MathF.Abs(x)) is var bits && bits >> 16 == high) counts[bits & 0xFFFF]++;
        var low = 0;
        while (left >= counts[low]) left -= counts[low++];
        return BitConverter.Int32BitsToSingle(high << 16 | low);
    }

    // A periodic Hann window of the given length, centred in the transform, summing to 1.
    private static float[] Hann(int length)
    {
        var w = new float[Size];
        for (var i = 0; i < length; i++) w[(Size - length) / 2 + i] = (float)((0.5 - 0.5 * Math.Cos(2 * Math.PI * i / length)) / (length / 2.0));
        return w;
    }

    // Triangular bands spaced evenly in pitch, never narrower than one frequency line, each summing to 1: where each starts and its weights.
    private static (int From, float[] Weights)[] Bank()
    {
        const double binHz = Rate / (double)Size;
        double Centre(int i) => LowHz * Math.Pow(HighHz / LowHz, i / (Bands + 1.0));
        var bank = new (int, float[])[Bands];
        for (var b = 0; b < Bands; b++)
        {
            double mid = Centre(b + 1), below = Math.Max(mid - Centre(b), binHz), above = Math.Max(Centre(b + 2) - mid, binHz);
            var from = Math.Max(0, (int)Math.Ceiling((mid - below) / binHz));
            var to = Math.Min(Size / 2, (int)Math.Floor((mid + above) / binHz));
            var weights = new float[to - from + 1];
            double sum = 0;
            for (var k = from; k <= to; k++) { var f = k * binHz; var w = Math.Max(0, f < mid ? 1 - (mid - f) / below : 1 - (f - mid) / above); weights[k - from] = (float)w; sum += w; }
            for (var i = 0; i < weights.Length; i++) weights[i] = (float)(weights[i] / sum);
            bank[b] = (from, weights);
        }
        return bank;
    }
}
