using TabForge.Audio.Contracts.Builtin;

namespace TabForge.Features.DrumsToTab;

// Owns: telling a drums-only recording from a full song (guitars, bass, vocals present), so the window can preselect whether to
//   separate the drums first. Sustained pitched sound draws horizontal lines in a spectrogram, drums vertical ones: the share of
//   energy that is "horizontal" (median over time beats median over frequency, as in harmonic/percussive separation) is the measure.
// Does not own: the separation (DrumSeparator) or the choice itself (the person can switch it).
// Tests: none of its own.
public static class DrumMixDetector
{
    private const int Size = 2048, Hop = 1024, Span = 9;   // ~46 ms frames at 44.1 kHz, medians over 9 frames / 9 bins
    private const double MaxSeconds = 60;

    /// <summary>Harmonic share above which a recording counts as a full song (drum tracks 0.15-0.33, full Killswitch Engage songs 0.50-0.62).</summary>
    public const double FullSongShare = 0.42;

    /// <summary>True when <paramref name="mono"/> sounds like a full song rather than drums alone.</summary>
    public static bool IsFullSong(float[] mono, int rate) => HarmonicShare(mono, rate) >= FullSongShare;

    /// <summary>The share (0..1) of spectral energy in sustained, pitched components, read from up to a minute in the middle of the file.</summary>
    public static double HarmonicShare(float[] mono, int rate)
    {
        var take = (int)Math.Min(mono.Length, MaxSeconds * rate);
        var from = (mono.Length - take) / 2;
        var frames = Math.Max(0, (take - Size) / Hop + 1);
        if (frames < Span) return 0;
        var bins = Size / 2;
        var lowBin = (int)(60.0 * Size / rate);              // above rumble
        var highBin = Math.Min(bins, (int)(8000.0 * Size / rate));
        var mag = new float[frames][];
        var fft = new Fft(Size);
        var window = new float[Size];
        for (var n = 0; n < Size; n++) window[n] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * n / Size));
        var re = new float[Size];
        var im = new float[Size];
        for (var f = 0; f < frames; f++)
        {
            var at = from + f * Hop;
            for (var n = 0; n < Size; n++) { re[n] = mono[at + n] * window[n]; im[n] = 0; }
            fft.Forward(re, im);
            var m = new float[bins];
            for (var b = 0; b < bins; b++) m[b] = MathF.Sqrt(re[b] * re[b] + im[b] * im[b]);
            mag[f] = m;
        }
        double harmonic = 0, total = 0;
        var line = new float[Span];
        var half = Span / 2;
        for (var f = half; f < frames - half; f++)
        {
            for (var b = Math.Max(lowBin, half); b < Math.Min(highBin, bins - half); b++)
            {
                for (var k = 0; k < Span; k++) line[k] = mag[f - half + k][b];
                var alongTime = Median(line);
                for (var k = 0; k < Span; k++) line[k] = mag[f][b - half + k];
                var alongFreq = Median(line);
                var e = mag[f][b] * mag[f][b];
                total += e;
                if (alongTime > alongFreq) harmonic += e;
            }
        }
        return total > 0 ? harmonic / total : 0;
    }

    private static float Median(float[] values)
    {
        Array.Sort(values);
        return values[values.Length / 2];
    }
}
