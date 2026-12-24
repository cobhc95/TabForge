namespace TabForge.Services.Import;

/// <summary>Rows of a page made ready for sampling at a coarser step: shrunk first when the step passes over pixels, so thin strokes are averaged, not skipped.</summary>
internal sealed class SheetPart
{
    private readonly SheetPlane _rows;
    private readonly double _scaleX = 1, _scaleY = 1;
    private readonly int _first;

    public SheetPart(SheetPlane page, double step, double top, double bottom, double blur = 0)
    {
        _first = (int)Math.Clamp(Math.Floor(top) - 4, 0, page.Height - 1);
        var last = (int)Math.Clamp(Math.Ceiling(bottom) + 5, _first + 1, page.Height);
        _rows = new SheetPlane(page.Width, last - _first, page.Values.AsSpan(_first * page.Width, (last - _first) * page.Width).ToArray());
        if (step <= 1.35) return;
        if (blur > 0) { var bell = SheetPlane.Bell(step * blur); _rows = _rows.Smooth(bell, bell); return; }
        var small = _rows.Resize(Math.Max(1, (int)Math.Round(_rows.Width / step)), Math.Max(1, (int)Math.Round(_rows.Height / step)));
        (_scaleX, _scaleY) = ((double)small.Width / _rows.Width, (double)small.Height / _rows.Height);
        _rows = small;
    }

    public float At(double x, double y, float outside) => _rows.At((x + .5) * _scaleX - .5, (y - _first + .5) * _scaleY - .5, outside);
}

// Owns: the reader network's picture of a staff: cut out along its own lines and laid flat, with its lines at fixed rows.
// Does not own: where the staff is (SheetSnap) or what is on it (SheetDecoder).
// Tests: SheetReaderTests.
internal static class SheetStrips
{
    public const int TabRows = 176, TabTop = 44, NoteRows = 160, NoteTop = 64;     // string s sits at row 44 + 12 s, staff line k at 64 + 8 k
    public const double TabPitch = 12, NotePitch = 8;
    public const int LowestStep = -14, Steps = 38;                                 // note heights in half spaces below the top line
    public const int ColumnPixels = 4;

    /// <summary><paramref name="staff"/> on paper 0, ink 1, <paramref name="rows"/> tall; <paramref name="xs"/>: the page's x of every column.</summary>
    public static float[] Cut(SheetPlane page, SheetStaff staff, int rows, int topRow, double pitch, double[] xs)
    {
        double[] top = xs.Select(staff.Top).ToArray(), bottom = xs.Select(staff.Bottom).ToArray();
        var gaps = staff.Lines - 1;
        var step = Math.Clamp(SheetPlane.Median(top.Select((t, i) => bottom[i] - t)) / (pitch * gaps), .05, 20);
        double Row(int x, int r) => top[x] + (r - topRow) / (pitch * gaps) * (bottom[x] - top[x]);
        double first = Enumerable.Range(0, xs.Length).Min(x => Row(x, 0)), last = Enumerable.Range(0, xs.Length).Max(x => Row(x, rows - 1));
        var part = new SheetPart(page, step, first, last);
        var cut = new SheetPlane(xs.Length, rows);
        Parallel.For(0, rows, r => { for (var x = 0; x < xs.Length; x++) cut[r, x] = part.At(xs[x], Row(x, r), 255); });
        return cut.Ink().Values;
    }
}
