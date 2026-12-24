namespace TabForge.Services.Import;

// Owns: one staff on a page as plain data: its kind, its ends and its line curves.
// Does not own: finding it (SheetPageFinder) or laying it on its lines (SheetSnap).
// Tests: SheetReaderTests.
internal enum SheetStaffKind { Notation, Tab, Typed }

/// <summary>A staff on a page: its ends, and its first and last line as curves over the page's x. All in pixels of the page.</summary>
internal sealed class SheetStaff
{
    public SheetStaffKind Kind { get; set; }
    public double Left { get; set; }
    public double Right { get; set; }
    public required Func<double, double> Top { get; set; }
    public required Func<double, double> Bottom { get; set; }
    /// <summary>Where the page network saw it, before it was laid on its lines.</summary>
    public Func<double, double>? FoundTop { get; set; }
    public Func<double, double>? FoundBottom { get; set; }
    public double FoundLeft { get; set; }
    public double FoundRight { get; set; }
    /// <summary>Lines of the staff (5, or 4 to 8 for a tab).</summary>
    public int Lines { get; set; }
    /// <summary>What the network says for 4, 5, 6, 7 and 8 lines, times the width.</summary>
    public double[] Votes { get; init; } = new double[5];
    public double Height { get; set; }
    /// <summary>The row of its first line.</summary>
    public double Y { get; set; }
    /// <summary>How clearly its lines were found on the page, 0 to 1.</summary>
    public double Sure { get; set; }

    public double Width => Right - Left;

    /// <summary>The same staff found twice: more than 0.4 of the lower one's height and 0.3 of the shorter one's width in common.</summary>
    public bool Covers(SheetStaff other) =>
        Math.Min(Y + Height, other.Y + other.Height) - Math.Max(Y, other.Y) > .4 * Math.Min(Height, other.Height)
        && Math.Min(Right, other.Right) - Math.Max(Left, other.Left) > .3 * Math.Min(Width, other.Width);
}
