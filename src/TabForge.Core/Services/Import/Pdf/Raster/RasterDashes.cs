namespace TabForge.Services.Import;

// Owns: text tab in a picture (a screenshot of "e|---0---3---|" typed in a fixed-width font): rows of short, thin dashes evenly repeated
//   are joined into the solid line they stand for, so the staff finder sees six strings and the digits typed among the dashes sit on them;
//   on such a page the typed bar lines ("|" on every string) are joined into upright strokes too.
// Does not own: finding the staff (RasterPage) or reading the digits (RasterGlyphs, DigitClassifier).
// Tests: PdfTextTabPictureTests.
/// <summary>Joins the dashes of typed tab into lines; a page with no such rows comes back as it was.</summary>
internal static class RasterDashes
{
    /// <summary>A row is typed tab when it holds a chain of at least this many dashes, each gap no longer than four dashes (a fret number
    /// typed among them); only gaps up to 1.5 dashes are filled, so the digits stay apart from the line.</summary>
    private const int LeastChain = 8;
    private const double ChainGap = 4, FilledGap = 1.5;

    /// <summary><paramref name="image"/> with the gaps between the dashes of typed tab filled with ink.</summary>
    public static GreyImage Joined(GreyImage image, ImportContext context)
    {
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        var dark = 0.6 * Mode(src);
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && src[y * w + x] <= dark;
        byte[]? pixels = null;
        for (var y = 0; y < h; y++)
        {
            if ((y & 255) == 0) context.Check();
            // The dashes of this row: ink runs 3 to 40 pixels long, no taller (at their middle) than half their length and 4 pixels.
            var dashes = new List<(int From, int To, int Top, int Bottom)>();
            for (int x = 0, start = -1; x <= w; x++)
            {
                if (x < w && Ink(x, y)) { if (start < 0) start = x; continue; }
                if (start >= 0 && x - start is >= 3 and <= 40)
                {
                    var mid = (start + x - 1) / 2;
                    int top = y, bottom = y;
                    while (Ink(mid, top - 1) && y - top < 6) top--;
                    while (Ink(mid, bottom + 1) && bottom - y < 6) bottom++;
                    // Counted once, on the dash's top row.
                    if (top == y && bottom - top + 1 <= Math.Min(4, (x - start) / 2)) dashes.Add((start, x - 1, top, bottom));
                }
                start = -1;
            }
            for (var i = 0; i < dashes.Count;)
            {
                var j = i;
                while (j + 1 < dashes.Count && Joins(dashes[j], dashes[j + 1])) j++;
                if (j - i + 1 >= LeastChain)
                {
                    pixels ??= (byte[])src.Clone();
                    for (var k = i; k < j; k++)
                        if (Gap(dashes[k], dashes[k + 1]) <= FilledGap)
                            for (var yy = dashes[k].Top; yy <= dashes[k].Bottom; yy++)
                                for (var x = dashes[k].To + 1; x < dashes[k + 1].From; x++) pixels[yy * w + x] = (byte)Math.Min(pixels[yy * w + x], src[y * w + dashes[k].To]);
                }
                i = j + 1;
            }
        }
        if (pixels is not null) Pipes(src, pixels, w, h, dark);
        return pixels is null ? image : image with { Pixels = pixels };
    }

    /// <summary>The typed bar lines of typed tab ("|" on every string, one under the other) joined into one stroke: in each column, a chain of
    /// at least four upright ink runs 8 to 80 pixels long, alike in length and apart by no more than half the shorter (a typed bar
    /// fills its line of text; the digits of a chord leave wider gaps), has its gaps filled.</summary>
    private static void Pipes(byte[] src, byte[] pixels, int w, int h, double dark)
    {
        for (var x = 0; x < w; x++)
        {
            var runs = new List<(int From, int To)>();
            for (int y = 0, start = -1; y <= h; y++)
            {
                if (y < h && src[y * w + x] <= dark) { if (start < 0) start = y; continue; }
                if (start >= 0 && y - start is >= 8 and <= 80) runs.Add((start, y - 1));
                start = -1;
            }
            for (var i = 0; i < runs.Count;)
            {
                var j = i;
                while (j + 1 < runs.Count && Stacked(runs[j], runs[j + 1])) j++;
                if (j - i + 1 >= 4)
                    for (var k = i; k < j; k++)
                        for (var y = runs[k].To + 1; y < runs[k + 1].From; y++) pixels[y * w + x] = Math.Min(pixels[y * w + x], src[runs[k].To * w + x]);
                i = j + 1;
            }
        }
    }

    private static bool Stacked((int From, int To) a, (int From, int To) b)
    {
        int la = a.To - a.From + 1, lb = b.To - b.From + 1;
        return Math.Max(la, lb) <= 1.25 * Math.Min(la, lb) && b.From - a.To - 1 <= Math.Min(la, lb) / 2.0;
    }

    /// <summary>Two dashes of one typed line: alike in length (within twice) and thickness, apart by no more than four of the shorter.</summary>
    private static bool Joins((int From, int To, int Top, int Bottom) a, (int From, int To, int Top, int Bottom) b)
    {
        int la = a.To - a.From + 1, lb = b.To - b.From + 1;
        return Math.Max(la, lb) <= 2 * Math.Min(la, lb) && Gap(a, b) <= ChainGap && Math.Abs((a.Bottom - a.Top) - (b.Bottom - b.Top)) <= 1;
    }

    /// <summary>The gap between two dashes in lengths of the shorter.</summary>
    private static double Gap((int From, int To, int Top, int Bottom) a, (int From, int To, int Top, int Bottom) b) =>
        (b.From - a.To - 1) / (double)Math.Min(a.To - a.From + 1, b.To - b.From + 1);

    private static int Mode(byte[] pixels)
    {
        var histogram = new int[256];
        foreach (var p in pixels) histogram[p]++;
        return Array.IndexOf(histogram, histogram.Max());
    }
}
