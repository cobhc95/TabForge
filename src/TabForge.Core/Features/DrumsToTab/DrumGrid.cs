using System.Collections.Immutable;

namespace TabForge.Features.DrumsToTab;

/// <summary>One hit placed on the bar grid: bar (from 0), beat in the bar (from 0), and its place in the beat as <paramref name="Step"/> of
/// <paramref name="Division"/> (4 = sixteenths, 3 = eighth triplets, 6 = sixteenth triplets...).</summary>
public readonly record struct GridHit(int Bar, int Beat, int Step, int Division, DrumPiece Piece, int Velocity);

/// <summary>What the transcriber found: tempo, metre, the hits on the grid and the raw hits.</summary>
/// <param name="Steady">True when one tempo fits the whole recording; false when the beat drifts (the tempo is then the median).</param>
public sealed record DrumTranscription(double Bpm, int BeatsPerBar, bool Steady, int Bars, IReadOnlyList<GridHit> Notes, IReadOnlyList<DrumHit> Hits,
    double FirstBarSeconds)
{
    /// <summary>Every bar in order: its beats (quarter notes), tempo and start time. Empty when too few hits were found (then every bar is
    /// <see cref="BeatsPerBar"/> beats at <see cref="Bpm"/>).</summary>
    public IReadOnlyList<DrumBar> BarMap { get; init; } = Array.Empty<DrumBar>();

    /// <summary>The bar's beats and tempo, from the map when there is one.</summary>
    public DrumBar BarAt(int bar) => bar >= 0 && bar < BarMap.Count ? BarMap[bar] : new DrumBar(BeatsPerBar, Bpm, FirstBarSeconds + bar * BeatsPerBar * 60 / Bpm);

    /// <summary>How many times the tempo and the time signature change after the first bar.</summary>
    public int TempoChanges => Changes(b => Math.Round(b.Bpm));
    public int MeterChanges => Changes(b => b.Beats);
    private int Changes(Func<DrumBar, double> key) => BarMap.Count < 2 ? 0 : BarMap.Zip(BarMap.Skip(1), (a, b) => key(a) != key(b)).Count(c => c);
}

/// <summary>One bar of the transcription: <paramref name="Beats"/> quarter-note beats at <paramref name="Bpm"/>, starting at
/// <paramref name="StartSeconds"/> in the recording.</summary>
public readonly record struct DrumBar(int Beats, double Bpm, double StartSeconds);

/// <summary>How a recording is read: <see cref="Neural"/> uses every trained network (hits in context, bar lines); <see cref="Classic"/>
/// reads each hit on its own and places bars by fixed rules (the earlier engine, kept to compare against).</summary>
public enum DrumMethod { Neural, Classic }

