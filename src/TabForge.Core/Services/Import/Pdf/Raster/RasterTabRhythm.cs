namespace TabForge.Services.Import;

// Owns: what a tab staff of a page picture says without a notation staff: its header (the TAB clef and the time signature beside it, whose
//   digits are not frets) and the rhythm drawn over it (stems standing on the staff, the beams or flag at their top end, dots, and rest shapes
//   in the stem band, which give the value of the fret column under them or stand alone as rests).
// Does not own: the fret digits (RasterGlyphs), reading the signature digits (DigitClassifier) or a notation staff's rhythm (RasterRhythm).
// Tests: PdfPictureSampleTests, PdfRasterImportTests.
/// <summary>Reads the header and the rhythm over one tab staff, every distance scaled by its line spacing.</summary>
internal static class RasterTabRhythm
{
    /// <summary>The time signature after the TAB clef (two digits 1.2 to 2.6 spacings tall, one over the other, right of the clef) and the x
    /// the frets start from: right of the clef and the signature, else 1.5 spacings into the staff.</summary>
    public static (RasterSignature? Signature, double DigitsFrom) Header(RasterPage page, RasterStaff tab)
    {
        var sp = tab.Spacing;
        var from = tab.Left + 1.5 * sp;
        int x0 = (int)tab.Left + 2, y0 = (int)(tab.Top - 0.5 * sp), x1 = (int)(tab.Left + 8 * sp), y1 = (int)(tab.Bottom + 0.5 * sp) + 1;
        var blobs = new RasterBlobs(page, x0, y0, x1, y1);
        bool Clef(RasterBlob b) => b.Left < tab.Left + 1.5 * sp && b.Height >= 0.8 * sp && b.Height <= 2.6 * sp;
        // Lines as dark as the clef join its letters to the first frets along them (a small screenshot) or to the system's bracket: read again
        // with the lines left out.
        if (!blobs.Blobs.Any(b => Clef(b) && b.Width <= 2 * sp)) blobs = new RasterBlobs(page, x0, y0, x1, y1, staff: tab);
        var clef = blobs.Blobs.Where(Clef).ToList();
        var clefRight = clef.Count > 0 ? clef.Max(b => b.Right) : tab.Left;
        if (clef.Count > 0) from = Math.Max(from, clefRight + 0.3 * sp);
        if (clef.Count == 0) return (null, from);
        // The patches right of the clef that touch one another across x (an outlined digit comes apart into strokes) form one cluster;
        // split at the middle line it is a signature when both halves stand taller than a fret digit.
        var middle = (tab.Top + tab.Bottom) / 2;
        var cluster = new List<RasterBlob>();
        foreach (var b in blobs.Blobs.Where(b => b.Left > clefRight && b.Left < clefRight + 3 * sp).OrderBy(b => b.Left))
        {
            if (cluster.Count > 0 && b.Left > cluster.Max(c => c.Right) + 0.3 * sp) break;
            cluster.Add(b);
        }
        var top = cluster.Where(b => b.CentreY < middle).ToList();
        var bottom = cluster.Where(b => b.CentreY >= middle).ToList();
        if (top.Count == 0 || bottom.Count == 0) return (null, from);
        int Height(List<RasterBlob> half) => half.Max(b => b.Bottom) - half.Min(b => b.Top) + 1;
        if (Height(top) < 1.2 * sp || Height(bottom) < 1.2 * sp || Height(top) > 2.6 * sp || Height(bottom) > 2.6 * sp) return (null, from);
        var right = cluster.Max(b => b.Right);
        return (new RasterSignature(cluster.Min(b => b.Left), new List<DigitFeatures> { Box(page, top) }, new List<DigitFeatures> { Box(page, bottom) }),
            Math.Max(from, right + 0.3 * sp));
    }

    /// <summary>The features of the box round several patches (all ink in it counts, as for one patch).</summary>
    private static DigitFeatures Box(RasterPage page, List<RasterBlob> parts)
    {
        int left = parts.Min(b => b.Left), top = parts.Min(b => b.Top), right = parts.Max(b => b.Right), bottom = parts.Max(b => b.Bottom);
        var blobs = new RasterBlobs(page, left, top, right + 1, bottom + 1, -1);   // no pixel is at or below -1: no patches, so every pixel's ink is kept
        return RasterGlyphs.Features(page, blobs, new RasterBlob(left, top, right, bottom, parts.Sum(b => b.Pixels), -1));
    }

