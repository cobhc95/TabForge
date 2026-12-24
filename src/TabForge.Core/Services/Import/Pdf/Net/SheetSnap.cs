namespace TabForge.Services.Import;

/// <summary>Where a staff's first and last line run and how clearly its lines were seen (0 to 1; below 0.2 the lines given are returned).
/// <see cref="Printed"/>: how many equal lines really stand there, one or two further out counted too; 0 when not known.</summary>
internal readonly record struct SheetSnapped(Func<double, double> Top, Func<double, double> Bottom, double Left, double Right, double Sure, int Printed = 0);

// Owns: laying a found staff exactly on its printed lines and along them to their ends: the page network says roughly where a staff is, the
//   lines themselves say precisely where, however the page bends.
// Does not own: finding the staves (SheetPageFinder) or cutting them out (SheetStrips).
// Tests: SheetReaderTests.
internal static class SheetSnap
{
    private const double U = 8;                 // line distance in the working picture
    private const double Unsure = .2, LineSeen = .35;

    public static SheetSnapped Snap(SheetPlane page, Func<double, double> top, Func<double, double> bottom, double left, double right, int n, bool typed = false)
    {
        var xs = Enumerable.Range(0, 40).Select(i => left + (right - left) * i / 39).ToArray();
        double[] tops = xs.Select(top).ToArray(), bottoms = xs.Select(bottom).ToArray();
        var p = SheetPlane.Median(tops.Select((t, i) => bottoms[i] - t)) / (n - 1);
        var asGiven = new SheetSnapped(top, bottom, left, right, 0);
        if (p < 2 || right - left < 6 * p) return asGiven;
        var middles = tops.Select((t, i) => (t + bottoms[i]) / 2).ToArray();
        var slope = right - left > 12 * p ? SheetCurve.Fit(xs, middles, null, 1) : new[] { 0, SheetPlane.Median(middles) };
        var half = p * (n - 1) / 2;
        double x0 = Math.Max(0, left - .8 * page.Width), x1 = Math.Min(page.Width - 1, right + .8 * page.Width);
        double end0 = SheetCurve.At(slope, x0), end1 = SheetCurve.At(slope, x1);
        double y0 = Math.Min(end0, end1) - half - 3 * p, y1 = Math.Max(end0, end1) + half + 3 * p;
        var lines = Lines(page, x0, x1, y0, y1, p, typed);
        var search = new Search(lines, n);
        for (var c = 0; c < search.Count; c++) search.Guess[c] = (SheetCurve.At(slope, search.Middle[c] / U * p + x0) - y0) / p * U;
        var inside = Enumerable.Range(0, search.Count).Where(c => search.Middle[c] >= (left - x0) / p * U && search.Middle[c] <= (right - x0) / p * U).ToArray();
        if (inside.Length < 2) return asGiven;
        int lo = inside[0], hi = inside[^1];
        var got = search.Follow(lo, hi);
        var sure = SheetPlane.Median(got.Values.Select(g => g.Sure));
        asGiven = asGiven with { Sure = sure };
        if (sure < Unsure) return ByBars(page, slope, left, right, half, p) is { } bars ? asGiven with { Top = bars.Top, Bottom = bars.Bottom } : asGiven;
        (lo, hi) = search.Extend(got, lo, hi, sure);
        if (search.Curves(got) is not { } curves) return asGiven;
        var (first, last) = curves;
        int from = search.Edges[Math.Max(0, lo - 1)], to = search.Edges[Math.Min(search.Count, hi + 2)];       // a band too far each way: the lines end inside one
        double w = lines.Width;
        var on = new double[to - from];
        for (var x = from; x < to; x++)
        {
            var t = (x - w / 2) / w;
            double a = SheetCurve.At(first, t), b = SheetCurve.At(last, t);
            for (var k = 0; k < n; k++)
            {
                var y = Math.Clamp((int)Math.Round(a + (b - a) * k / (n - 1)), 1, lines.Height - 2);
                on[x - from] += Math.Max(Math.Max(lines[y, x], lines[y - 1, x]), lines[y + 1, x]) / n;
            }
        }
        bool Seen(int i)
        {
            double sum = 0;
            for (var k = Math.Max(0, i - 4); k <= Math.Min(on.Length - 1, i + 4); k++) sum += on[k];
            return sum / 9 > .45;
        }
        var seen = Enumerable.Range(search.Edges[lo] - from, search.Edges[hi + 1] - search.Edges[lo]).Where(Seen).ToArray();
        if (seen.Length < 16) return asGiven;
        int start = seen[0], stop = seen[^1];
        while (start > 0 && Seen(start - 1)) start--;
        while (stop < on.Length - 1 && Seen(stop + 1)) stop++;
        Func<double, double> Curve(double[] k) => x =>
            (SheetCurve.At(k, (Math.Clamp((x - x0) / p * U, from - 24, to + 24) - w / 2) / w) + .5) / U * p + y0 - .5;
        return new SheetSnapped(Curve(first), Curve(last), (from + start - 4) / U * p + x0, (from + stop + 5) / U * p + x0, sure, Printed(lines, first, last, from + start, from + stop, n));
    }