// Owns: turning hit times into a beat grid: the tempo (autocorrelation, then a fine search where one steady pulse fits the hits best, the
//   tempo octave chosen by the snare back-beat), a drifting beat when no steady pulse fits (dynamic programming), the metre and the first
//   downbeat (bar-to-bar likeness and where kicks and crashes fall), and each hit's place in its beat (the simplest division that fits).
// Does not own: finding the hits (DrumHitDetector) or writing the song (DrumImport).
// Tests: none of its own.
public static partial class DrumGrid
{
    public static DrumTranscription Build(IReadOnlyList<DrumHit> hits, DrumMethod method = DrumMethod.Neural)
    {
        if (hits.Count < 4) return new DrumTranscription(120, 4, true, 0, Array.Empty<GridHit>(), hits, 0);
        var sorted = hits.OrderBy(h => h.Seconds).ToList();
        var period = CoarsePeriod(sorted);
        period = ChooseOctave(sorted, period, method == DrumMethod.Neural);
        var (fine, phase) = FinePeriod(sorted, period);
        var beats = SteadyBeats(sorted, fine, SnapPhase(sorted, fine, phase));
        var share = OnGridShare(sorted, beats);
        var steady = share >= 0.9;
        List<(double Start, double Bpm)>? sectionBpm = null;
        // Neural: when the tempo-map network finds the tempo changing, its runs (each counted again by the octave model) are the sections.
        if (method == DrumMethod.Neural && NeuralRuns(sorted) is { Count: > 1 } runs && SectionBeats(sorted, runs) is { } mapped)
        {
            beats = mapped.Beats;
            sectionBpm = mapped.Parts;
            steady = false;
            share = OnGridShare(sorted, beats);
        }
        // A song that changes tempo: one steady pulse per section, kept when it fits the hits clearly better than one pulse throughout.
        else if (Sections(sorted, fine) is { } sec && OnGridShare(sorted, sec.Beats) > share + 0.03)
        {
            beats = sec.Beats; sectionBpm = sec.Parts; steady = false; share = OnGridShare(sorted, beats);
        }
        else if (!steady)
        {
            var tracked = TrackBeats(sorted, fine);
            if (OnGridShare(sorted, tracked) > share) beats = tracked; else steady = true;
        }
        if (method == DrumMethod.Neural && steady && sectionBpm is null) beats = DrumHalfModel.Choose(sorted, beats);   // beats locked half a beat out
        var (meter, downbeat, features) = Metre(sorted, beats);
        var starts = method == DrumMethod.Neural && DrumBeatModel.BeatVectors(sorted, beats) is var vecs && DrumBeatModel.Downbeats(vecs) is { Length: > 0 } down && NeuralBarLines(vecs, down) is { Count: > 0 } lines
            ? lines : BarLines(features, meter, downbeat);
        var notes = Place(sorted, beats, starts, out var bars, out var firstBar, out var map);
        var bpm = steady ? 60 / fine : 60 / Median(beats.Zip(beats.Skip(1), (a, b) => b - a).ToList());
        var barMap = BarTempos(map, beats, steady ? 60 / fine : null, sectionBpm);
        meter = barMap.Count > 0 ? barMap.GroupBy(x => x.Beats).MaxBy(g => g.Count())!.Key : meter;
        if (barMap.Count > 0 && !steady) bpm = barMap[0].Bpm;
        return new DrumTranscription(Math.Round(bpm, 2), meter, steady && sectionBpm is null, bars, notes, sorted, firstBar) { BarMap = barMap };
    }

    // The tempo map from the networks: the tempo-map network's runs, each counted again by the octave model (null without the tempo-map network).
    internal static List<(double From, double Period)>? NeuralRuns(List<DrumHit> sorted) =>
        DrumTempoNet.Map(sorted) is { Count: > 0 } runs ? OctaveEach(sorted, runs) : null;

    // Each run's counting level (the beat, its half, double, 2:3 or 3:2) chosen again by the octave model on that run's own hits.
    private static List<(double From, double Period)> OctaveEach(List<DrumHit> hits, List<(double From, double Period)> runs)
    {
        var result = new List<(double From, double Period)>(runs.Count);
        for (var r = 0; r < runs.Count; r++)
        {
            var from = r == 0 ? double.NegativeInfinity : runs[r].From;
            var to = r == runs.Count - 1 ? double.PositiveInfinity : runs[r + 1].From;
            var slice = hits.Where(h => h.Seconds >= from && h.Seconds < to).ToList();
            result.Add((runs[r].From, slice.Count >= 16 ? ChooseOctave(slice, runs[r].Period, neural: true) : runs[r].Period));
        }
        return result;
    }

    /// <summary>The beat grid <see cref="Build"/> would use (for the training tool).</summary>
    internal static List<double> BeatsOf(IReadOnlyList<DrumHit> hits)
    {
        var sorted = hits.OrderBy(h => h.Seconds).ToList();
        var period = ChooseOctave(sorted, CoarsePeriod(sorted), neural: true);
        var (fine, phase) = FinePeriod(sorted, period);
        var beats = SteadyBeats(sorted, fine, SnapPhase(sorted, fine, phase));
        var share = OnGridShare(sorted, beats);
        if (Sections(sorted, fine) is { } sec && OnGridShare(sorted, sec.Beats) > share + 0.03) return sec.Beats;
        if (share < 0.9) { var tracked = TrackBeats(sorted, fine); if (OnGridShare(sorted, tracked) > share) return tracked; }
        return beats;
    }

