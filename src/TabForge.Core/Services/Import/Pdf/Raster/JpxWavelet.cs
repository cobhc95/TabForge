namespace TabForge.Services.Import;

// Owns: the inverse discrete wavelet transforms of JPEG 2000 (Annex F): reversible 5/3 and irreversible 9/7 by lifting, rows then columns,
//   with periodic symmetric extension and the parity of each resolution's origin.
// Does not own: the coefficients (JpxBlockDecoder) or which resolutions are kept (JpxPackets).
// Tests: JpxDecoderTests.
/// <summary>Inverse wavelet of one tile-component plane laid out Mallat style (LL, then HL, LH, HH of each level).</summary>
internal static class JpxWavelet
{
    private const float Alpha = -1.586134342059924f, Beta = -0.052980118572961f, Gamma = 0.882911075530934f, Delta = 0.443506852043971f;
    private const float K = 1.230174104914001f;

    /// <summary>
    /// Rebuilds resolution <c>bounds.Length - 1</c> in place. <paramref name="bounds"/> holds each resolution's area on the component grid,
    /// lowest first; the plane's row stride is <paramref name="stride"/>.
    /// </summary>
    public static void Inverse(float[] plane, int stride, (int X0, int Y0, int X1, int Y1)[] bounds, bool reversible, Action? check)
    {
        var top = bounds.Length - 1;
        if (top <= 0) return;
        var line = new float[Math.Max(bounds[top].X1 - bounds[top].X0, bounds[top].Y1 - bounds[top].Y0) + 16];
        for (var r = 1; r <= top; r++)
        {
            check?.Invoke();
            var (x0, y0, x1, y1) = bounds[r];
            int lowWidth = bounds[r - 1].X1 - bounds[r - 1].X0, lowHeight = bounds[r - 1].Y1 - bounds[r - 1].Y0;
            for (var y = 0; y < y1 - y0; y++) Line(plane, y * stride, 1, x1 - x0, lowWidth, x0, reversible, line);
            for (var x = 0; x < x1 - x0; x++) Line(plane, x, stride, y1 - y0, lowHeight, y0, reversible, line);
        }
    }

    /// <summary>
    /// One row or column of <paramref name="n"/> samples starting at grid coordinate <paramref name="i0"/>: <paramref name="low"/> low-pass
    /// samples then the high-pass ones, rebuilt into natural order (F.3.6/F.3.7).
    /// </summary>
    private static void Line(float[] p, int start, int step, int n, int low, int i0, bool reversible, float[] buffer)
    {
        if (n <= 0) return;
        if (n == 1)
        {
            if ((i0 & 1) != 0) p[start] /= 2;
            return;
        }
        var origin = 4 + (i0 & 1);   // keeps a buffer index's parity equal to its grid coordinate's
        int lowStart = (i0 + 1) >> 1, highStart = i0 >> 1;
        for (var j = 0; j < n; j++)
        {
            var k = i0 + j;
            var m = (k & 1) == 0 ? (k >> 1) - lowStart : low + (k >> 1) - highStart;
            buffer[origin + j] = p[start + m * step];
        }
        int period = 2 * (n - 1), length = origin + n + 5;
        for (var j = 0; j < length; j = j == origin - 1 ? origin + n : j + 1)
        {
            var t = ((j - origin) % period + period) % period;
            buffer[j] = buffer[origin + (t >= n ? period - t : t)];
        }
        if (reversible)
        {
            for (var j = Even(origin - 1); j <= origin + n; j += 2) buffer[j] -= MathF.Floor((buffer[j - 1] + buffer[j + 1] + 2) * 0.25f);
            for (var j = Odd(origin); j < origin + n; j += 2) buffer[j] += MathF.Floor((buffer[j - 1] + buffer[j + 1]) * 0.5f);
        }
        else
        {
            for (var j = 0; j < length; j++) buffer[j] *= (j & 1) == 0 ? K : 1 / K;
            for (var j = Even(origin - 3); j <= origin + n + 2; j += 2) buffer[j] -= Delta * (buffer[j - 1] + buffer[j + 1]);
            for (var j = Odd(origin - 2); j <= origin + n + 1; j += 2) buffer[j] -= Gamma * (buffer[j - 1] + buffer[j + 1]);
            for (var j = Even(origin - 1); j <= origin + n; j += 2) buffer[j] -= Beta * (buffer[j - 1] + buffer[j + 1]);
            for (var j = Odd(origin); j < origin + n; j += 2) buffer[j] -= Alpha * (buffer[j - 1] + buffer[j + 1]);
        }
        for (var j = 0; j < n; j++) p[start + j * step] = buffer[origin + j];
    }

    private static int Even(int from) => from + (from & 1);

    private static int Odd(int from) => from + 1 - (from & 1);
}