    // A faint copy can lose every staff line and keep the bar lines, which stand exactly from the first line to the last: two of them well apart place the staff.
    private static (Func<double, double> Top, Func<double, double> Bottom)? ByBars(SheetPlane page, double[] slope, double left, double right, double half, double p)
    {
        const double u = 10, room = 1.6;                                          // pixels a line distance in this picture; how far past the staff it looks
        double step = p / u, x0 = Math.Max(0, left - 2 * p), x1 = Math.Min(page.Width - 1, right + 2 * p);
        int w = (int)((x1 - x0) / step), h = (int)((2 * half + 2 * room * p) / step), full = (int)Math.Round(2 * half / step);
        double Upper(int x) => SheetCurve.At(slope, x * step + x0) - half - room * p;                              // the picture follows the staff's slant
        var cut = new SheetPlane(w, h);
        Parallel.For(0, h, y => { for (var x = 0; x < w; x++) cut[y, x] = page.At(x * step + x0, Upper(x) + y * step, float.NaN); });
        var ink = cut.Ink();
        var runs = new (int Top, int Length)[w];
        for (var x = 0; x < w; x++)
            for (int y = 0, start = -1, gap = 0; y <= h; y++)
            {
                if (y < h && ink[y, x] > .4) { if (start < 0) start = y; gap = 0; continue; }
                if (start < 0 || y < h && ++gap < 3) continue;
                if (y - gap - start + 1 > runs[x].Length) runs[x] = (start, y - gap - start + 1);
                (start, gap) = (-1, 0);
            }
        var bars = new List<(double X, double Top, double Bottom)>();
        for (var x = 0; x < w; x++)
        {
            if (Math.Abs(runs[x].Length - full) > .08 * full + 1) continue;
            var stop = x;
            while (stop + 1 < w && Math.Abs(runs[stop + 1].Length - full) <= .08 * full + 1 && Math.Abs(runs[stop + 1].Top - runs[stop].Top) < 3) stop++;
            var side = (int)(.35 * u);
            // Clear on both sides from end to end: a stem has a head or a beam at one of its.
            double Beside(int at) => at < 0 || at >= w ? 0 : Enumerable.Range(Math.Max(0, runs[x].Top - 2), Math.Min(h, runs[x].Top + runs[x].Length + 2) - Math.Max(0, runs[x].Top - 2)).Count(y => ink[y, at] > .4) / u;
            if (stop - x < 1.2 * u && Math.Min(Beside(x - side), Beside(stop + side)) < .2 && Math.Max(Beside(x - side), Beside(stop + side)) is < .2 or > 3)
            {
                var middle = (x + stop) / 2;
                double top = Upper(middle) + (runs[middle].Top - .5) * step;
                bars.Add((middle * step + x0, top, top + runs[middle].Length * step));
            }
            x = stop;
        }
        if (bars.Count < 2 || bars[^1].X - bars[0].X < .5 * (right - left)) return null;
        var at = bars.Select(b => b.X).ToArray();
        double[] first = SheetCurve.Fit(at, bars.Select(b => b.Top).ToArray(), null, 1), last = SheetCurve.Fit(at, bars.Select(b => b.Bottom).ToArray(), null, 1);
        if (bars.Any(b => Math.Abs(SheetCurve.At(first, b.X) - b.Top) > .35 * p || Math.Abs(SheetCurve.At(last, b.X) - b.Bottom) > .35 * p)) return null;
        return (x => SheetCurve.At(first, x), x => SheetCurve.At(last, x));
    }

    // Lines there and one or two line distances further out, each seen along at least a third as much of the staff as the usual line.
    private static int Printed(SheetPlane lines, double[] first, double[] last, int from, int to, int n)
    {
        const int beyond = 3;
        double w = lines.Width;
        var seen = new double[n + 2 * beyond];
        for (var x = from; x <= to; x++)
        {
            var t = (x - w / 2) / w;
            double a = SheetCurve.At(first, t), b = SheetCurve.At(last, t);
            for (var k = 0; k < seen.Length; k++)
            {
                var y = (int)Math.Round(a + (b - a) * (k - beyond) / (n - 1));
                if (y >= 1 && y < lines.Height - 1) seen[k] += Math.Max(Math.Max(lines[y, x], lines[y - 1, x]), lines[y + 1, x]);
            }
        }
        var least = LineSeen * SheetPlane.Median(seen.Skip(beyond).Take(n));
        int middle = beyond + n / 2, top = middle, bottom = middle;
        while (top > 0 && seen[top - 1] > least) top--;
        while (bottom < seen.Length - 1 && seen[bottom + 1] > least) bottom++;
        return bottom - top + 1;
    }

