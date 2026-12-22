using System.Collections.Immutable;
using TabForge.Audio.Contracts.Builtin;

namespace TabForge.Features.DrumsToTab;

/// <summary>One drum hit found in a recording: when, which piece, how hard (raw strength and the MIDI velocity it maps to).</summary>
public readonly record struct DrumHit(double Seconds, DrumPiece Piece, float Strength, int Velocity);

// Owns: finding drum hits in mono audio. A log-band spectrogram; onsets from its rising energy; at each onset the newly added band energy is
//   split into kit pieces by non-negative least squares against piece spectra that start from built-in priors and adapt to the recording; the
//   high-band decay after the hit splits closed from open hi-hat and crash from ride. Strength becomes velocity against each piece's loudest hits.
// Does not own: tempo, metre or bars (DrumGrid), reading files (the caller).
// Tests: none of its own.
public static class DrumHitDetector
{
    internal const int Bands = 40;
    private const double LowHz = 30, HighHz = 16000;

    /// <summary>The band spectrogram: amplitude per frame and band, the frame rate, and the centre frequency of each band.</summary>
    internal sealed record Spectrogram(float[][] Frames, double FrameRate, double[] CentreHz, double LatencySec);

    internal static Spectrogram Analyse(float[] mono, int rate, CancellationToken cancel)
    {
        var size = rate > 32000 ? 2048 : 1024;
        var win = size / 2;                                       // a short window keeps attacks sharp; zero-padded to size for the low bands
        var hop = Math.Max(64, (int)Math.Round(rate / 200.0));    // 5 ms frames
        var edges = new double[Bands + 1];
        var top = Math.Min(HighHz, rate * 0.47);
        for (var i = 0; i <= Bands; i++) edges[i] = LowHz * Math.Pow(top / LowHz, i / (double)Bands);
        var binHz = rate / (double)size;
        var bandOf = new int[size / 2];
        for (var k = 0; k < bandOf.Length; k++)
        {
            var f = k * binHz;
            bandOf[k] = f < edges[0] || f >= edges[Bands] ? -1 : Math.Min(Bands - 1, (int)(Bands * Math.Log(f / LowHz) / Math.Log(top / LowHz)));
        }
        var counts = new int[Bands];
        foreach (var b in bandOf) if (b >= 0) counts[b]++;
        var window = new float[win];
        for (var i = 0; i < win; i++) window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (win - 1)));
        var frames = mono.Length < win ? 0 : (mono.Length - win) / hop + 1;   // integer division rounds a short file up to one frame
        var result = new float[frames][];
        var fftCount = Environment.ProcessorCount > 2 ? Environment.ProcessorCount - 1 : 1;
        Parallel.For(0, fftCount, new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = fftCount }, worker =>
        {
            var fft = new Fft(size);
            var re = new float[size];
            var im = new float[size];
            for (var t = worker; t < frames; t += fftCount)
            {
                if ((t & 255) == 0) cancel.ThrowIfCancellationRequested();
                Array.Clear(re); Array.Clear(im);
                var start = t * hop;
                for (var i = 0; i < win; i++) re[i] = mono[start + i] * window[i];
                fft.Forward(re, im);
                var row = new float[Bands];
                for (var k = 1; k < bandOf.Length; k++)
                    if (bandOf[k] is var b and >= 0) row[b] += re[k] * re[k] + im[k] * im[k];
                for (var b = 0; b < Bands; b++) row[b] = counts[b] == 0 ? 0 : MathF.Sqrt(row[b] / counts[b]);
                result[t] = row;
            }
        });
        // Bands narrower than one bin get nothing: fill them from their neighbours so templates see a smooth low end.
        for (var b = 0; b < Bands; b++)
        {
            if (counts[b] > 0) continue;
            var src = b + 1;
            while (src < Bands && counts[src] == 0) src++;
            if (src >= Bands) continue;
            foreach (var row in result) row[b] = row[src];
        }
        var centres = new double[Bands];
        for (var b = 0; b < Bands; b++) centres[b] = Math.Sqrt(edges[b] * edges[b + 1]);
        return new Spectrogram(result, rate / (double)hop, centres, win / 2.0 / rate);
    }

    // Onsets are found in three band groups (kick, body, metal) with their own thresholds, so a kick that only rises in the low bands is
    // judged against other kicks rather than against crashes that rise across the whole spectrum.
    private static readonly ImmutableArray<double> GroupTopHz = [180, 3000, double.MaxValue];

    /// <summary>The onset strength per band group and frame: the summed rise of log band energy above the last few frames.</summary>
    internal static float[][] Novelty(Spectrogram s)
    {
        // Log level against the recording's loudest band level (a 60 dB range), so the measure does not depend on the file's gain.
        var f = s.Frames;
        float top = 1e-9f;
        foreach (var row in f) foreach (var v in row) top = MathF.Max(top, v);
        var scale = 1000 / top;
        var log = new float[f.Length][];
        for (var t = 0; t < f.Length; t++) { log[t] = new float[Bands]; for (var b = 0; b < Bands; b++) log[t][b] = MathF.Log(1 + scale * f[t][b]); }
        var group = new int[Bands];
        for (var b = 0; b < Bands; b++) while (s.CentreHz[b] >= GroupTopHz[group[b]]) group[b]++;
        var n = new float[GroupTopHz.Length][];
        for (var g = 0; g < n.Length; g++) n[g] = new float[f.Length];
        for (var t = DrumTemplates.LookBack; t < f.Length; t++)
        {
            for (var b = 0; b < Bands; b++)
            {
                // Against the highest of the last few frames and the neighbouring bands: a ringing cymbal's shimmer never rises above that.
                var before = 0f;
                for (var d = 1; d <= DrumTemplates.LookBack; d++)
                    for (var nb = Math.Max(0, b - 1); nb <= Math.Min(Bands - 1, b + 1); nb++) before = MathF.Max(before, log[t - d][nb]);
                var rise = log[t][b] - before - DrumTemplates.RiseFloor;
                if (rise > 0) n[group[b]][t] += rise;
            }
        }
        return n;
    }

    /// <summary>Onset frames: local maxima of each group's novelty that stand above its local median by a margin scaled to that group's
    /// loudest onsets; onsets of different groups within 20 ms are one hit, at the earliest.</summary>
    internal static List<int> PickOnsets(float[][] novelty, double frameRate)
    {
        var all = new List<int>();
        foreach (var g in novelty) all.AddRange(PickOnsets(g, frameRate));
        all.Sort();
        var merged = new List<int>();
        var join = (int)Math.Round(frameRate * 0.02);
        foreach (var t in all) if (merged.Count == 0 || t - merged[^1] > join) merged.Add(t);
        return merged;
    }

    private static List<int> PickOnsets(float[] novelty, double frameRate)
    {
        var onsets = new List<int>();
        if (novelty.Length == 0) return onsets;
        var sorted = (float[])novelty.Clone();
        Array.Sort(sorted);
        var loud = sorted[(int)(sorted.Length * 0.995)];
        var floor = Math.Max(loud * DrumTemplates.OnsetFloor, 1e-3f);
        var near = (int)Math.Round(frameRate * 0.025);      // one hit per 25 ms
        var span = (int)Math.Round(frameRate * 0.1);
        var buffer = new List<float>(2 * span + 1);
        for (var t = 1; t < novelty.Length - 1; t++)
        {
            var v = novelty[t];
            if (v < floor) continue;
            var isPeak = true;
            for (var d = -near; d <= near && isPeak; d++)
            {
                var j = t + d;
                if (d == 0 || j < 0 || j >= novelty.Length) continue;
                if (novelty[j] > v || (novelty[j] == v && d < 0)) isPeak = false;
            }
            if (!isPeak) continue;
            buffer.Clear();
            for (var j = Math.Max(0, t - span); j <= Math.Min(novelty.Length - 1, t + span); j++) buffer.Add(novelty[j]);
            buffer.Sort();
            if (v < buffer[buffer.Count / 2] + floor) continue;
            onsets.Add(t);
        }
        return onsets;
    }

    /// <summary>The band energy a hit at frame <paramref name="t"/> adds: the peak just after it minus the level just before it.</summary>
    internal static float[] Attack(Spectrogram s, int t)
    {
        var f = s.Frames;
        var a = new float[Bands];
        var after = (int)Math.Round(s.FrameRate * 0.02);
        for (var b = 0; b < Bands; b++)
        {
            float peak = 0, before = float.MaxValue;
            for (var j = t; j <= Math.Min(f.Length - 1, t + after); j++) peak = MathF.Max(peak, f[j][b]);
            for (var j = Math.Max(0, t - 3); j < t; j++) before = MathF.Min(before, f[j][b]);
            if (before == float.MaxValue) before = 0;
            a[b] = MathF.Max(0, peak - before);
        }
        return a;
    }

    /// <summary>The share of the hit's own high-band energy that would still sound 100 ms after its peak (0 = choked or closed, near 1 =
    /// ringing), from its decay rate between the peak and the next hit, above whatever was already ringing before it.</summary>
    internal static float Decay(Spectrogram s, int t, int nextOnset) => Decay(s, t, nextOnset, FirstBandAbove(s, 5000), Bands);

    private static float Decay(Spectrogram s, int t, int nextOnset, int fromBand, int toBand)
    {
        var f = s.Frames;
        float Level(int j) { float sum = 0; for (var b = fromBand; b < toBand; b++) sum += f[j][b]; return sum; }
        var floor = t >= 2 ? Level(t - 2) : 0;
        var peakAt = t;
        float peak = 0;
        var attackEnd = Math.Min(f.Length - 1, t + (int)Math.Round(s.FrameRate * 0.02));
        for (var j = t; j <= attackEnd; j++) if (Level(j) > peak) { peak = Level(j); peakAt = j; }
        peak -= floor;
        if (peak <= 0) return 0;
        var end = Math.Min(Math.Min(f.Length - 1, t + (int)Math.Round(s.FrameRate * 0.12)), nextOnset - 2);
        if (end - peakAt < 2) return 0.5f;                  // no room before the next hit: undecided
        var rest = Math.Max(Level(end) - floor, peak * 1e-4f);
        var perSecond = Math.Log(rest / peak) / ((end - peakAt) / s.FrameRate);
        return (float)Math.Clamp(Math.Exp(perSecond * 0.1), 0, 1);
    }

    internal static int FirstBandAbove(Spectrogram s, double hz)
    {
        for (var b = 0; b < Bands; b++) if (s.CentreHz[b] >= hz) return b;
        return Bands - 1;
    }

    /// <summary>Finds the hits in <paramref name="mono"/>. <paramref name="progress"/> gets 0..1. <see cref="DrumMethod.Neural"/> uses the
    /// bundled network where it runs (Windows) and this class with its context network elsewhere; <see cref="DrumMethod.Classic"/> reads each
    /// onset on its own.</summary>
    public static List<DrumHit> Detect(float[] mono, int rate, IProgress<double>? progress = null, CancellationToken cancel = default, DrumMethod method = DrumMethod.Neural)
    {
#if WINDOWS
        if (method == DrumMethod.Neural && DrumOnsetNet.IsAvailable) return DrumOnsetNet.Detect(mono, rate, progress, cancel);
#endif
        var c = Candidates(mono, rate, progress, cancel);
        var hits = new List<DrumHit>();
        var seconds = c.Onsets.Select(o => o / c.Spec.FrameRate + c.Spec.LatencySec).ToArray();
        var chances = DrumOnsetModel.PredictAll(c.Features, seconds, context: method == DrumMethod.Neural);
        for (var i = 0; i < c.Onsets.Count; i++)
        {
            var p = chances[i];
            var sec = seconds[i];
            // One hi-hat per onset: closed or open, whichever is likelier.
            if (p[(int)DrumPiece.HatClosed] >= DrumOnsetModel.Threshold && p[(int)DrumPiece.HatOpen] >= DrumOnsetModel.Threshold)
                p[p[(int)DrumPiece.HatClosed] >= p[(int)DrumPiece.HatOpen] ? (int)DrumPiece.HatOpen : (int)DrumPiece.HatClosed] = 0;
            for (var k = 0; k < DrumPieces.Count; k++)
            {
                if (p[k] < DrumOnsetModel.CutFor((DrumPiece)k)) continue;
                var strength = c.Strength[i][k];
                hits.Add(new DrumHit(sec, (DrumPiece)k, strength, DrumTemplates.Velocity(strength)));
            }
        }
        progress?.Report(1);
        return hits;
    }

    /// <summary>Every likely onset with the features the onset model reads and each piece's strength there (1 = its typical loud hit).</summary>
    internal sealed record OnsetCandidates(Spectrogram Spec, List<int> Onsets, float[][] Features, float[][] Strength);

    /// <summary>Feature count: band shape, band level and band level before the hit (40 each), three decays, the spectral split (ten shares
    /// and its size) and the gaps to the neighbouring onsets.</summary>
    internal const int FeatureCount = 3 * Bands + 3 + DrumPieces.Count + 1 + 2 + 4 * Bands / 2 + 2 * SustainGroups;
    /// <summary>Where the gap to the next onset (log seconds) sits in the features; the training tool rebuilds onset times from it.</summary>
    internal const int NextGapIndex = 3 * Bands + 3 + DrumPieces.Count + 1 + 1;
    /// <summary>Where the attack-relative tail levels start (4 frames x Bands / 2).</summary>
    internal const int TailIndex = NextGapIndex + 1;
    internal const int TailCount = 4 * Bands / 2;
    // Top-band level 40 and 80 ms after the onset against the level just before it, in five pairs of the ten highest bands: a kick's click
    // falls back to the cymbal wash it hit into, a cymbal struck with it stays above (the attack-relative tail cannot tell these apart).
    private static readonly ImmutableArray<int> SustainFrames = [8, 16];   // two frames: FeatureCount counts 2 * SustainGroups
    private const int SustainGroups = 5;
    // Frames after the onset (5 ms each) whose band levels describe how each part of the spectrum decays.
    private static readonly ImmutableArray<int> TailFrames = [2, 4, 8, 16];

    internal static OnsetCandidates Candidates(float[] mono, int rate, IProgress<double>? progress, CancellationToken cancel)
    {
        var spec = Analyse(mono, rate, cancel);
        progress?.Report(0.3);
        var onsets = PickOnsets(Novelty(spec), spec.FrameRate);
        var n = onsets.Count;
        var f = spec.Frames;
        var raw = new float[n][];
        var before = new float[n][];
        var decays = new float[n][];
        int low = FirstBandAbove(spec, 200), mid = FirstBandAbove(spec, 800), high = FirstBandAbove(spec, 5000);
        for (var i = 0; i < n; i++)
        {
            var t = onsets[i];
            var next = i + 1 < n ? onsets[i + 1] : int.MaxValue;
            raw[i] = Attack(spec, t);
            before[i] = new float[Bands];
            for (var b = 0; b < Bands; b++)
            {
                var m = float.MaxValue;
                for (var j = Math.Max(0, t - 3); j < t; j++) m = MathF.Min(m, f[j][b]);
                before[i][b] = m == float.MaxValue ? 0 : m;
            }
            decays[i] = new[] { Decay(spec, t, next, high, Bands), Decay(spec, t, next, mid, high), Decay(spec, t, next, 0, low) };
        }
        progress?.Report(0.45);
        var shares = Split(spec, raw, cancel);
        progress?.Report(0.8);
        // Per-band and per-piece reference levels of this recording (90th percentile), so features do not depend on gain or mix.
        var bandRef = new float[Bands];
        for (var b = 0; b < Bands; b++) bandRef[b] = Percentile(raw.Select(a => a[b]), 0.9f) + 1e-9f;
        var pieceRef = new float[DrumPieces.Count];
        for (var k = 0; k < DrumPieces.Count; k++) pieceRef[k] = Percentile(shares.Select(s => s[k]).Where(x => x > 0), 0.9f) + 1e-12f;
        var shareRef = Percentile(shares.Select(s => s.Sum()), 0.9f) + 1e-12f;
        var metal = new[] { (int)DrumPiece.HatClosed, (int)DrumPiece.HatOpen, (int)DrumPiece.Crash, (int)DrumPiece.Ride };
        var metalRef = Percentile(shares.Select(s => metal.Sum(k => s[k])).Where(x => x > 0), 0.9f) + 1e-12f;
        var features = new float[n][];
        var strength = new float[n][];
        for (var i = 0; i < n; i++)
        {
            var v = new float[FeatureCount];
            var top = raw[i].Max() + 1e-12f;
            var o = 0;
            for (var b = 0; b < Bands; b++) v[o++] = MathF.Max(-9, MathF.Log(1e-4f + raw[i][b] / top));
            for (var b = 0; b < Bands; b++) v[o++] = MathF.Log(1e-3f + raw[i][b] / bandRef[b]);
            for (var b = 0; b < Bands; b++) v[o++] = MathF.Log(1e-3f + before[i][b] / bandRef[b]);
            foreach (var d in decays[i]) v[o++] = d;
            var sum = shares[i].Sum();
            for (var k = 0; k < DrumPieces.Count; k++) v[o++] = sum > 0 ? shares[i][k] / sum : 0;
            v[o++] = MathF.Log(1e-3f + sum / shareRef);
            var prev = i > 0 ? (onsets[i] - onsets[i - 1]) / spec.FrameRate : 1;
            var next = i + 1 < n ? (onsets[i + 1] - onsets[i]) / spec.FrameRate : 1;
            v[o++] = (float)Math.Log(Math.Min(prev, 1) + 0.01);
            v[o++] = (float)Math.Log(Math.Min(next, 1) + 0.01);
            foreach (var d in TailFrames)
            {
                var j = Math.Min(f.Length - 1, onsets[i] + d);
                for (var b = 0; b < Bands; b += 2)
                    v[o++] = MathF.Log(1e-3f + (f[j][b] + f[j][b + 1]) / (raw[i][b] + raw[i][b + 1] + 1e-9f));
            }
            foreach (var d in SustainFrames)
            {
                var j = Math.Min(Math.Min(f.Length - 1, onsets[i] + d), i + 1 < n ? onsets[i + 1] - 1 : int.MaxValue);
                for (var g = 0; g < SustainGroups; g++)
                {
                    var b = Bands - 2 * SustainGroups + 2 * g;
                    v[o++] = MathF.Log((f[j][b] + f[j][b + 1] + 1e-3f * (bandRef[b] + bandRef[b + 1])) / (before[i][b] + before[i][b + 1] + 1e-3f * (bandRef[b] + bandRef[b + 1])));
                }
            }
            features[i] = v;
            var st = new float[DrumPieces.Count];
            var metalShare = metal.Sum(k => shares[i][k]) / metalRef;
            for (var k = 0; k < DrumPieces.Count; k++) st[k] = metal.Contains(k) ? metalShare : shares[i][k] / pieceRef[k];
            strength[i] = st;
        }
        return new OnsetCandidates(spec, onsets, features, strength);
    }

    private static float Percentile(IEnumerable<float> values, float p)
    {
        var list = values.ToList();
        if (list.Count == 0) return 0;
        list.Sort();
        return list[Math.Min(list.Count - 1, (int)(list.Count * p))];
    }

    // Splits each onset's new energy into kit pieces: whitened spectra (each band over its average level), non-negative least squares
    // against the pieces' spectra, which adapt to the recording over a few passes. Returns each piece's share per onset.
    private static float[][] Split(Spectrogram spec, float[][] raw, CancellationToken cancel)
    {
        var mean = new double[Bands];
        foreach (var row in spec.Frames) for (var b = 0; b < Bands; b++) mean[b] += row[b];
        var loudBand = mean.Max();
        var white = mean.Select(m => (float)Math.Pow(m + loudBand * 1e-3 + 1e-12, -DrumTemplates.Whitening)).ToArray();
        var attacks = raw.Select(a => a.Select((x, b) => x * white[b]).ToArray()).ToArray();
        var templates = DrumTemplates.Fitted(spec.CentreHz);
        foreach (var t in templates) { for (var b = 0; b < Bands; b++) t[b] *= white[b]; Normalise(t); }
        var prior = templates.Select(t => (float[])t.Clone()).ToArray();
        float[][] mix = Array.Empty<float[]>();
        for (var pass = 0; pass <= DrumTemplates.AdaptPasses; pass++)
        {
            cancel.ThrowIfCancellationRequested();
            mix = Unmix(attacks, templates);
            if (pass < DrumTemplates.AdaptPasses) templates = Adapt(templates, prior, attacks, mix);
        }
        return mix.Select(m =>
        {
            var sum = new float[DrumPieces.Count];
            for (var c = 0; c < m.Length; c++) sum[(int)DrumTemplates.Measured[c].Piece] += m[c];
            return sum;
        }).ToArray();
    }

    private static float[][] Unmix(float[][] attacks, float[][] templates)
    {
        var result = new float[attacks.Length][];
        Parallel.For(0, attacks.Length, i => result[i] = Nnls.Solve(templates, attacks[i]));
        return result;
    }

    // Each piece's spectrum moves toward what it explains in the recording (one multiplicative NMF step on the spectra, with the onsets'
    // splits held), kept near its prior so a piece cannot turn into another: the kit in the recording replaces the starting spectra.
    private static float[][] Adapt(float[][] templates, float[][] prior, float[][] attacks, float[][] mix)
    {
        var k = templates.Length;
        var num = new double[k, Bands];
        var den = new double[k, Bands];
        var model = new double[Bands];
        for (var i = 0; i < attacks.Length; i++)
        {
            for (var b = 0; b < Bands; b++)
            {
                double m = 0;
                for (var j = 0; j < k; j++) m += templates[j][b] * mix[i][j];
                model[b] = m;
            }
            for (var j = 0; j < k; j++)
            {
                var h = mix[i][j];
                if (h <= 0) continue;
                for (var b = 0; b < Bands; b++) { num[j, b] += attacks[i][b] * h; den[j, b] += model[b] * h; }
            }
        }
        var next = new float[k][];
        for (var j = 0; j < k; j++)
        {
            var v = new float[Bands];
            for (var b = 0; b < Bands; b++) v[b] = den[j, b] > 0 ? (float)(templates[j][b] * num[j, b] / den[j, b]) : templates[j][b];
            Normalise(v);
            for (var b = 0; b < Bands; b++) v[b] = DrumTemplates.Adaptation * v[b] + (1 - DrumTemplates.Adaptation) * prior[j][b];
            Normalise(v);
            next[j] = v;
        }
        return next;
    }

    internal static double Energy(float[] v) { double e = 0; foreach (var x in v) e += x * x; return e; }
    internal static float Norm(float[] v) => (float)Math.Sqrt(Energy(v));
    internal static void Normalise(float[] v) { var n = Norm(v); if (n > 0) for (var i = 0; i < v.Length; i++) v[i] /= n; }
}

