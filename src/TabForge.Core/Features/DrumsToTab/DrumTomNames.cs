using System.Collections.Immutable;
using TabForge.Audio.Contracts.Builtin;

namespace TabForge.Features.DrumsToTab;

// Owns: which tom is which. The network knows that a tom was struck and roughly how deep it sounds; one drum still has to keep one name
//   through a song, and a higher drum the higher name. So a song's tom hits are sorted into drums by pitch, and the drums named together.
// Does not own: finding the hits (DrumOnsetNet).
// Tests: none of its own.
internal static class DrumTomNames
{
    /// <summary>A tom hit: when, how strongly the network hears a high, middle and floor tom, how long until the next drum, and whether a kick
    /// sounds with it.</summary>
    internal sealed record Hit(double Seconds, float[] Votes, double AloneSec, bool WithKick);

    private static readonly ImmutableArray<DrumPiece> Names = [DrumPiece.TomHigh, DrumPiece.TomMid, DrumPiece.TomLow, DrumPiece.TomFloor];
    private const int Size = 8192;
    private const double Skip = 0.02, Longest = 0.18, Shortest = 0.035;   // past the stick's click; long enough to tell neighbours apart
    private const double SameDrum = 0.12;                                // octaves: closer pitches are one drum
    private static readonly double MiddleTom = Math.Log2(121);           // the network hears one kind of middle tom; above this it is the first
    private const double SharedName = 1.0;                               // what two drums under one name cost, per hit of the rarer one

    /// <summary>A name for each hit, in order.</summary>
    public static DrumPiece[] Name(IReadOnlyList<Hit> hits, float[] mono, int rate)
    {
        var fft = new Fft(Size);
        var pitch = hits.Select(h => h.AloneSec - Skip >= Shortest ? Pitch(fft, mono, rate, h) : double.NaN).ToArray();
        // Under a kick the pitch is less certain, so those strokes do not make up drums unless the song has no others.
        var sure = Enumerable.Range(0, hits.Count).Where(i => !double.IsNaN(pitch[i]) && !hits[i].WithKick).ToList();
        if (sure.Count == 0) sure = Enumerable.Range(0, hits.Count).Where(i => !double.IsNaN(pitch[i])).ToList();
        var drums = Drums(sure.OrderByDescending(i => pitch[i]).ToList(), pitch);
        var names = new DrumPiece[hits.Count];
        var votes = drums.Select(d => new[] { d.Sum(i => Share(hits[i], 0)), d.Sum(i => Share(hits[i], 1)), d.Sum(i => Share(hits[i], 2)) }).ToList();
        var centre = drums.Select(d => d.Average(i => pitch[i])).ToList();
        var chosen = Choose(drums, votes, centre);
        for (var d = 0; d < drums.Count; d++) foreach (var i in drums[d]) names[i] = Names[chosen[d]];
        // Any other hit joins the drum at its pitch, or else the one whose hits the network heard most alike.
        foreach (var i in Enumerable.Range(0, hits.Count).Except(sure))
        {
            var near = centre.FindIndex(c => Math.Abs(c - pitch[i]) < SameDrum);
            var best = near >= 0 || drums.Count == 0 ? near : Enumerable.Range(0, drums.Count).MaxBy(d => Enumerable.Range(0, 3).Sum(k => Share(hits[i], k) * votes[d][k] / drums[d].Count));
            names[i] = best >= 0 ? Names[chosen[best]] : Array.IndexOf(hits[i].Votes, hits[i].Votes.Max()) switch { 0 => DrumPiece.TomHigh, 1 => DrumPiece.TomMid, _ => DrumPiece.TomFloor };
        }
        return names;
    }

    private static double Share(Hit h, int k) => h.Votes[k] / (h.Votes.Sum() + 1e-6);

    // Hits sorted by pitch, joined into drums: the closest neighbours first, until every two drums are clearly apart.
    private static List<List<int>> Drums(List<int> sorted, double[] pitch)
    {
        var drums = sorted.Select(i => new List<int> { i }).ToList();
        while (drums.Count > 1)
        {
            var at = Enumerable.Range(0, drums.Count - 1).MinBy(d => Gap(d));
            if (Gap(at) >= SameDrum && drums.Count <= 6) break;
            drums[at].AddRange(drums[at + 1]); drums.RemoveAt(at + 1);
        }
        return drums;
        double Gap(int d) => drums[d].Average(i => pitch[i]) - drums[d + 1].Average(i => pitch[i]);
    }

    // The high-to-low naming the network agrees with most; two drums share a name only when it hears them so.
    private static int[] Choose(List<List<int>> drums, List<double[]> votes, List<double> pitch)
    {
        var best = double.MinValue; var chosen = new int[drums.Count]; var now = new int[drums.Count];
        Try(0, 0, 0);
        return chosen;
        void Try(int d, int from, double sum)
        {
            if (d == drums.Count) { if (sum > best) { best = sum; now.CopyTo(chosen, 0); } return; }
            for (var n = from; n < Names.Length; n++)
            {
                now[d] = n;
                var vote = votes[d][n switch { 0 => 0, 3 => 2, _ => 1 }];
                if (n is 1 or 2 && n == 1 != pitch[d] >= MiddleTom) vote -= 0.05 * drums[d].Count;
                Try(d + 1, n, sum + vote - (d > 0 && n == from ? SharedName * Math.Min(drums[d].Count, drums[d - 1].Count) : 0));
            }
        }
    }

    // The strongest tone up to 330 Hz just after the stroke, in octaves. It must be a peak of its own: a kick's tone ends below, but its slope
    // reaches in.
    private static double Pitch(Fft fft, float[] mono, int rate, Hit h)
    {
        var m = Spectrum(fft, mono, (int)((h.Seconds + Skip) * rate), (int)(Math.Min(Longest, h.AloneSec - Skip) * rate));
        var at = 0;
        for (var k = (h.WithKick ? 75 : 60) * Size / rate; k <= 330 * Size / rate; k++)
            if (m[k] > m[k - 1] && m[k] >= m[k + 1] && m[k] > m[at]) at = k;
        if (at == 0) return double.NaN;
        double a = m[at - 1], b = m[at], c = m[at + 1], bend = a - 2 * b + c;
        return Math.Log2((at + (bend < 0 ? Math.Clamp(0.5 * (a - c) / bend, -0.5, 0.5) : 0)) * rate / Size);
    }

    private static float[] Spectrum(Fft fft, float[] mono, int start, int length)
    {
        var (re, im) = (new float[Size], new float[Size]);
        for (var i = 0; i < length; i++)
            if (start + i >= 0 && start + i < mono.Length) re[i] = mono[start + i] * (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / length));
        fft.Forward(re, im);
        var m = new float[Size / 2];
        for (var k = 1; k < m.Length; k++) m[k] = MathF.Sqrt(re[k] * re[k] + im[k] * im[k]);
        return m;
    }
}
