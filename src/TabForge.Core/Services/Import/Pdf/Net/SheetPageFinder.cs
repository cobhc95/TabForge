namespace TabForge.Services.Import;

/// <summary>A line of text on a page: its row, its two ends, its height, and its picture for the text network (32 rows).</summary>
internal sealed record SheetTextLine(double Y, double X, double Right, double Height, SheetPlane Ink);

/// <summary>What the page network found on one page.</summary>
internal sealed record SheetPage(SheetPlane Grey, List<SheetStaff> Staves, List<SheetTextLine> Lines);

// Owns: turning the page network's answer (half the size of what it was shown: is this pixel in a notation staff, a tab staff, a typed tab, a
//   line of text, and how many lines the tab has) into staves with smooth edges and into cut-out lines of text.
// Does not own: running the network (SheetNets), laying staves on their printed lines (SheetSnap) or reading them (SheetDecoder).
// Tests: SheetReaderTests.
internal static class SheetPageFinder
{
    public const int PageAcross = 1024, TextRows = 32;
    private const int WidestPage = 2400;    // a page this wide still draws a small tab's lines a dozen pixels apart
    private const int Counts = 5;            // 4 to 8 lines

    /// <summary>The page's grey values, dark on light (a page printed light on dark is turned over).</summary>
    public static SheetPlane Grey(GreyImage image)
    {
        var plane = SheetPlane.From(image);
        var bins = new int[256];
        foreach (var p in image.Pixels) bins[p]++;
        long seen = 0;
        var middle = 0;
        while (middle < 255 && (seen += bins[middle]) * 2 < image.Pixels.Length) middle++;
        if (middle < 100 && LightMarks(plane)) for (var i = 0; i < plane.Values.Length; i++) plane.Values[i] = 255 - plane.Values[i];
        return plane.Width <= WidestPage ? plane : plane.Resize(WidestPage, (int)Math.Round((double)plane.Height * WidestPage / plane.Width));
    }

    // Whether a dark picture is a page printed light on dark, not one photographed in the dark. Marks cover less than the paper round them, so what stands
    // out most from its surroundings (cubed: far off counts, grain does not) is the ink, and its sign says whether that is lighter or darker.
    private static bool LightMarks(SheetPlane page)
    {
        const int across = 1024, reach = 15;
        var small = page.Width <= across ? page : page.Resize(across, Math.Max(16, (int)Math.Round((double)page.Height * across / page.Width)));
        int w = small.Width, h = small.Height;
        var sums = new double[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            var row = 0.0;
            for (var x = 0; x < w; x++) sums[(y + 1) * (w + 1) + x + 1] = sums[y * (w + 1) + x + 1] + (row += small.Values[y * w + x]);
        }
        var lean = 0.0;
        for (var y = 0; y < h; y++)
        {
            int top = Math.Max(0, y - reach), bottom = Math.Min(h, y + reach + 1);
            for (var x = 0; x < w; x++)
            {
                int left = Math.Max(0, x - reach), right = Math.Min(w, x + reach + 1);
                var around = sums[bottom * (w + 1) + right] - sums[top * (w + 1) + right] - sums[bottom * (w + 1) + left] + sums[top * (w + 1) + left];
                var off = small.Values[y * w + x] - around / ((bottom - top) * (right - left));
                lean += off * off * off;
            }
        }
        return lean > 0;
    }

    /// <summary>The network's picture of the page: ink at 1024 pixels wide, its height filled up to a multiple of 32.</summary>
    public static (float[] Input, int Rows) Shown(SheetPlane grey)
    {
        var h = Math.Max(64, (int)Math.Round((double)grey.Height * PageAcross / grey.Width));
        var ink = grey.Resize(PageAcross, h, cubic: true).Ink();
        var rows = (h + 31) / 32 * 32;
        var input = new float[rows * PageAcross];
        ink.Values.CopyTo(input, 0);
        return (input, rows);
    }