    internal static double Weight(DrumHit h) => h.Piece switch
    {
        DrumPiece.Kick or DrumPiece.Snare => 1.0,
        DrumPiece.Crash => 0.8,
        _ => 0.5,
    } * Math.Min(1.5, 0.3 + h.Strength);

    // The beat period from the autocorrelation of a hit-impulse envelope, 50 to 240 BPM, with a soft preference around 120.
    internal static double CoarsePeriod(List<DrumHit> hits)
    {
        const double rate = 200;
        var length = (int)(hits[^1].Seconds * rate) + 20;
        var env = new double[length];
        foreach (var h in hits)
        {
            var c = (int)Math.Round(h.Seconds * rate);
            for (var d = -3; d <= 3; d++)
                if (c + d >= 0 && c + d < length) env[c + d] += Weight(h) * Math.Exp(-0.5 * d * d / 2.0);
        }
        var minLag = (int)(rate * 60 / 240);
        var maxLag = Math.Min(length - 1, (int)(rate * 60 / 50));
        var ac = new double[maxLag + 2];
        for (var lag = minLag / 2; lag <= maxLag + 1 && lag < length; lag++)
        {
            double s = 0;
            for (var i = 0; i + lag < length; i++) s += env[i] * env[i + lag];
            ac[lag] = s / (length - lag);
        }
        double best = -1;
        var bestLag = (int)(rate / 2);
        for (var lag = minLag; lag <= maxLag; lag++)
        {
            var half = lag / 2;
            var score = ac[lag] + 0.5 * ac[half] + 0.25 * (2 * lag <= maxLag + 1 ? ac[Math.Min(2 * lag, ac.Length - 1)] : 0);
            var bpm = 60 * rate / lag;
            score *= Math.Exp(-0.5 * Math.Pow(Math.Log2(bpm / 120) / 1.2, 2));
            if (score > best) { best = score; bestLag = lag; }
        }
        return bestLag / rate;
    }

    // The tempo octave the way tab writers choose it: among the period, its half, double and the 2:3 / 3:2 neighbours, the one a small
    // logistic model (trained on tabs and their drum renders) rates likeliest, from the tempo and how snares, kicks and cymbals fall per beat.
    internal static IReadOnlyList<double> OctaveCandidates(double period) =>
        new[] { period, period / 2, period * 2, period * 2 / 3, period * 1.5 }.Where(p => p >= 60 / 280.0 && p <= 60 / 40.0).ToList();

    /// <summary>The bar-line path with the whole-song guides: the bar-length model's prior per bar, and the bar-phase model's bonus on
    /// the beats bars of the likeliest length start on.</summary>
    internal static List<int> NeuralBarLines(float[][] vecs, float[] down)
    {
        var prior = DrumMeterModel.LogPrior(vecs, down);
        var length = prior is null ? 4 : Array.IndexOf(prior, prior.Max()) + DrumBeatModel.MinBar;
        return DrumBeatModel.BarLines(down, prior, DrumPhaseModel.BeatBonus(vecs, down, length));
    }

    internal static double ChooseOctave(List<DrumHit> hits, double period, bool neural = false)
    {
        var candidates = OctaveCandidates(period);
        var best = period;
        var bestScore = double.MinValue;
        if (neural && DrumTempoModel.IsAvailable)
        {
            var song = DrumTempoNet.SongPart(hits);
            var mean = DrumTempoNet.MeanProbs(hits);
            foreach (var p in candidates)
                if (DrumTempoModel.Score(hits, p, song, mean) is { } s && s > bestScore) { bestScore = s; best = p; }
            return best;
        }
        foreach (var p in candidates)
        {
            var f = OctaveFeatures(hits, p);
            double z = OctaveWeights[^1];
            for (var i = 0; i < f.Length; i++) z += OctaveWeights[i] * f[i];
            if (z > bestScore) { bestScore = z; best = p; }
        }
        return best;
    }

    internal const int OctaveFeatureCount = 15;
    private static readonly ImmutableArray<double> OctaveWeights =
        [-1.574, -2.223, -1.19, -1.062, -1.07, 3.807, 2.071, 1.547, 0.8273, 1.126, -0.155, -0.2614, -1.13, -0.3445, 0.4765, 0];