// Owns: non-negative least squares for a few columns (Lawson-Hanson active set), used per onset with the piece spectra as columns.
internal static class Nnls
{
    public static float[] Solve(float[][] columns, float[] target)
    {
        var k = columns.Length;
        var n = target.Length;
        var x = new double[k];
        var passive = new bool[k];
        var blocked = new bool[k];
        var w = new double[k];
        for (var iter = 0; iter < 3 * k; iter++)
        {
            Gradient(columns, target, x, w);
            var best = -1;
            double bestW = 1e-10;
            for (var j = 0; j < k; j++) if (!passive[j] && !blocked[j] && w[j] > bestW) { bestW = w[j]; best = j; }
            if (best < 0) break;
            passive[best] = true;
            // A column almost a mix of the chosen ones can come out non-positive when it enters; then it is left out of this solve
            // instead of entering and leaving forever.
            if (LeastSquares(columns, target, passive, n)[best] <= 0) { passive[best] = false; blocked[best] = true; continue; }
            for (var inner = 0; inner < 3 * k; inner++)
            {
                var z = LeastSquares(columns, target, passive, n);
                var feasible = true;
                for (var j = 0; j < k; j++) if (passive[j] && z[j] <= 0) feasible = false;
                if (feasible) { x = z; break; }
                double alpha = 1;
                for (var j = 0; j < k; j++)
                    if (passive[j] && z[j] <= 0) alpha = Math.Min(alpha, x[j] / (x[j] - z[j]));
                for (var j = 0; j < k; j++)
                {
                    x[j] += alpha * (z[j] - x[j]);
                    if (passive[j] && x[j] <= 1e-12) { passive[j] = false; x[j] = 0; }
                }
            }
        }
        var result = new float[k];
        for (var j = 0; j < k; j++) result[j] = (float)Math.Max(0, x[j]);
        return result;
    }

