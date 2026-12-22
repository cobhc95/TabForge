using System.Collections.Immutable;

namespace TabForge.Features.DrumsToTab;

// Owns: the note-length network, which writes drum hits the way people write them in tabs. For each hit (its place in the beat and bar,
//   the gaps to the hits around it, what sounds there and next) it gives how likely a tab writer would write each length: whole to
//   sixty-fourth, plain or dotted. The likeliest length that ends by the next hit is used, so a writer's habits (a crash held as a
//   quarter, a kick as an eighth and a rest) come through instead of always the longest value that fits. Trained on the drum parts of
//   tabs themselves (work/drum-eval, modes notationdata and trainnotation). Weights: Networks/DrumNotation.bin.
// Does not own: which hits there are and where they fall (DrumGrid), or writing the bars (DrumImport).
// Tests: TestNetworksLoad (self-test: the network loads and matches its input layout).
internal static partial class DrumNotation
{
    public static readonly ImmutableArray<int> Denominators = [1, 2, 4, 8, 16, 32, 64];
    public const int Classes = 14;   // each denominator plain, then dotted
    public const int FeatureCount = 14 + 2 * DrumPieces.Count;

    private static readonly Lazy<TinyNet?> Net = new(() => TinyNet.Load("DrumNotation", FeatureCount, Classes));

    public static bool IsAvailable => Net.Value is not null;

    /// <summary>A class's length in sixteenth slots.</summary>
    public static double Length(int c) => 16.0 / Denominators[c % 7] * (c >= 7 ? 1.5 : 1);

    /// <summary>The class of a written length, or -1 when it is none of them.</summary>
    public static int ClassOf(int denominator, int dots)
    {
        var i = Denominators.IndexOf(denominator);
        return i < 0 || dots > 1 ? -1 : i + 7 * dots;
    }

    /// <summary>The network's input for a hit at <paramref name="start"/> slots into a bar of <paramref name="barSlots"/>, with the previous
    /// and next hit at <paramref name="prev"/> and <paramref name="next"/> (next = bar end when it is the last), the pieces sounding
    /// there and at the next hit, and how many hits its beat and bar hold.</summary>
    public static float[] Features(double start, double prev, double next, double barSlots, IEnumerable<DrumPiece> pieces,
        IEnumerable<DrumPiece> nextPieces, int inBeat, int inBar)
    {
        var x = new float[FeatureCount];
        var gap = next - start;
        x[0] = (float)(start % 4 / 4); x[1] = (float)(start % 2 / 2); x[2] = (float)(start % 1);
        x[3] = (float)(start / barSlots);
        x[4] = (float)Math.Log2(Math.Max(0.25, gap)); x[5] = (float)Math.Min(gap, 16) / 16;
        var beatEnd = Math.Floor(start / 4 + 1e-9) * 4 + 4;
        x[6] = (float)Math.Log2(Math.Max(0.25, beatEnd - start));
        x[7] = (float)Math.Log2(Math.Max(0.25, start - prev));
        x[8] = next >= barSlots - 1e-6 ? 1 : 0;
        x[9] = (float)Math.Log2(Math.Max(0.25, barSlots - start));
        x[10] = inBeat; x[11] = inBar / 16f;
        x[12] = (float)(barSlots / 16);
        var count = 0;
        foreach (var p in pieces) { x[14 + (int)p] = 1; count++; }
        x[13] = count;
        foreach (var p in nextPieces) x[14 + DrumPieces.Count + (int)p] = 1;
        return x;
    }

    /// <summary>The likeliest written length (denominator, dots) that ends by the next hit; null without a network or when none fits.</summary>
    public static (int Denominator, int Dots)? Choose(float[] x, double gap)
    {
        if (Net.Value is not { } net) return null;
        var p = net.Run(x);
        var best = -1;
        for (var c = 0; c < Classes; c++)
            if (Length(c) <= gap + 1e-6 && (best < 0 || p[c] > p[best])) best = c;
        return best < 0 ? null : (Denominators[best % 7], best >= 7 ? 1 : 0);
    }
}