    internal static double[] OctaveFeatures(List<DrumHit> hits, double p)
    {
        var bpm = 60 / p;
        var beats = Math.Max(1, (hits[^1].Seconds - hits[0].Seconds) / p);
        double Rate(Func<DrumHit, bool> which) => hits.Count(which) / beats;
        var snares = hits.Where(h => h.Piece == DrumPiece.Snare && h.Strength > 0.4).Select(h => h.Seconds).ToList();
        double Gap(double target)
        {
            int hit = 0, all = 0;
            for (var i = 1; i < snares.Count; i++)
            {
                var g = (snares[i] - snares[i - 1]) / p;
                if (g > 4.5) continue;
                all++;
                if (Math.Abs(g - target) < 0.12 * target) hit++;
            }
            return all == 0 ? 0 : hit / (double)all;
        }
        // Where in the beat the hits fall (on it, on the half, on the quarters, on the thirds), measured against the phase the hits
        // themselves favour: a tempo read twice too slow puts many hits on the quarters, one twice too fast few on the beat.
        double c = 0, s = 0;
        foreach (var h in hits) { var a = 2 * Math.PI * h.Seconds / p; c += Math.Cos(a); s += Math.Sin(a); }
        var phase = Math.Atan2(s, c) / (2 * Math.PI) * p;
        double On(double at, double width, Func<DrumHit, bool>? which = null)
        {
            int n = 0, all = 0;
            foreach (var h in hits)
            {
                if (which is not null && !which(h)) continue;
                all++;
                var f = ((h.Seconds - phase) / p % 1 + 1) % 1;
                if (Math.Abs(f - at) < width || Math.Abs(f - at - 1) < width || Math.Abs(f - at + 1) < width) n++;
            }
            return all == 0 ? 0 : n / (double)all;
        }
        var l = Math.Log2(bpm / 120);
        return new[]
        {
            l, l * l, Rate(h => h.Piece == DrumPiece.Snare), Rate(h => h.Piece == DrumPiece.Kick),
            Rate(h => h.Piece is DrumPiece.HatClosed or DrumPiece.HatOpen or DrumPiece.Ride), Gap(2), Gap(1), Gap(0.5), Gap(4),
            On(0, 0.06), On(0.5, 0.06), On(0.25, 0.04) + On(0.75, 0.04), On(1 / 3.0, 0.04) + On(2 / 3.0, 0.04),
            On(0, 0.06, h => h.Piece == DrumPiece.Kick), On(0, 0.06, h => h.Piece is DrumPiece.Crash),
        };
    }

    // How tightly the hits sit on a beat / eighth / sixteenth / eighth-triplet grid of period p, and where beat 0 falls.
    internal static double CircularFit(List<DrumHit> hits, double p, out double phase)
    {
        double c4 = 0, s4 = 0, c2 = 0, s2 = 0, c1 = 0, s1 = 0, c3 = 0, s3 = 0;
        foreach (var h in hits)
        {
            var w = Weight(h);
            var a1 = 2 * Math.PI * h.Seconds / p;
            c1 += w * Math.Cos(a1); s1 += w * Math.Sin(a1);
            c2 += w * Math.Cos(2 * a1); s2 += w * Math.Sin(2 * a1);
            c4 += w * Math.Cos(4 * a1); s4 += w * Math.Sin(4 * a1);
            c3 += w * Math.Cos(3 * a1); s3 += w * Math.Sin(3 * a1);
        }
        phase = Math.Atan2(s1, c1) / (2 * Math.PI) * p;
        return Math.Sqrt(c1 * c1 + s1 * s1) + Math.Sqrt(c2 * c2 + s2 * s2) + Math.Sqrt(c4 * c4 + s4 * s4) + 0.5 * Math.Sqrt(c3 * c3 + s3 * s3);
    }