    private static void Gradient(float[][] a, float[] y, double[] x, double[] w)
    {
        var n = y.Length;
        var r = new double[n];
        for (var i = 0; i < n; i++)
        {
            double s = y[i];
            for (var j = 0; j < a.Length; j++) s -= a[j][i] * x[j];
            r[i] = s;
        }
        for (var j = 0; j < a.Length; j++)
        {
            double s = 0;
            for (var i = 0; i < n; i++) s += a[j][i] * r[i];
            w[j] = s;
        }
    }

    private static double[] LeastSquares(float[][] a, float[] y, bool[] passive, int n)
    {
        var idx = new List<int>();
        for (var j = 0; j < a.Length; j++) if (passive[j]) idx.Add(j);
        var m = idx.Count;
        var g = new double[m, m];
        var b = new double[m];
        for (var p = 0; p < m; p++)
        {
            for (var q = 0; q < m; q++)
            {
                double s = 0;
                for (var i = 0; i < n; i++) s += a[idx[p]][i] * a[idx[q]][i];
                g[p, q] = s;
            }
            g[p, p] += 1e-9;
            double t = 0;
            for (var i = 0; i < n; i++) t += a[idx[p]][i] * y[i];
            b[p] = t;
        }
        // Gaussian elimination with partial pivoting (m is at most the piece count).
        for (var c = 0; c < m; c++)
        {
            var pivot = c;
            for (var r = c + 1; r < m; r++) if (Math.Abs(g[r, c]) > Math.Abs(g[pivot, c])) pivot = r;
            if (pivot != c)
            {
                for (var q = 0; q < m; q++) (g[c, q], g[pivot, q]) = (g[pivot, q], g[c, q]);
                (b[c], b[pivot]) = (b[pivot], b[c]);
            }
            var d = g[c, c];
            if (Math.Abs(d) < 1e-15) continue;
            for (var r = c + 1; r < m; r++)
            {
                var f = g[r, c] / d;
                if (f == 0) continue;
                for (var q = c; q < m; q++) g[r, q] -= f * g[c, q];
                b[r] -= f * b[c];
            }
        }
        var sol = new double[m];
        for (var r = m - 1; r >= 0; r--)
        {
            var s = b[r];
            for (var q = r + 1; q < m; q++) s -= g[r, q] * sol[q];
            sol[r] = Math.Abs(g[r, r]) < 1e-15 ? 0 : s / g[r, r];
        }
        var z = new double[a.Length];
        for (var p = 0; p < m; p++) z[idx[p]] = sol[p];
        return z;
    }
}