    /// <summary>How much every pixel looks like part of a long thin level line, 0 to 1, at <see cref="U"/> pixels a line distance.</summary>
    private static SheetPlane Lines(SheetPlane page, double x0, double x1, double y0, double y1, double p, bool typed)
    {
        int h = Math.Max(8, (int)((y1 - y0) / p * U)), w = Math.Max(16, (int)((x1 - x0) / p * U));
        var step = p / U;
        var part = new SheetPart(page, step, y0 - 2 * p, y1 + 2 * p);
        var cut = new SheetPlane(w, h);
        Parallel.For(0, h, y => { for (var x = 0; x < w; x++) cut[y, x] = part.At((x + .5) * step + x0 - .5, (y + .5) * step + y0 - .5, float.NaN); });
        var ink = cut.Ink();
        var thick = ink.Open(1, 3);                                       // note beams are half a line distance thick, the lines far less
        for (var i = 0; i < ink.Values.Length; i++) ink.Values[i] -= thick.Values[i];
        if (typed) ink = ink.Close(5, 1);                                 // a typed string is a row of dashes
        var level = ink.Extreme(1, 3, true).Open(typed ? 9 : 15, 1);
        var peaks = new float[w];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                level[y, x] = Math.Min(level[y, x], ink[y, x]);
                peaks[x] = Math.Max(peaks[x], level[y, x]);
            }
        var strong = Math.Max(.04f, SheetPlane.Quantile(peaks, .5));
        for (var i = 0; i < level.Values.Length; i++) level.Values[i] = Math.Clamp(level.Values[i] / strong, 0, 1);
        return level;
    }

    internal readonly record struct Place(double Top, double Distance, double Sure);

    // The picture in upright bands: how strongly each row of a band looks like a line, and the search for n equal lines through them.
    private sealed class Search
    {
        private readonly float[][] _rows;
        private readonly int _n, _h, _w;

        public Search(SheetPlane lines, int n)
        {
            (_n, _h, _w) = (n, lines.Height, lines.Width);
            Count = Math.Clamp(_w / 48, 3, 60);
            Edges = Enumerable.Range(0, Count + 1).Select(i => (int)((double)_w * i / Count)).ToArray();
            Middle = Enumerable.Range(0, Count).Select(i => (Edges[i] + Edges[i + 1]) / 2.0).ToArray();
            Guess = new double[Count];
            _rows = new float[Count][];
            for (var c = 0; c < Count; c++)
            {
                var mean = new SheetPlane(_h, 1);
                for (var y = 0; y < _h; y++)
                {
                    float sum = 0;
                    for (var x = Edges[c]; x < Edges[c + 1]; x++) sum += lines[y, x];
                    mean.Values[y] = sum / Math.Max(1, Edges[c + 1] - Edges[c]) * 1.5f;
                }
                _rows[c] = mean.Smooth(SheetPlane.Even(3), new[] { 1f }).Values;
            }
        }

        public int Count { get; }
        public int[] Edges { get; }
        public double[] Middle { get; }
        public double[] Guess { get; }

        private double Row(int c, double y)
        {
            if (y < 0 || y > _h - 1) return 0;
            var i = (int)y;
            var f = y - i;
            var rows = _rows[c];
            return i + 1 < _h ? rows[i] * (1 - f) + rows[i + 1] * f : rows[i];
        }

        // Ink on the n lines, none halfway between them and none one line further out.
        private double Score(int c, double y, double u)
        {
            double sum = 0, least = double.MaxValue, gaps = 0;
            for (var k = 0; k < _n; k++)
            {
                var v = Row(c, y + k * u);
                sum += v;
                least = Math.Min(least, v);
                if (k + 1 < _n) gaps += Row(c, y + (k + .5) * u);
            }
            return .6 * sum / _n + .4 * least - .5 * gaps / (_n - 1) - .22 * (Row(c, y - u) + Row(c, y + _n * u));
        }

        /// <summary>The best n lines through the bands lo to hi: one line distance, the height free to drift from band to band.</summary>
        public Dictionary<int, Place> Follow(int lo, int hi)
        {
            int many = hi - lo + 1, places = 2 * _h;
            var results = new (double Value, double U, double[] Path)[27];
            Parallel.For(0, results.Length, r =>
            {
                var u = U * (.7 + .025 * r);
                var value = new double[places];
                var back = new int[many, places];
                for (var c = 0; c < many; c++)
                {
                    var next = new double[places];
                    for (var y = 0; y < places; y++)
                    {
                        var own = Score(lo + c, y / 2.0, u) - .012 * Math.Abs(y / 2.0 + (_n - 1) * u / 2 - Guess[lo + c]);
                        if (c == 0) { next[y] = own; continue; }
                        var best = double.MinValue;
                        for (var j = -5; j <= 5; j++)
                        {
                            var v = value[(y - j + places) % places] - .015 * Math.Abs(j);
                            if (v > best) { best = v; back[c, y] = j; }
                        }
                        next[y] = best + own;
                    }
                    value = next;
                }
                var at = 0;
                for (var y = 1; y < places; y++) if (value[y] > value[at]) at = y;
                var total = value[at] / many - .05 * Math.Abs(Math.Log(u / U));
                var path = new double[many];
                for (var c = many - 1; c >= 0; c--)
                {
                    path[c] = at / 2.0;
                    if (c > 0) at = (at - back[c, at] + places) % places;
                }
                results[r] = (total, u, path);
            });
            var win = results.MaxBy(r => r.Value);
            return Enumerable.Range(0, many).ToDictionary(i => lo + i, i => Look(lo + i, win.Path[i], win.U, 2));
        }

        private Place Look(int c, double y, double u, double reach)
        {
            var best = new Place(y, u, double.MinValue);
            for (var k = 0; k <= 12; k++)
                for (var d = -reach; d <= reach + .01; d += .25)
                {
                    var v = Score(c, y + d, u * (.94 + .01 * k));
                    if (v > best.Sure) best = new Place(y + d, u * (.94 + .01 * k), v);
                }
            return best with { Sure = Math.Max(0, best.Sure) };
        }

        /// <summary>On along the lines, past what the network saw.</summary>
        public (int Lo, int Hi) Extend(Dictionary<int, Place> got, int lo, int hi, double sure)
        {
            foreach (var way in new[] { -1, 1 })
            {
                var c = way < 0 ? lo : hi;
                var last = c;
                for (var miss = 0; miss < 2 && c + way >= 0 && c + way < Count;)
                {
                    c += way;
                    var near = got.Where(g => g.Value.Sure > .5 * sure).OrderBy(g => Math.Abs(g.Key - c)).Take(5).ToArray();
                    if (near.Length < 2) break;
                    var line = SheetCurve.Fit(near.Select(g => (double)g.Key).ToArray(), near.Select(g => g.Value.Top).ToArray(), null, 1);
                    var place = Look(c, SheetCurve.At(line, c), SheetPlane.Median(near.Select(g => g.Value.Distance)), 1.5);
                    if (place.Sure > .5 * sure) { got[c] = place; last = c; miss = 0; }
                    else miss++;
                }
                if (way < 0) lo = last; else hi = last;
            }
            return (lo, hi);
        }

        /// <summary>The first and last line as curves over (x - middle) / width, or null when too few bands show the lines.</summary>
        public (double[] First, double[] Last)? Curves(Dictionary<int, Place> got)
        {
            var bands = got.Keys.Order().ToArray();
            var sure = bands.Select(c => got[c].Sure).ToArray();
            var least = Math.Max(.15, .4 * SheetPlane.Median(sure));
            var good = sure.Select(s => s > least).ToArray();
            var many = good.Count(g => g);
            if (many < Math.Max(2, bands.Length / 2)) return null;
            var degree = Math.Min(bands.Length > 24 ? 4 : 3, Math.Max(1, many / 3));
            var t = bands.Select(c => (Middle[c] - _w / 2.0) / _w).ToArray();
            double[] Smooth(double[] y)
            {
                var use = good;
                var k = Array.Empty<double>();
                for (var turn = 0; turn < 3; turn++)
                {
                    k = SheetCurve.Fit(t, y, use, Math.Min(degree, use.Count(u => u) - 1), sure);
                    var miss = y.Select((v, i) => Math.Abs(v - SheetCurve.At(k, t[i]))).ToArray();
                    var far = Math.Max(.6, 2.5 * SheetPlane.Median(miss.Where((_, i) => use[i])));
                    var next = good.Select((g, i) => g && miss[i] < far).ToArray();
                    if (next.Count(u => u) > degree) use = next;
                }
                return k;
            }
            return (Smooth(bands.Select(c => got[c].Top).ToArray()), Smooth(bands.Select(c => got[c].Top + (_n - 1) * got[c].Distance).ToArray()));
        }
    }
}