    // Circular fit: the period (within 4%) and phase where the hits sit tightest on a sixteenth and eighth-triplet grid.
    internal static (double Period, double Phase) FinePeriod(List<DrumHit> hits, double period)
    {
        double Fit(double p, out double phase) => CircularFit(hits, p, out phase);
        var best = period;
        double bestFit = -1;
        for (var step = 0; step <= 800; step++)
        {
            var p = period * (0.96 + 0.08 * step / 800);
            var f = Fit(p, out _);
            if (f > bestFit) { bestFit = f; best = p; }
        }
        var span = period * 0.0001;
        var centre = best;
        for (var step = -100; step <= 100; step++)
        {
            var p = centre + span * step / 100;
            var f = Fit(p, out _);
            if (f > bestFit) { bestFit = f; best = p; }
        }
        // A tempo that is a whole or half number of BPM within 0.05% is almost always the true one (a click or DAW tempo).
        var bpm = 60 / best;
        var round = Math.Round(bpm * 2) / 2;
        if (Math.Abs(bpm - round) / bpm < 0.0005 && Fit(60 / round, out _) >= bestFit * 0.995) best = 60 / round;
        Fit(best, out var ph);
        return (best, ph);
    }

    // The pull of all hits says roughly where the beat falls, but hits between the beats drag it early or late (by tens of milliseconds in a
    // busy song). The sixteenths (or eighth triplets, when the hits sit tighter on those) have no such pull: the beat is the one nearest to it.
    internal static double SnapPhase(List<DrumHit> hits, double period, double phase)
    {
        (double Size, double Phase) Pull(int parts)
        {
            double c = 0, s = 0;
            foreach (var h in hits) { var w = Weight(h); var a = 2 * Math.PI * parts * h.Seconds / period; c += w * Math.Cos(a); s += w * Math.Sin(a); }
            return (Math.Sqrt(c * c + s * s), Math.Atan2(s, c) / (2 * Math.PI * parts) * period);
        }
        var (four, three) = (Pull(4), Pull(3));
        var (step, fine) = four.Size >= three.Size ? (period / 4, four.Phase) : (period / 3, three.Phase);
        return fine + Math.Round((phase - fine) / step) * step;
    }

    private static List<double> SteadyBeats(List<DrumHit> hits, double period, double phase)
    {
        var first = phase;
        while (first > hits[0].Seconds - period * 0.25) first -= period;
        while (first + period <= hits[0].Seconds - period * 0.25) first += period;
        var beats = new List<double>();
        for (var t = first; t <= hits[^1].Seconds + period; t += period) beats.Add(t);
        return beats;
    }

    // Dynamic-programming beat tracker (Ellis): beats on strong hits, each gap close to the period.
    private static List<double> TrackBeats(List<DrumHit> hits, double period)
    {
        const double rate = 200;
        var length = (int)(hits[^1].Seconds * rate) + (int)(period * rate) + 2;
        var env = new double[length];
        foreach (var h in hits) { var c = (int)Math.Round(h.Seconds * rate); for (var d = -2; d <= 2; d++) if (c + d >= 0 && c + d < length) env[c + d] += Weight(h) * Math.Exp(-0.5 * d * d); }
        var p = period * rate;
        var score = new double[length];
        var back = new int[length];
        for (var t = 0; t < length; t++)
        {
            double best = 0; var from = -1;
            for (var prev = t - (int)(p * 2); prev <= t - (int)(p / 2); prev++)
            {
                if (prev < 0) continue;
                var penalty = -100 * Math.Pow(Math.Log((t - prev) / p), 2);
                if (score[prev] + penalty > best || from < 0) { best = score[prev] + penalty; from = prev; }
            }
            score[t] = env[t] + Math.Max(0, best);
            back[t] = best > 0 ? from : -1;
        }
        var end = length - 1;
        for (var t = length - (int)p; t < length; t++) if (t >= 0 && score[t] > score[end]) end = t;
        var beats = new List<double>();
        for (var t = end; t >= 0; t = back[t]) beats.Add(t / rate);
        beats.Reverse();
        while (beats[0] > hits[0].Seconds - period * 0.25) beats.Insert(0, beats[0] - period);
        while (beats[^1] < hits[^1].Seconds + period * 0.5) beats.Add(beats[^1] + period);
        return beats;
    }

    private static double OnGridShare(List<DrumHit> hits, List<double> beats)
    {
        var on = 0;
        foreach (var h in hits)
        {
            var (_, frac, len) = Locate(beats, h.Seconds);
            var err = Math.Min(Err(frac, 4), Err(frac, 3)) * len;
            if (err < 0.03) on++;
        }
        return on / (double)hits.Count;
    }