    /// <summary>Stems standing over <paramref name="tab"/> (thin runs of line ink at least 1.2 spacings long ending within 1.5 spacings of its top
    /// line; the band stops at <paramref name="above"/>) as note columns valued by the beams at their top (none: a quarter), and the rest
    /// shapes between them.</summary>
    public static RasterNotation Read(RasterPage page, RasterStaff tab, double above, double from)
    {
        var result = new RasterNotation();
        var sp = tab.Spacing;
        int y0 = (int)Math.Max(0, Math.Max(above, tab.Top - 5 * sp)), y1 = (int)(tab.Top - 0.15 * sp);
        int x0 = (int)Math.Max(0, from - sp), x1 = (int)Math.Min(page.Width - 1, tab.Right - 1);
        if (y1 - y0 < 1.5 * sp || x1 <= x0) return result;
        bool Ink(int x, int y) => x >= 0 && y >= 0 && x < page.Width && y < page.Height && page.At(x, y) <= page.FaintLevel;   // a 1-pixel stem between two columns is faint
        bool Dark(int x, int y) => x >= 0 && y >= 0 && x < page.Width && y < page.Height && page.At(x, y) <= page.LineLevel;   // beams: the gap between two is faint
        var runs = new List<(int X, int Top, int Bottom)>();
        for (var x = x0; x <= x1; x++)
        {
            for (var y = y1; y >= y0; y--)
            {
                if (!Ink(x, y)) continue;
                var bottom = y;
                while (y > y0 && Ink(x, y - 1)) y--;
                if (bottom - y >= 1.2 * sp && bottom >= tab.Top - 1.5 * sp && Thin(x, (y + bottom) / 2)) runs.Add((x, y, bottom));
            }
        }
        bool Thin(int x, int y)
        {
            int a = x, b = x;
            while (a > 0 && Ink(a - 1, y)) a--;
            while (b + 1 < page.Width && Ink(b + 1, y)) b++;
            return b - a + 1 <= 0.35 * sp;
        }
        var stems = new List<(double X, int Top, int Bottom)>();
        foreach (var group in Groups(runs))
            stems.Add((group.Average(r => r.X), group.Min(r => r.Top), group.Max(r => r.Bottom)));
        var blobs = new RasterBlobs(page, x0, y0, x1 + 1, y1 + 1, page.LineLevel);
        foreach (var (x, top, bottom) in stems)
            result.Notes.Add(new RasterNote(x, 4 << Math.Min(Beams(x, top, sp, Dark), 3), Dotted(blobs, x, bottom, sp) ? 1 : 0, 1, top, true));
        foreach (var b in blobs.Blobs)
        {
            if (b.Height < 0.8 * sp || b.Height > 2.6 * sp || b.Width < 0.3 * sp || b.Width > 1.1 * sp || b.Bottom > tab.Top - 0.2 * sp || b.CentreX < from) continue;
            if (stems.Any(s => s.X >= b.Left - 0.3 * sp && s.X <= b.Right + 0.3 * sp) || RasterGlyphs.Features(page, blobs, b).Holes > 0) continue;
            var h = b.Height / sp;
            result.Rests.Add((b.CentreX, h < 1.6 ? 8 : h < 2.2 ? 16 : 4, b.CentreY, 0));
        }
        result.Notes.Sort((a, b) => a.X.CompareTo(b.X));
        return result;
    }

    /// <summary>Runs on neighbouring columns that overlap are one stem (a stem may be two pixels wide).</summary>
    private static List<List<(int X, int Top, int Bottom)>> Groups(List<(int X, int Top, int Bottom)> runs)
    {
        var groups = new List<List<(int X, int Top, int Bottom)>>();
        foreach (var run in runs.OrderBy(r => r.X))
        {
            var group = groups.FirstOrDefault(g => run.X - g[^1].X <= 1 && Math.Min(run.Bottom, g[^1].Bottom) > Math.Max(run.Top, g[^1].Top));
            if (group is null) groups.Add(new List<(int, int, int)> { run });
            else group.Add(run);
        }
        return groups;
    }

    /// <summary>The most separate bars of ink a column 0.35 or 0.6 spacings either side of the stem crosses from just above its top to 1.2 spacings
    /// down (a beam on both sides inside a group, on one side at its ends; a flag on the right).</summary>
    private static int Beams(double stemX, int top, double sp, Func<int, int, bool> ink)
    {
        var most = 0;
        foreach (var dx in new[] { -0.6, -0.35, 0.35, 0.6 })
        {
            var x = (int)Math.Round(stemX + dx * sp);
            int count = 0, run = 0;
            for (var y = top - (int)(0.2 * sp); y <= top + 1.2 * sp + 1; y++)
            {
                if (ink(x, y) && y <= top + 1.2 * sp) { run++; continue; }
                if (run > 0 && run <= 0.5 * sp) count++;
                run = 0;
            }
            most = Math.Max(most, count);
        }
        return most;
    }

    /// <summary>A small round patch 0.15 to 0.9 spacings right of the stem, level with its lower part.</summary>
    private static bool Dotted(RasterBlobs blobs, double stemX, int bottom, double sp) => blobs.Blobs.Any(b => b.Width <= 0.5 * sp && b.Height <= 0.5 * sp
        && b.Width >= 0.15 * sp && b.Height >= 0.15 * sp && b.Left >= stemX + 0.15 * sp && b.Left <= stemX + 0.9 * sp && b.CentreY >= bottom - sp && b.CentreY <= bottom + 0.3 * sp);
}
