namespace TabForge.Services.Import;

// Owns: cutting a marked patch of text into its lines: along the empty rows and the wide empty gaps of the ink itself, again and again until nothing
//   parts any more (a tuning table is three rows in two columns, a tempo mark may stand right over a section name).
// Does not own: where text stands (the page network, SheetPageFinder) or what it says (SheetNets.Text).
// Tests: SheetReaderTests.
internal static class SheetTextCut
{
    private const int MostTurns = 4, MostParts = 40, Edge = 4;      // the last: rows
    private const double Gap = 1.5;                // an empty stretch this many line heights wide parts two columns
    private const double Low = .2, Near = .36;      // a part lower than this share of the tallest is a dot or an accent of a neighbour this near

    /// <summary>A line of text: its ends and its middle row at both ends' mean, and the height of its ink, in page pixels.</summary>
    internal readonly record struct Line(double Left, double Right, double Middle, double Tall);

    private const double Small = .62, Apart = .1;    // of the line's height

    private readonly record struct Box(int X0, int Y0, int X1, int Y1)   // both ends inside
    {
        public int High => Y1 - Y0 + 1;
    }

    /// <summary>The lines of the patch from (<paramref name="left"/>, <paramref name="top"/>) to (<paramref name="right"/>, <paramref name="bottom"/>) on a
    /// page whose rows fall by <paramref name="slope"/>. Text just past the patch's ends on the same row is taken in.</summary>
    public static List<Line> Lines(SheetPlane page, double left, double top, double right, double bottom, double slope, double step)
    {
        double high = bottom - top, side = Math.Min(3 * high, 60 * step), over = Math.Min(.3 * high, 8 * step), x0 = left - side, y0 = top - over, center = (left + right) / 2;
        int w = Math.Clamp((int)((right - left + 2 * side) / step), 8, 2400), h = Math.Clamp((int)((high + 2 * over) / step), 6, 600);
        var patch = new SheetPlane(w, h);
        for (var i = 0; i < w; i++)
        {
            var x = x0 + (i + .5) * step;
            for (var r = 0; r < h; r++) patch[r, i] = page.At(x, y0 + (r + .5) * step + slope * (x - center), 255);
        }
        var ink = patch.Ink();
        var parts = new List<Box> { new(0, 0, w - 1, h - 1) };
        for (var turn = 0; turn < MostTurns; turn++)
        {
            var next = parts.SelectMany(p => Rows(ink, p)).SelectMany(p => Columns(ink, p)).Take(MostParts).ToList();
            if (next.SequenceEqual(parts)) break;
            parts = next;
        }
        parts = parts.Select(p => PastTallSign(ink, p)).ToList();
        int a = (int)(side / step), b = w - 1 - a, c = (int)(over / step), d = h - 1 - c;
        return parts.Where(p => Math.Min(p.X1, b) - Math.Max(p.X0, a) >= .3 * Math.Min(p.X1 - p.X0, b - a) && (p.Y0 + p.Y1) / 2 >= c && (p.Y0 + p.Y1) / 2 <= d)
            .Select(p => new Line(x0 + p.X0 * step, x0 + (p.X1 + 1) * step, y0 + (p.Y0 + p.Y1 + 1) / 2.0 * step, p.High * step)).ToList();
    }

    private static bool Dark(SheetPlane ink, int y, int x) => ink[y, x] > .38f;

    private static IEnumerable<Box> Rows(SheetPlane ink, Box p)
    {
        var many = new int[p.High];
        for (var y = p.Y0; y <= p.Y1; y++) for (var x = p.X0; x <= p.X1; x++) if (Dark(ink, y, x)) many[y - p.Y0]++;
        var least = .08 * many.Max();
        var runs = new List<(int First, int Last)>();
        for (var y = 0; y < many.Length; y++)
        {
            if (many[y] <= least) continue;
            if (runs.Count > 0 && y == runs[^1].Last + 1) runs[^1] = (runs[^1].First, y); else runs.Add((y, y));
        }
        if (runs.Count == 0) yield break;
        var tallest = runs.Max(r => r.Last - r.First + 1);
        for (var k = 0; runs.Count > 1 && k < runs.Count;)
        {
            if (runs[k].Last - runs[k].First + 1 >= Low * tallest) { k++; continue; }
            // One on the patch's edge is the tip of a line outside it.
            if (p.Y0 + runs[k].First <= Edge || p.Y0 + runs[k].Last >= ink.Height - 1 - Edge) { runs.RemoveAt(k); k = 0; continue; }
            var before = k > 0 ? runs[k].First - runs[k - 1].Last : int.MaxValue;
            var after = k + 1 < runs.Count ? runs[k + 1].First - runs[k].Last : int.MaxValue;
            var near = after <= before ? k + 1 : k - 1;                    // the dot of an i belongs to the line under it
            if (Math.Min(before, after) <= Near * tallest) runs[near] = (Math.Min(runs[near].First, runs[k].First), Math.Max(runs[near].Last, runs[k].Last));
            runs.RemoveAt(k);
            k = 0;
        }
        foreach (var (first, last) in runs) yield return p with { Y0 = p.Y0 + first, Y1 = p.Y0 + last };
    }

    private static IEnumerable<Box> Columns(SheetPlane ink, Box p)
    {
        int start = -1, end = -1;
        var gap = Math.Max(3, Gap * p.High);
        for (var x = p.X0; x <= p.X1; x++)
        {
            var any = false;
            for (var y = p.Y0; y <= p.Y1 && !any; y++) any = Dark(ink, y, x);
            if (!any) continue;
            if (start >= 0 && x - end > gap) { yield return p with { X0 = start, X1 = end }; start = x; }
            if (start < 0) start = x;
            end = x;
        }
        if (start >= 0) yield return p with { X0 = start, X1 = end };
    }

    // A tempo mark may be a tall note and small figures: read as one line the figures would be too small, so the line is what stands after the note.
    private static Box PastTallSign(SheetPlane ink, Box p)
    {
        int end = -1, next = -1;
        for (var x = p.X0; x <= p.X1 && next < 0; x++)
        {
            var any = false;
            for (var y = p.Y0; y <= p.Y1 && !any; y++) any = Dark(ink, y, x);
            if (!any) continue;
            if (end >= 0 && x - end > Math.Max(1, Apart * p.High)) next = x; else end = x;
        }
        if (next < 0 || end - p.X0 > p.High || p.X1 - next < Small * p.High) return p;
        var rest = Rows(ink, p with { X0 = next }).DefaultIfEmpty(p).MaxBy(r => r.High);
        return rest.High < Small * p.High ? rest : p;
    }
}
