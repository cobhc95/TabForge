namespace TabForge.Services.Import;

// Owns: the records of what PDF pages paint (glyphs, stroked lines, fills, text runs, font info) and the page set that holds them.
// Does not own: reading them from the file (PdfContent) or what they mean (PdfTabLayout, the Raster readers).
// Tests: VectorPainterTests, PdfHostileStructureTests.
/// <summary>One painted character: its font (index into <see cref="PdfPageSet.Fonts"/>), character code, origin in page points (y up) and size.</summary>
internal readonly record struct PdfGlyph(int Font, int Code, double X, double Y, double Size)
{
    /// <summary>How one unit of text space maps onto the page (font size, scaling, turn and flip included); zero when not recorded.</summary>
    public (double A, double B, double C, double D) Linear { get; init; }

    /// <summary>A text-space point (one unit = the font size) on the page.</summary>
    public (double X, double Y) Place(double x, double y) => Linear == default ? (X + x * Size, Y + y * Size)
        : (X + x * Linear.A + y * Linear.C, Y + x * Linear.B + y * Linear.D);
}
/// <summary>One straight stroked segment in page points, with its painted width.</summary>
internal readonly record struct PdfLine(double X1, double Y1, double X2, double Y2, double Width)
{
    public bool IsHorizontal => Math.Abs(Y1 - Y2) < 0.1 && Math.Abs(X1 - X2) >= 0.1;
    public bool IsVertical => Math.Abs(X1 - X2) < 0.1 && Math.Abs(Y1 - Y2) >= 0.1;
    public double MinX => Math.Min(X1, X2);
    public double MaxX => Math.Max(X1, X2);
    public double MinY => Math.Min(Y1, Y2);
    public double MaxY => Math.Max(Y1, Y2);
}
/// <summary>One filled shape: its bounding box, and its corners when it is a single straight-edged outline of at most 8 points.</summary>
internal sealed record PdfFill(double MinX, double MinY, double MaxX, double MaxY, double[]? Polygon, bool Curved)
{
    /// <summary>Every subpath of the shape with its curves flattened (x, y pairs), for drawing it; null when it had too many points.</summary>
    public IReadOnlyList<double[]>? Outline { get; init; }

    /// <summary>The lowest and highest y of the outline at <paramref name="x"/> (the box for curves and complex shapes).</summary>
    public (double Low, double High) YAt(double x)
    {
        if (Polygon is not { Length: >= 6 } p) return (MinY, MaxY);
        double low = double.MaxValue, high = double.MinValue;
        var n = p.Length / 2;
        for (var i = 0; i < n; i++)
        {
            double x1 = p[2 * i], y1 = p[2 * i + 1], x2 = p[2 * ((i + 1) % n)], y2 = p[2 * ((i + 1) % n) + 1];
            if (x < Math.Min(x1, x2) - 0.01 || x > Math.Max(x1, x2) + 0.01) continue;
            var y = Math.Abs(x2 - x1) < 1e-6 ? y1 : y1 + (y2 - y1) * (x - x1) / (x2 - x1);
            low = Math.Min(low, Math.Abs(x2 - x1) < 1e-6 ? Math.Min(y1, y2) : y);
            high = Math.Max(high, Math.Abs(x2 - x1) < 1e-6 ? Math.Max(y1, y2) : y);
        }
        return low <= high ? (low, high) : (MinY, MaxY);
    }
}
/// <summary>The characters of one text-showing operator as a string (single-byte codes read as Latin-1), at the origin of its first character.</summary>
internal sealed record PdfText(int Font, string Text, double X, double Y, double Size);

/// <summary>A font as the score reader needs it: its BaseFont name and whether it is the Guitar Pro symbol font or a bold face.</summary>
internal sealed record PdfFontInfo(string BaseFont, double[] Widths, int FirstChar, double MissingWidth, bool TwoByte, double WidthScale)
{
    public bool IsMusic { get; } = BaseFont.Contains("Guitar Pro", StringComparison.OrdinalIgnoreCase) || BaseFont.Contains("GuitarPro", StringComparison.OrdinalIgnoreCase);
    public bool IsBold { get; } = BaseFont.Contains("Bold", StringComparison.OrdinalIgnoreCase);

    /// <summary>The glyph name of each single-byte code from the font's /Differences (null where none is given).</summary>
    public IReadOnlyList<string?>? Names { get; init; }

    /// <summary>The embedded font program (read on first use), for painting the glyphs; null when the font embeds none.</summary>
    public Lazy<PdfFontProgram?>? Program { get; init; }

    /// <summary>A Type 3 font's glyph pictures (read on first use), for painting the glyphs; null for other fonts.</summary>
    public Lazy<PdfType3Glyphs?>? Bitmaps { get; init; }

    /// <summary>The glyph name a code is given, or null.</summary>
    public string? NameOf(int code) => Names is { } names && code >= 0 && code < names.Count ? names[code] : null;

    public double Width(int code) => (code >= FirstChar && (long)code - FirstChar < Widths.Length ? Widths[code - FirstChar] : MissingWidth) * WidthScale;
}

/// <summary>What one page paints (white paint is left out), and how much of it pictures cover.</summary>
internal sealed class PdfPage
{
    public List<PdfGlyph> Glyphs { get; } = new();
    public List<PdfLine> Lines { get; } = new();
    public List<PdfFill> Fills { get; } = new();
    public List<PdfText> Texts { get; } = new();
    public double ImageArea { get; set; }
    public double Area { get; set; }
    /// <summary>The page's /Rotate in degrees (clockwise), for turning its pictures upright.</summary>
    public int Rotate { get; set; }
    /// <summary>The pictures the page paints (decoded only when the page is read as pictures).</summary>
    public List<PdfImageRef> Images { get; } = new();
    /// <summary>Staves found in the page picture (set by RasterPageReader); null = find them in the drawn lines.</summary>
    public List<PdfStaff>? Staves { get; set; }
    /// <summary>Frets, values and rests read from the page picture; null for a drawn page.</summary>
    public RasterReading? Raster { get; set; }
}

/// <summary>The pages of one PDF and the fonts their glyphs name.</summary>
internal sealed class PdfPageSet
{
    public List<PdfPage> Pages { get; } = new();
    public List<PdfFontInfo> Fonts { get; } = new();
}