    /// <summary>The staves and lines of text in the network's answer: nine planes of <paramref name="h"/> by <paramref name="w"/>.</summary>
    public static SheetPage Read(SheetPlane grey, float[] answer, int h, int w)
    {
        var scale = (double)grey.Width / PageAcross;
        SheetPlane Plane(int k)
        {
            var p = new SheetPlane(w, h);
            for (var i = 0; i < p.Values.Length; i++) p.Values[i] = 1 / (1 + MathF.Exp(-Math.Clamp(answer[k * w * h + i], -30, 30)));
            return p;
        }
        var staves = new List<SheetStaff>();
        for (var kind = 0; kind < 3; kind++) staves.AddRange(Bands(Plane(kind), (SheetStaffKind)kind, answer, scale));
        // One staff found as two kinds: the larger stays.
        var kept = new List<SheetStaff>();
        foreach (var s in staves.OrderByDescending(s => s.Width * s.Height))
            if (!kept.Any(s.Covers)) kept.Add(s);
        NoLoneTab(kept);
        return new SheetPage(grey, kept.OrderBy(s => s.Y).ToList(), Text(Plane(3), grey, scale, kept));
    }

    /// <summary>Among many staves of notation, one or two "tabs" just as high as them are notation too: a tab of the same print is a third to twice as high.</summary>
    internal static void NoLoneTab(List<SheetStaff> staves)
    {
        var notes = staves.Where(s => s.Kind == SheetStaffKind.Notation).ToList();
        var tabs = staves.Where(s => s.Kind == SheetStaffKind.Tab).ToList();
        if (tabs.Count == 0 || notes.Count < 3 * tabs.Count) return;
        var usual = SheetPlane.Median(notes.Select(s => s.Height));
        if (tabs.All(t => Math.Abs(t.Height / usual - 1) < .12)) foreach (var t in tabs) (t.Kind, t.Lines) = (SheetStaffKind.Notation, 5);
    }

    internal readonly record struct Blob(int Label, int X, int Y, int W, int H, int Area);

    /// <summary>The connected spots of <paramref name="on"/> (up, down, left, right) and each pixel's spot number (0: none).</summary>
    internal static (List<Blob> Blobs, int[] Labels) Spots(SheetPlane on)
    {
        int w = on.Width, h = on.Height;
        var labels = new int[w * h];
        var blobs = new List<Blob>();
        var stack = new Stack<int>();
        for (var i = 0; i < labels.Length; i++)
        {
            if (labels[i] != 0 || on.Values[i] < .5f) continue;
            var label = blobs.Count + 1;
            int x0 = w, x1 = 0, y0 = h, y1 = 0, area = 0;
            labels[i] = label;
            stack.Push(i);
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                int x = p % w, y = p / w;
                (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
                area++;
                void Visit(int q) { if (labels[q] == 0 && on.Values[q] >= .5f) { labels[q] = label; stack.Push(q); } }
                if (x > 0) Visit(p - 1);
                if (x + 1 < w) Visit(p + 1);
                if (y > 0) Visit(p - w);
                if (y + 1 < h) Visit(p + w);
            }
            blobs.Add(new Blob(label, x0, y0, x1 - x0 + 1, y1 - y0 + 1, area));
        }
        return (blobs, labels);
    }

    private static SheetPlane Over(SheetPlane p, float cut)
    {
        var on = new SheetPlane(p.Width, p.Height);
        for (var i = 0; i < on.Values.Length; i++) on.Values[i] = p.Values[i] > cut ? 1 : 0;
        return on;
    }

    private static IEnumerable<SheetStaff> Bands(SheetPlane p, SheetStaffKind kind, float[] answer, double scale)
    {
        int width = p.Width, height = p.Height;
        var (blobs, labels) = Spots(Over(p, .5f).Close(41, 1));
        foreach (var (label, x, y, w, h, area) in blobs)
        {
            if (w < 30 || h < 5 || area < .35 * w * Math.Min(h, 200)) continue;
            int y0 = Math.Max(0, y - 2), y1 = Math.Min(height, y + h + 2), rows = y1 - y0;
            float Q(int r, int c) => labels[(y0 + r) * width + x + c] == label ? p[y0 + r, x + c] : 0;
            var columns = new List<double>();
            var tops = new List<double>();
            var bottoms = new List<double>();
            var votes = new double[Counts];
            var many = 0;
            for (var c = 0; c < w; c++)
            {
                int first = -1, last = -1, on = 0;
                for (var r = 0; r < rows; r++)
                {
                    if (Q(r, c) <= .5f) continue;
                    if (first < 0) first = r;
                    last = r;
                    on++;
                    for (var k = 0; k < Counts; k++) votes[k] += answer[((4 + k) * height + y0 + r) * width + x + c];
                }
                many += on;
                if (on <= 2) continue;
                columns.Add(c);
                tops.Add(Edge(first, -1, r => Q(r, c), rows));
                bottoms.Add(Edge(last, 1, r => Q(r, c), rows));
            }
            if (columns.Count < 20) continue;
            for (var k = 0; k < Counts; k++) votes[k] /= many;
            var tall = SheetPlane.Median(tops.Select((t, i) => bottoms[i] - t));
            var good = tops.Select((t, i) => Math.Abs(bottoms[i] - t - tall) < .25 * tall).ToArray();
            var count = good.Count(g => g);
            if (count < 16) continue;
            var t = columns.Select(c => (c - w / 2.0) / w).ToArray();
            double[] a = Smooth(t, tops.ToArray(), good, count < 60 ? 1 : 4), b = Smooth(t, bottoms.ToArray(), good, count < 60 ? 1 : 4);
            Func<double, double> Curve(double[] k) =>
                at => ((SheetCurve.At(k, (Math.Clamp(at / scale / 2, x - 6, x + w + 6) - x - w / 2.0) / w) + y0) * 2 + .5) * scale;
            yield return new SheetStaff
            {
                Kind = kind, Left = 2.0 * x * scale, Right = 2.0 * (x + w) * scale, Top = Curve(a), Bottom = Curve(b),
                Lines = kind == SheetStaffKind.Notation ? 5 : Array.IndexOf(votes, votes.Max()) + 4, Votes = votes.Select(v => v * w).ToArray(),
                Height = tall * 2 * scale, Y = (tops.Average() + y0) * 2 * scale,
            };
        }
    }

