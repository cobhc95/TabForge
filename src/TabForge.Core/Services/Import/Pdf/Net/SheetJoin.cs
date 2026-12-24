namespace TabForge.Services.Import;

// Owns: the lines printed from one staff down to the next: whether they join the two, and the bar lines among them.
// Does not own: what is made of joined staves (SheetParts) or the bar lines of a staff by itself (the reader network).
// Tests: SheetPartsTests.
internal static class SheetJoin
{
    private const int Looks = 40;

    /// <summary>A line or bracket at the left runs from <paramref name="upper"/> to <paramref name="lower"/>, or two bar lines do: they are played together.</summary>
    public static bool Joined(SheetPage sheet, SheetStaff upper, SheetStaff lower)
    {
        var step = Step(upper);
        double left = Math.Min(upper.Left, lower.Left), right = Math.Max(upper.Left, lower.Left);
        var (top, bottom) = Between(upper, lower);
        if (bottom - top < 2 * step) return false;
        if (right - left <= 6 * step)
            for (var x = left - 4 * step; x <= right + 2 * step; x++)
                if (Runs(sheet.Grey, x, top, bottom, step, .95) && !Margin(sheet, x, step)) return true;
        return BarLines(sheet, upper, lower).Count > 1;
    }

    /// <summary>Where bar lines run through both staves, from the top of the upper one to the bottom of the lower; a stem or a page's edge does not.</summary>
    public static List<double> BarLines(SheetPage sheet, SheetStaff upper, SheetStaff lower)
    {
        var step = Step(upper);
        var (top, bottom) = Between(upper, lower);
        var found = new List<double>();
        if (bottom - top < 2 * step) return found;
        var (first, end) = (double.NaN, Math.Max(upper.Right, lower.Right) + 2 * step);
        var last = double.NaN;
        for (var x = Math.Min(upper.Left, lower.Left) - 2 * step; x <= end + 3 * step; x++)
        {
            if (x <= end && Runs(sheet.Grey, x, top, bottom, step, .95) && Runs(sheet.Grey, x, upper.Top(x), lower.Bottom(x), step, .8))
            {
                if (double.IsNaN(first)) first = x;
                last = x;
            }
            else if (x - last > 2.5 * step)                          // the two strokes of a double line are one
            {
                found.Add((first + last) / 2);
                (first, last) = (double.NaN, double.NaN);
            }
        }
        return found;
    }

    private static double Step(SheetStaff staff) => staff.Height / (staff.Lines - 1);

    private static (double Top, double Bottom) Between(SheetStaff upper, SheetStaff lower)
    {
        var x = Math.Max(upper.Left, lower.Left);
        return (upper.Bottom(x) + Step(upper), lower.Top(x) - Step(upper));
    }

    // A dark line down the page there, over at least that part of the way.
    private static bool Runs(SheetPlane page, double x, double top, double bottom, double step, double least)
    {
        var dark = 0;
        for (var i = 0; i < Looks; i++)
        {
            if (dark + Looks - i < least * Looks) return false;
            var y = top + (bottom - top) * i / (Looks - 1);
            var here = Math.Min(page.At(x, y, float.NaN), Math.Min(page.At(x - 1, y, float.NaN), page.At(x + 1, y, float.NaN)));
            // Darker than both sides, a bracket beside it passed over: the edge of the paper is a step, no line.
            float Side(int way) => Math.Max(page.At(x + way * step, y, float.NaN), page.At(x + way * 2.5 * step, y, 0));
            if (here < .75 * Math.Min(Side(-1), Side(1))) dark++;
        }
        return dark >= least * Looks;
    }

    // The margin of ruled paper runs on above the first staff or below the last; nothing that joins staves does.
    private static bool Margin(SheetPage sheet, double x, double step)
    {
        double high = sheet.Staves.Min(s => s.Top(x)) - 3 * step, low = sheet.Staves.Max(s => s.Bottom(x)) + 3 * step;
        for (var by = -2 * step; by <= 2 * step; by++)
            for (var far = 0; far < 3; far++)
                if (Runs(sheet.Grey, x + by, high - (far + 1) * 6 * step, high - far * 6 * step, step, .95) || Runs(sheet.Grey, x + by, low + far * 6 * step, low + (far + 1) * 6 * step, step, .95)) return true;
        return false;
    }
}
