namespace TabForge.Services.Import;

/// <summary>How lines slant: rows down per column in the middle of the page, and how much more of that at its far end than at its near one;
/// how far this stands out from the usual slope, and how much better than no slope it is.</summary>
internal readonly record struct SheetSlant(double Slope, double Fan, double Clear, double Gain)
{
    public double Most => Math.Abs(Slope) + Math.Abs(Fan) / 2;
    public double At(double share) => Slope + Fan * share;
}

// Owns: turning a tilted page (a photo, a crooked scan) level and upright before anything is looked for on it. The page's thin flat strokes,
//   staff lines above all, are added up along every slope; at the page's own slope they fall on each other. Then the same for its upright
//   strokes, bar lines and stems, so that a note and the fret below it stand in one column. Seen from the side, a sheet of paper has lines
//   that fan out: either slope may change evenly across the page.
// Does not own: what is left of a bent page after that (each staff's own edges, SheetPageFinder and SheetSnap).
// Tests: SheetReaderTests.
internal static class SheetLevel
{
    private const int Wide = 1024, Block = 8;                   // the page's width here; columns added up together
    private const int FlatWindows = 4, UprightWindows = 8;      // parts along the strokes that may bend apart; upright strokes are short
    private const int Bands = 12;                                // parts across the strokes, each with its own slope
    private const double Steepest = .27, Step = .005;            // 15 degrees
    private const int WidestFan = 24;                            // in steps, from end to end
    private const double FanCost = .002;                         // a fan must pay for itself, per step
    private const double Least = .02, Clear = 1.15, Gain = 1.02; // about one degree; what a page must show to be turned

    /// <summary>The page turned level and upright, or the page itself when it is so already or shows no clear slope.</summary>
    public static SheetPlane Level(SheetPlane grey)
    {
        var small = grey.Resize(Wide, Math.Max(64, (int)Math.Round((double)grey.Height * Wide / grey.Width)));
        var flat = Sure(Slant(small, FlatWindows));
        var upright = Sure(Slant(Aside(flat == default ? small : Turn(small, flat, default)), UprightWindows));
        return flat == default && upright == default ? grey : Turn(grey, flat, upright);
    }

    private static SheetSlant Sure(SheetSlant s) => s.Clear < Clear || s.Gain < Gain || s.Most < Least ? default : s;

    // Rows and columns changed places.
    private static SheetPlane Aside(SheetPlane p)
    {
        var aside = new SheetPlane(p.Height, p.Width);
        for (var y = 0; y < p.Height; y++) for (var x = 0; x < p.Width; x++) aside[x, y] = p[y, x];
        return aside;
    }

    internal static SheetSlant Slant(SheetPlane page, int windows)
    {
        var ink = page.Ink();
        var thick = ink.Open(1, 7);
        int each = ink.Width / Block / windows, blocks = each * windows, h = ink.Height, reach = (int)Math.Ceiling(Steepest * each * Block / 2) + 1;
        var sums = new float[blocks][];
        Parallel.For(0, blocks, b =>
        {
            var s = sums[b] = new float[h];
            for (var y = 0; y < h; y++) for (var x = b * Block; x < (b + 1) * Block; x++) s[y] += ink[y, x] - thick[y, x];
        });
        int steps = (int)Math.Round(Steepest / Step), many = 2 * steps + 1;
        var scores = new double[many, Bands];
        Parallel.For(0, many, k =>
        {
            var slope = (k - steps) * Step;
            var rows = new float[h + 2 * reach];
            for (var window = 0; window < windows; window++)
            {
                Array.Clear(rows);
                for (var b = 0; b < each; b++)
                {
                    var from = sums[window * each + b];
                    var shift = reach - (int)Math.Round(slope * (b + .5 - each / 2.0) * Block);
                    for (var y = 0; y < h; y++) rows[y + shift] += from[y];
                }
                for (var y = 0; y < rows.Length; y++) scores[k, Math.Clamp((y - reach) * Bands / h, 0, Bands - 1)] += rows[y] * rows[y];
            }
        });
        double Score(int middle, int fan)
        {
            double sum = 0;
            for (var band = 0; band < Bands; band++) sum += scores[Math.Clamp(middle + (int)Math.Round(fan * ((band + .5) / Bands - .5)), 0, many - 1), band];
            return sum;
        }
        var usual = SheetPlane.Median(Enumerable.Range(0, many).Select(k => Score(k, 0)));
        if (usual <= 0) return default;
        var (best, at, spread) = (0.0, steps, 0);
        for (var k = 0; k < many; k++)
            for (var fan = -WidestFan; fan <= WidestFan; fan++)
                if (Score(k, fan) * (1 - FanCost * Math.Abs(fan)) is var score && score > best) (best, at, spread) = (score, k, fan);
        return new SheetSlant((at - steps) * Step, spread * Step, best / usual, best / Math.Max(1e-9, Score(steps, 0)));
    }

    // Every row of the new page is a slanting line of the photo, and every column a leaning one; what comes in from outside is the nearest edge.
    private static SheetPlane Turn(SheetPlane grey, SheetSlant flat, SheetSlant upright)
    {
        var turned = new SheetPlane(grey.Width, grey.Height);
        double angle = Math.Atan(flat.Slope), cx = (grey.Width - 1) / 2.0, cy = (grey.Height - 1) / 2.0;
        Parallel.For(0, grey.Height, y =>
        {
            double startX = cx - (y - cy) * Math.Sin(angle), startY = cy + (y - cy) * Math.Cos(angle), own = Math.Atan(flat.At((startY - cy) / grey.Height));
            double cos = Math.Cos(own), sin = Math.Sin(own);
            for (var x = 0; x < grey.Width; x++)
            {
                var along = x - cx + upright.At((x - cx) / grey.Width) * (y - cy);
                turned[y, x] = grey.At(startX + along * cos, startY + along * sin, float.NaN);
            }
        });
        return turned;
    }
}
