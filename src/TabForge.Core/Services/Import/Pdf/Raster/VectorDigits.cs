namespace TabForge.Services.Import;

// Owns: drawing the digits 0-9 of a font the PDF does not embed (Helvetica, Times and the other standard fonts a tab program may name):
//   each digit as strokes of a plain sans-serif figure in em units, turned into filled outlines for VectorPainter.
// Does not own: painting (VectorPainter) or reading the digits back (DigitClassifier).
// Tests: VectorPainterTests.
/// <summary>Stand-in outlines for the digits of a font with no embedded program, so a tab drawn in such a font still paints its fret numbers.</summary>
internal static class VectorDigits
{
    private const double Height = 0.70, Stroke = 0.085;

    /// <summary>The contours (em units, origin at the baseline left) of the digit character <paramref name="code"/> drawn with strokes, or null for another code.</summary>
    public static List<double[]>? Outline(int code)
    {
        if (code is < '0' or > '9') return null;
        var contours = new List<double[]>();
        foreach (var path in Strokes(code - '0'))
            for (var i = 0; i + 3 < path.Length; i += 2)
                contours.Add(Segment(path[i], path[i + 1], path[i + 2], path[i + 3]));
        return contours;
    }

    /// <summary>A stroke from one point to the next as a rectangle a little longer than the segment, so joined segments leave no notch.</summary>
    private static double[] Segment(double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1, length = Math.Max(1e-6, Math.Sqrt(dx * dx + dy * dy)), half = Stroke / 2;
        double nx = -dy / length * half, ny = dx / length * half, ex = dx / length * half, ey = dy / length * half;
        return new[] { x1 - ex + nx, y1 - ey + ny, x2 + ex + nx, y2 + ey + ny, x2 + ex - nx, y2 + ey - ny, x1 - ex - nx, y1 - ey - ny };
    }

    /// <summary>An elliptical arc as a polyline from angle <paramref name="from"/> to <paramref name="to"/> (degrees, counter-clockwise from +x).</summary>
    private static double[] Arc(double cx, double cy, double rx, double ry, double from, double to)
    {
        const int steps = 12;
        var points = new double[2 * (steps + 1)];
        for (var i = 0; i <= steps; i++)
        {
            var a = (from + (to - from) * i / steps) * Math.PI / 180;
            points[2 * i] = cx + rx * Math.Cos(a);
            points[2 * i + 1] = cy + ry * Math.Sin(a);
        }
        return points;
    }

    private static double[] Join(params double[][] parts) => parts.SelectMany(p => p).ToArray();

    /// <summary>The polylines of each digit in a 0.55 by 0.70 em box.</summary>
    private static double[][] Strokes(int digit)
    {
        const double h = Height, w = 0.50, x0 = 0.04;
        return digit switch
        {
            0 => new[] { Arc(x0 + w / 2, h / 2, w / 2, h / 2, 0, 360) },
            1 => new[] { new[] { x0 + 0.12, h - 0.14, x0 + 0.30, h, x0 + 0.30, 0 } },
            2 => new[] { Join(Arc(x0 + w / 2, h - 0.17, w / 2, 0.17, 160, -20), new[] { x0, 0.0, x0 + w, 0 }) },
            3 => new[] { Arc(x0 + w / 2, h - 0.17, w / 2 - 0.02, 0.17, 150, -90), Arc(x0 + w / 2, 0.19, w / 2, 0.19, 90, -150) },
            4 => new[] { new[] { x0 + 0.38, 0, x0 + 0.38, h, x0, 0.22, x0 + w + 0.02, 0.22 } },
            5 => new[] { Join(new[] { x0 + w - 0.02, h, x0 + 0.06, h, x0 + 0.03, 0.40 }, Arc(x0 + w / 2, 0.22, w / 2, 0.22, 130, -150)) },
            6 => new[] { Join(Arc(x0 + w / 2, h / 2, w / 2, h / 2, 60, 200), Arc(x0 + w / 2, 0.22, w / 2, 0.22, 180, -180)) },
            7 => new[] { new[] { x0, h, x0 + w, h, x0 + 0.16, 0 } },
            8 => new[] { Arc(x0 + w / 2, h - 0.17, w / 2 - 0.04, 0.17, 0, 360), Arc(x0 + w / 2, 0.19, w / 2, 0.19, 0, 360) },
            _ => new[] { Join(Arc(x0 + w / 2, h - 0.22, w / 2, 0.22, 0, 360), Arc(x0 + w / 2, h / 2, w / 2, h / 2, 0, -140)) },
        };
    }
}