    private static double Err(double frac, int div) => Math.Abs(frac * div - Math.Round(frac * div)) / div;

    private static (int Beat, double Frac, double Length) Locate(List<double> beats, double t)
    {
        var i = beats.BinarySearch(t);
        if (i < 0) i = ~i - 1;
        i = Math.Clamp(i, 0, beats.Count - 2);
        var len = beats[i + 1] - beats[i];
        return (i, (t - beats[i]) / len, len);
    }

    // The metre is the bar length (3 or 4 beats, rarely 5, 6 or 7) at which bars sound most alike; the downbeat is where kicks and crashes
    // gather and snares do not.
    private static (int Meter, int Downbeat, double[][] Features) Metre(List<DrumHit> hits, List<double> beats)
    {
        var n = beats.Count - 1;
        var features = new double[n][];
        for (var i = 0; i < n; i++) features[i] = new double[16];
        var toms = new double[n];
        var firstStrong = -1;
        foreach (var h in hits)
        {
            var (b, frac, _) = Locate(beats, h.Seconds);
            var slot = (int)Math.Round(frac * 4);
            if (slot == 4) { b++; slot = 0; }
            if (b >= n) continue;
            var lane = h.Piece switch { DrumPiece.Kick => 0, DrumPiece.Snare => 1, DrumPiece.Crash => 3, _ => 2 };
            if (h.Piece is DrumPiece.TomHigh or DrumPiece.TomMid or DrumPiece.TomLow or DrumPiece.TomFloor) toms[b] += Math.Min(1.5, h.Strength);
            if (firstStrong < 0 && slot == 0 && h.Piece is DrumPiece.Kick or DrumPiece.Crash) firstStrong = b;
            features[b][lane * 4 + slot] += Math.Min(1.5, h.Strength);
        }
        double Similarity(int lag)
        {
            double sum = 0; var count = 0;
            for (var i = 0; i + lag < n; i++)
            {
                double dot = 0, a = 0, b = 0;
                for (var k = 0; k < 16; k++) { dot += features[i][k] * features[i + lag][k]; a += features[i][k] * features[i][k]; b += features[i + lag][k] * features[i + lag][k]; }
                if (a == 0 || b == 0) continue;
                sum += dot / Math.Sqrt(a * b); count++;
            }
            return count == 0 ? 0 : sum / count;
        }
        var meter = 4;
        var four = Similarity(4) + 0.5 * Similarity(8);
        var three = Similarity(3) + 0.5 * Similarity(6);
        if (three > four + 0.04 && Similarity(3) > Similarity(2) - 0.02) meter = 3;
        foreach (var odd in new[] { 5, 7 })
            if (Similarity(odd) + 0.5 * Similarity(2 * odd) > Math.Max(four, three) + 0.12) meter = odd;
        double DownScore(int phase)
        {
            double s = 0; var count = 0;
            for (var i = phase; i < n; i += meter)
            {
                s += 3 * features[i][12] + features[i][0] - 0.8 * features[i][4] + TomLead * (i > 0 ? toms[i - 1] - toms[i] : 0);
                count++;
            }
            // Songs and their drum parts nearly always begin on a downbeat.
            var start = firstStrong >= 0 && ((firstStrong - phase) % meter + meter) % meter == 0 ? FirstHitBonus : 0;
            return count == 0 ? 0 : s / count + start;
        }
        var downbeat = 0;
        for (var ph = 1; ph < meter; ph++) if (DownScore(ph) > DownScore(downbeat) + 1e-9) downbeat = ph;
        return (meter, downbeat, features);
    }

    // Fills lead into the downbeat (toms in the beat before it); the first kick or crash on a beat marks bar 1.
    internal const double TomLead = 0.5;
    internal const double FirstHitBonus = 0.3;

    private static readonly ImmutableArray<int> Divisions = [1, 2, 4, 3, 8, 6, 12, 16];

