namespace TabForge.Services.Import;

// Owns: the stretches of a notation staff's lines that are as dark as its glyphs (a page printed in one black, or a small picture whose
//   lines came out black in places), and the ink test that leaves those stretches out where no stroke crosses them, so heads, rings,
//   clefs, rests, digits and ties on a line stay apart from it.
// Does not own: finding the staves (RasterPage) or the glyphs read with this ink (RasterRhythm, RasterPitch).
// Tests: PdfRasterImportTests.
/// <summary>The dark stretches of one staff's lines, in pixels.</summary>
internal sealed class RasterLines
{
    private readonly double[] _ys;
    private readonly bool[][]? _dark;   // per line, per x from _x0: the line is dark there (null: everywhere)
    private readonly int _x0;
    private readonly double _half;

    private RasterLines(double[] ys, bool[][]? dark, int x0, double half, RasterStaff staff)
    {
        (_ys, _dark, _x0, _half) = (ys, dark, x0, half);
        Staff = staff with { Ys = ys };
    }

    /// <summary>The staff with only the lines that have a dark stretch (for RasterBlobs, which leaves out whole lines).</summary>
    public RasterStaff Staff { get; }

    /// <summary>Every line of <paramref name="staff"/> taken as dark all along (ink counted at a grey level, where every line is ink).</summary>
    public static RasterLines All(RasterPage page, RasterStaff staff) => new(staff.Ys, null, 0, page.LineThickness / 2.0 + 0.5, staff);

    /// <summary>The stretches of the staff's lines where glyph ink runs on along the line for two spacings or more (a glyph's own stroke lying
    /// along a grey line is shorter and is kept); null when there is none.</summary>
    public static RasterLines? Dark(RasterPage page, RasterStaff staff)
    {
        var half = page.LineThickness / 2.0 + 0.5;
        int x0 = Math.Max(0, (int)staff.Left), x1 = Math.Min(page.Width, (int)Math.Ceiling(staff.Right) + 1);
        var least = Math.Max(4, (int)(2 * staff.Spacing));
        var ys = new List<double>();
        var marks = new List<bool[]>();
        foreach (var line in staff.Ys)
        {
            var dark = new bool[x1 - x0];
            var any = false;
            for (int x = x0, run = 0; x <= x1; x++)
            {
                var ink = false;
                for (var y = (int)Math.Ceiling(line - half); x < x1 && !ink && y <= (int)Math.Floor(line + half); y++)
                    ink = y >= 0 && y < page.Height && page.IsGlyph(x, y);
                if (ink) { run++; continue; }
                if (run >= least) { any = true; for (var k = x - run; k < x; k++) dark[k - x0] = true; }
                run = 0;
            }
            if (!any) continue;
            ys.Add(line);
            marks.Add(dark);
        }
        return ys.Count == 0 ? null : new RasterLines(ys.ToArray(), marks.ToArray(), x0, half, staff);
    }

    /// <summary>Ink at (x, y) (glyph ink, or at or under <paramref name="level"/>); on a dark stretch of a line only where a stroke crosses it
    /// (ink just above or below the line, a column either side for a slanting one).</summary>
    public static bool Ink(RasterPage page, RasterLines? lines, int x, int y, int? level = null)
    {
        var ink = level ?? page.GlyphLevel;
        if (page.At(x, y) > ink) return false;
        if (lines is null) return true;
        for (var i = 0; i < lines._ys.Length; i++)
        {
            var line = lines._ys[i];
            if (Math.Abs(y - line) >= lines._half) continue;
            if (lines._dark is { } dark && (x < lines._x0 || x - lines._x0 >= dark[i].Length || !dark[i][x - lines._x0])) return true;
            int above = (int)Math.Floor(line - lines._half), below = (int)Math.Ceiling(line + lines._half);
            for (var dx = Math.Max(0, x - 1); dx <= Math.Min(page.Width - 1, x + 1); dx++)
                if (above >= 0 && page.At(dx, above) <= ink || below < page.Height && page.At(dx, below) <= ink) return true;
            return false;
        }
        return true;
    }
}