    // Where the band's edge crosses one half, between the last row inside and the first outside.
    private static double Edge(int row, int way, Func<int, float> q, int rows)
    {
        var inside = q(row);
        var outside = q(Math.Clamp(row + way, 0, rows - 1));
        return row + way * (inside > outside ? Math.Clamp((inside - .5) / Math.Max(inside - outside, 1e-3), 0, 1) : 0);
    }

    private static double[] Smooth(double[] t, double[] v, bool[] good, int degree)
    {
        var use = good;
        var k = Array.Empty<double>();
        for (var turn = 0; turn < 4; turn++)
        {
            k = SheetCurve.Fit(t, v, use, degree);
            var miss = v.Select((y, i) => Math.Abs(y - SheetCurve.At(k, t[i]))).ToArray();
            var far = 2.5 * Math.Max(.35, 1.5 * SheetPlane.Median(miss.Where((_, i) => use[i])));
            var next = good.Select((g, i) => g && miss[i] < far).ToArray();
            if (next.Count(n => n) < 16) break;
            use = next;
        }
        return k;
    }

    private static List<SheetTextLine> Text(SheetPlane p, SheetPlane grey, double scale, List<SheetStaff> staves)
    {
        var tilt = staves.Count == 0 ? 0 : SheetPlane.Median(staves.Select(s => (s.Top(s.Right) - s.Top(s.Left)) / Math.Max(1, s.Width)));
        var found = new List<SheetTextLine>();
        foreach (var (_, x, y, w, h, area) in Spots(Over(p, .5f).Close(9, 1)).Blobs)
        {
            if (w < 4 || h < 2 || area < .1 * w * h) continue;
            foreach (var line in SheetTextCut.Lines(grey, x * 2 * scale, y * 2 * scale, (x + w) * 2 * scale, (y + h) * 2 * scale, tilt, scale / 2))
            {
                if (line.Tall < 4 || found.Any(f => Math.Abs(f.Y - line.Middle) < .4 * line.Tall && line.Left < f.Right && line.Right > f.X)) continue;
                double left = line.Left - .5 * line.Tall, right = line.Right + .5 * line.Tall, step = line.Tall * 1.55 / TextRows, center = x * 2 * scale + w * scale;
                var wide = (int)((right - left) / step);
                if (wide is < 8 or > 3000) continue;
                var rise = Math.Abs(tilt) * (right - left) + TextRows / 2 * step;
                var part = new SheetPart(grey, step, line.Middle - rise - Math.Abs(tilt * (left - center)), line.Middle + rise + Math.Abs(tilt * (left - center)), blur: .35);
                var cut = new SheetPlane(wide, TextRows);
                for (var i = 0; i < wide; i++)
                {
                    var at = left + (i + .5) * step;
                    for (var r = 0; r < TextRows; r++) cut[r, i] = part.At(at, line.Middle + tilt * (at - center) + (r + .5 - TextRows / 2.0) * step, 255);
                }
                found.Add(new SheetTextLine(line.Middle, line.Left, line.Right, line.Tall, cut.Ink()));
            }
        }
        return found.OrderBy(f => f.Y).ThenBy(f => f.X).ToList();
    }
}