    // Each hit on its bar, beat and step. starts holds every bar's first beat (an index into beats), ascending.
    private static List<GridHit> Place(List<DrumHit> hits, List<double> beats, List<int> starts, out int bars, out double firstBar, out List<(int First, int Beats)> map)
    {
        // Bar 0 starts at the last bar line at or before the first hit; earlier bars of the same length are added when the hits begin first.
        var (b0, _, _) = Locate(beats, hits[0].Seconds - 0.03);
        var k0 = starts.FindLastIndex(x => x <= b0);
        if (k0 < 0)
        {
            var len0 = starts.Count > 1 ? starts[1] - starts[0] : 4;
            var first = starts[0];
            while (first > b0) first -= len0;
            if (first < 0)
            {
                var add = -first; var gap = beats[1] - beats[0];
                for (var k = 0; k < add; k++) beats.Insert(0, beats[0] - gap);
                for (var i = 0; i < starts.Count; i++) starts[i] += add;
                first = 0;
            }
            for (var x = starts[0] - len0; x >= first; x -= len0) starts.Insert(0, x);
            k0 = 0;
        }
        starts = starts.Skip(k0).ToList();
        // Bars after the last line keep the last bar's length until the beats run out.
        var tail = starts.Count > 1 ? starts[^1] - starts[^2] : 4;
        while (starts[^1] + tail < beats.Count - 1) starts.Add(starts[^1] + tail);
        firstBar = beats[starts[0]];
        map = starts.Select((x, i) => (x, (i + 1 < starts.Count ? starts[i + 1] : x + tail) - x)).ToList();
        (int Bar, int Beat) Where(int beat)
        {
            var i = starts.BinarySearch(beat);
            if (i < 0) i = ~i - 1;
            return i < 0 ? (-1, 0) : (i, beat - starts[i]);
        }
        var byBeat = new Dictionary<int, List<(DrumHit Hit, double Frac)>>();
        foreach (var h in hits)
        {
            var (b, frac, _) = Locate(beats, h.Seconds);
            if (!byBeat.TryGetValue(b, out var list)) byBeat[b] = list = new();
            list.Add((h, frac));
        }
        var placed = new Dictionary<(int, int, int, int, DrumPiece), GridHit>();
        var last = 0;
        foreach (var (beat, list) in byBeat)
        {
            var len = beats[beat + 1] - beats[beat];
            var division = 16;
            foreach (var d in Divisions)
            {
                var tol = Math.Min(0.22 / d, 0.035 / len);
                if (list.All(x => Err(x.Frac, d) <= tol)) { division = d; break; }
            }
            if (division == 16) division = list.Sum(x => Err(x.Frac, 4)) <= list.Sum(x => Err(x.Frac, 6)) ? 4 : 6;
            foreach (var (hit, frac) in list)
            {
                var step = (int)Math.Round(frac * division);
                var at = beat;
                var div = division;
                if (step >= division) { at++; step = 0; }
                var (bar, inBar) = Where(at);
                if (bar < 0) continue;
                // A step that reduces (2 of 4) is written in the coarser division so the beat's cells stay simple.
                var g = Gcd(step, div); if (step == 0) { div = 1; } else { step /= g; div /= g; }
                var key = (bar, inBar, step, div, hit.Piece);
                var note = new GridHit(bar, inBar, step, div, hit.Piece, hit.Velocity);
                if (!placed.TryGetValue(key, out var old) || old.Velocity < note.Velocity) placed[key] = note;
                last = Math.Max(last, bar);
            }
        }
        // The tab opens with the bar of the first note: a first hit a hair before its beat would otherwise leave an empty bar in front.
        var empty = placed.Count == 0 ? 0 : placed.Values.Min(n => n.Bar);
        if (empty > 0) { map.RemoveRange(0, empty); firstBar = beats[map[0].First]; }
        bars = last + 1 - empty;
        if (map.Count > bars) map.RemoveRange(bars, map.Count - bars);
        return placed.Values.Select(n => n with { Bar = n.Bar - empty }).OrderBy(n => n.Bar).ThenBy(n => n.Beat).ThenBy(n => n.Step / (double)n.Division).ThenBy(n => n.Piece).ToList();
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return Math.Max(1, a); }

    private static double Median(List<double> v) { if (v.Count == 0) return 0.5; v.Sort(); return v[v.Count / 2]; }
}
