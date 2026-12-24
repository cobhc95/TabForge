namespace TabForge.Services.Import;

// Owns: fitting a smooth curve (a polynomial by least squares) through measured points, and reading it.
// Does not own: what the curves stand for: staff lines (SheetStaff, SheetSnap) and bent pages (SheetPageFinder).
// Tests: SheetReaderTests.
/// <summary>A smooth curve through points: a polynomial by least squares, highest power first.</summary>
internal static class SheetCurve
{
    public static double At(double[] k, double x)
    {
        double v = 0;
        foreach (var c in k) v = v * x + c;
        return v;
    }

    /// <summary>The polynomial of <paramref name="degree"/> nearest to the points for which <paramref name="use"/> holds; <paramref name="weights"/> multiply the misses.</summary>
    public static double[] Fit(double[] x, double[] y, bool[]? use, int degree, double[]? weights = null)
    {
        var n = degree + 1;
        double middle = 0, reach = 0;
        var count = 0;
        for (var i = 0; i < x.Length; i++) if (use?[i] != false) { middle += x[i]; count++; }
        if (count == 0) return new double[n];
        middle /= count;
        for (var i = 0; i < x.Length; i++) if (use?[i] != false) reach = Math.Max(reach, Math.Abs(x[i] - middle));
        if (reach <= 0) reach = 1;
        // Solved about the middle of the points and in units of their reach, so high powers stay well apart; turned back at the end.
        var a = new double[n, n + 1];
        var p = new double[n];
        for (var i = 0; i < x.Length; i++)
        {
            if (use?[i] == false) continue;
            var t = (x[i] - middle) / reach;
            var w = weights is null ? 1 : weights[i] * weights[i];
            p[0] = 1;
            for (var j = 1; j < n; j++) p[j] = p[j - 1] * t;
            for (var r = 0; r < n; r++)
            {
                for (var c = 0; c < n; c++) a[r, c] += w * p[r] * p[c];
                a[r, n] += w * p[r] * y[i];
            }
        }
        for (var c = 0; c < n; c++)
        {
            var best = c;
            for (var r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[best, c])) best = r;
            if (Math.Abs(a[best, c]) < 1e-12) { a[c, c] = 1; for (var k = c + 1; k <= n; k++) a[c, k] = 0; for (var r = 0; r < n; r++) if (r != c) a[r, c] = 0; continue; }
            if (best != c) for (var k = 0; k <= n; k++) (a[c, k], a[best, k]) = (a[best, k], a[c, k]);
            for (var r = 0; r < n; r++)
            {
                if (r == c) continue;
                var f = a[r, c] / a[c, c];
                for (var k = c; k <= n; k++) a[r, k] -= f * a[c, k];
            }
        }
        // c0 + c1 t + ... with t = (x - middle) / reach, written out in x, highest power first.
        var done = new double[n];
        for (var j = n - 1; j >= 0; j--)
        {
            var next = new double[n];
            for (var k = 0; k + 1 < n; k++) next[k] += done[k + 1] / reach;             // times x
            for (var k = 0; k < n; k++) next[k] -= done[k] * middle / reach;
            next[n - 1] += a[j, n] / a[j, j];
            done = next;
        }
        return done;
    }
}
