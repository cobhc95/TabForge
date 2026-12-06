using System.Globalization;
using TabForge.Services.Files;
using System.Xml;

namespace TabForge.Services.Import;

// Owns: reading an SVG file (as Inkscape, MuseScore and web tab sites save score pages) into the drawn-page model: paths (all commands,
//   curves flattened, arcs as chords), lines, polylines, polygons, rectangles, circles and ellipses, filled and stroked, under nested
//   transforms and inherited styles; text kept as glyphs of a font with no program (VectorDigits paints its digits). No DTD, no external
//   references, bounded in elements and points.
// Does not own: reading the page (VectorPainter, RasterPageReader) or the song (PdfScoreImport).
// Tests: VectorPainterTests.
/// <summary>An SVG drawing as one PdfPage (points, y up), so it is painted and read like a drawn PDF page.</summary>
internal static class SvgPage
{
    private const int MaxElements = 200_000, MaxPathNumbers = 400_000, CurveSteps = 8;
    /// <summary>Points of all shapes of one file together (curves flattened): a path of millions of short commands is refused.</summary>
    private const long MaxPathPoints = 2_000_000;

    private static InvalidDataException TooManyPoints() => new("The SVG file has too many path points.");

    /// <summary>The page an SVG file draws (with one plain font for its text), or an exception with the plain message when it is no SVG.</summary>
    public static PdfPageSet Read(byte[] raw, ImportContext context)
    {
        var set = new PdfPageSet();
        set.Fonts.Add(new PdfFontInfo("SVG text", Array.Empty<double>(), 0, 556, false, 0.001));
        var page = new PdfPage();
        set.Pages.Add(page);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, MaxCharactersInDocument = 64_000_000 };
        var styles = new Stack<Style>();
        styles.Push(new Style(PdfContent.Matrix.Identity, true, false, 1, 16, false));
        var elements = 0;
        long pathPoints = 0;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(raw, false), settings);
            var advanced = false;   // a text element's content was read, which already moved the reader on
            while (advanced || reader.Read())
            {
                advanced = false;
                if (reader.NodeType == XmlNodeType.EndElement) { if (styles.Count > 1) styles.Pop(); continue; }
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (++elements > MaxElements) throw new InvalidDataException("The SVG file has too many elements.");
                if ((elements & 1023) == 0) context.Check();
                var style = Inherit(styles.Peek(), reader);
                var name = reader.LocalName;
                if (name == "text") { advanced = !reader.IsEmptyElement; Text(reader, style, page); continue; }
                else if (!style.Hidden) Shape(name, reader, style, page, ref pathPoints);
                if (!reader.IsEmptyElement) styles.Push(style);
            }
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("This SVG file could not be read: " + ex.Message, ex);
        }
        page.Area = 1;
        if (page.Lines.Count + page.Fills.Count + page.Glyphs.Count == 0) throw new InvalidDataException(PdfScoreImport.NoTabStaff);
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var l in page.Lines) { minX = Math.Min(minX, l.MinX); maxX = Math.Max(maxX, l.MaxX); minY = Math.Min(minY, l.MinY); maxY = Math.Max(maxY, l.MaxY); }
        foreach (var f in page.Fills) { minX = Math.Min(minX, f.MinX); maxX = Math.Max(maxX, f.MaxX); minY = Math.Min(minY, f.MinY); maxY = Math.Max(maxY, f.MaxY); }
        page.Area = minX < maxX && minY < maxY ? (maxX - minX) * (maxY - minY) : 1;
        return set;
    }

    /// <summary>What an element draws with: its matrix to the page (y flipped), whether it fills and strokes, the stroke width and font size.</summary>
    private sealed record Style(PdfContent.Matrix Matrix, bool Fill, bool Stroke, double StrokeWidth, double FontSize, bool Hidden);

    private static Style Inherit(Style parent, XmlReader reader)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in new[] { "fill", "stroke", "stroke-width", "font-size", "display", "visibility" })
            if (reader.GetAttribute(key) is { } value) properties[key] = value;
        if (reader.GetAttribute("style") is { } css)
            foreach (var part in css.Split(';'))
                if (part.Split(':', 2) is [var k, var v]) properties[k.Trim()] = v.Trim();
        var matrix = parent.Matrix;
        if (reader.GetAttribute("transform") is { } transform) matrix = Transform(transform).Times(matrix);
        if (reader.LocalName == "svg" && parent.Matrix == PdfContent.Matrix.Identity) matrix = new PdfContent.Matrix(1, 0, 0, -1, 0, 0);   // y down to y up
        bool Paints(string key, bool inherited) => properties.TryGetValue(key, out var v) ? v != "none" && !IsWhite(v) : inherited;
        var hidden = parent.Hidden || properties.GetValueOrDefault("display") == "none" || properties.GetValueOrDefault("visibility") == "hidden"
            || reader.LocalName is "defs" or "clipPath" or "mask" or "symbol" or "metadata" or "title" or "desc" or "marker" or "pattern";
        return new Style(matrix, Paints("fill", parent.Fill), Paints("stroke", parent.Stroke),
            properties.TryGetValue("stroke-width", out var sw) ? Length(sw, parent.StrokeWidth) : parent.StrokeWidth,
            properties.TryGetValue("font-size", out var fs) ? Length(fs, parent.FontSize) : parent.FontSize, hidden);
    }

    /// <summary>Whether a colour is paper: white or any light tint (a page background drawn behind the digits), like PdfContent's white.</summary>
    private static bool IsWhite(string colour)
    {
        var c = colour.Trim().ToLowerInvariant();
        if (c is "white" or "ivory" or "snow" or "whitesmoke") return true;
        int r, g, b;
        if (c.StartsWith('#') && c.Length is 4 or 7 && int.TryParse(c[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            (r, g, b) = c.Length == 7 ? (hex >> 16 & 255, hex >> 8 & 255, hex & 255) : ((hex >> 8 & 15) * 17, (hex >> 4 & 15) * 17, (hex & 15) * 17);
        else if (c.StartsWith("rgb(", StringComparison.Ordinal) && Numbers(c[4..]) is [var cr, var cg, var cb, ..]) (r, g, b) = ((int)cr, (int)cg, (int)cb);
        else return false;
        return PdfImageRef.Grey(r, g, b) >= 0.9 * 255;
    }

    private static double Length(string text, double fallback)
    {
        var digits = new string(text.TakeWhile(c => char.IsDigit(c) || c is '.' or '-' or '+' or 'e' or 'E').ToArray());
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : fallback;
    }

    private static double Attr(XmlReader reader, string name, double fallback = 0) => reader.GetAttribute(name) is { } v ? Length(v, fallback) : fallback;

    /// <summary>A transform list ("matrix(...) translate(...) scale(...) rotate(...)") as one matrix, applied right to left as SVG does.</summary>
    private static PdfContent.Matrix Transform(string text)
    {
        var result = PdfContent.Matrix.Identity;
        foreach (var part in text.Split(')', StringSplitOptions.RemoveEmptyEntries))
        {
            var open = part.IndexOf('(');
            if (open < 0) continue;
            var kind = part[..open].Trim().TrimStart(',').Trim();
            var n = Numbers(part[(open + 1)..]);
            double N(int i, double fallback = 0) => i < n.Count ? n[i] : fallback;
            var m = kind switch
            {
                "matrix" when n.Count == 6 => new PdfContent.Matrix(n[0], n[1], n[2], n[3], n[4], n[5]),
                "translate" => new PdfContent.Matrix(1, 0, 0, 1, N(0), N(1)),
                "scale" => new PdfContent.Matrix(N(0, 1), 0, 0, N(1, N(0, 1)), 0, 0),
                "rotate" => Rotate(N(0), N(1), N(2)),
                _ => PdfContent.Matrix.Identity,
            };
            result = m.Times(result);
        }
        return result;
    }

    private static PdfContent.Matrix Rotate(double degrees, double cx, double cy)
    {
        double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return new PdfContent.Matrix(1, 0, 0, 1, -cx, -cy).Times(new PdfContent.Matrix(c, s, -s, c, 0, 0)).Times(new PdfContent.Matrix(1, 0, 0, 1, cx, cy));
    }

    private static List<double> Numbers(string text)
    {
        var numbers = new List<double>();
        var at = 0;
        while (at < text.Length && numbers.Count < MaxPathNumbers)
        {
            if (!(char.IsDigit(text[at]) || text[at] is '-' or '+' or '.')) { at++; continue; }
            var start = at++;
            var dot = text[start] == '.';
            while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.' && !dot || text[at] is 'e' or 'E'
                || text[at] is '-' or '+' && text[at - 1] is 'e' or 'E'))
            {
                if (text[at] == '.') dot = true;
                at++;
            }
            if (double.TryParse(text.AsSpan(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) numbers.Add(v);
        }
        return numbers;
    }

    private static void Shape(string name, XmlReader reader, Style style, PdfPage page, ref long pathPoints)
    {
        var subpaths = new List<(List<double> Points, bool Closed)>();
        switch (name)
        {
            case "path": subpaths = PathData(reader.GetAttribute("d") ?? "", MaxPathPoints - pathPoints); break;
            case "line":
                subpaths.Add((new List<double> { Attr(reader, "x1"), Attr(reader, "y1"), Attr(reader, "x2"), Attr(reader, "y2") }, false));
                break;
            case "polyline" or "polygon": subpaths.Add((Numbers(reader.GetAttribute("points") ?? ""), name == "polygon")); break;
            case "rect":
                {
                    double x = Attr(reader, "x"), y = Attr(reader, "y"), rw = Attr(reader, "width"), rh = Attr(reader, "height");
                    if (rw > 0 && rh > 0) subpaths.Add((new List<double> { x, y, x + rw, y, x + rw, y + rh, x, y + rh }, true));
                    break;
                }
            case "circle" or "ellipse":
                {
                    double cx = Attr(reader, "cx"), cy = Attr(reader, "cy"), rx = Attr(reader, name == "circle" ? "r" : "rx"), ry = Attr(reader, name == "circle" ? "r" : "ry");
                    if (rx <= 0 || ry <= 0) break;
                    var points = new List<double>();
                    for (var i = 0; i < 24; i++) { points.Add(cx + rx * Math.Cos(i * Math.PI / 12)); points.Add(cy + ry * Math.Sin(i * Math.PI / 12)); }
                    subpaths.Add((points, true));
                    break;
                }
            default: return;
        }
        foreach (var (drawn, _) in subpaths) pathPoints += drawn.Count / 2;
        if (pathPoints > MaxPathPoints) throw TooManyPoints();
        var m = style.Matrix;
        var placed = subpaths.Where(s => s.Points.Count >= 4).Select(s =>
        {
            var p = new double[s.Points.Count / 2 * 2];
            for (var i = 0; i + 1 < s.Points.Count; i += 2) (p[i], p[i + 1]) = m.Apply(s.Points[i], s.Points[i + 1]);
            return (Points: p, s.Closed);
        }).ToList();
        if (placed.Count == 0) return;
        var scale = Math.Sqrt(Math.Abs(m.A * m.D - m.B * m.C));
        if (style.Stroke)
            foreach (var (p, closed) in placed)
            {
                var n = p.Length / 2;
                for (var i = 0; i < (closed && n > 2 ? n : n - 1) && page.Lines.Count < InputLimits.MaxPdfOperatorsPerPage; i++)
                {
                    var j = (i + 1) % n;
                    page.Lines.Add(new PdfLine(p[2 * i], p[2 * i + 1], p[2 * j], p[2 * j + 1], style.StrokeWidth * scale));
                }
            }
        if (!style.Fill || name == "line") return;
        var outline = placed.Where(s => s.Points.Length >= 6).Select(s => s.Points).ToList();
        if (outline.Count == 0) return;
        double minX = outline.Min(o => Enumerable.Range(0, o.Length / 2).Min(i => o[2 * i])), maxX = outline.Max(o => Enumerable.Range(0, o.Length / 2).Max(i => o[2 * i]));
        double minY = outline.Min(o => Enumerable.Range(0, o.Length / 2).Min(i => o[2 * i + 1])), maxY = outline.Max(o => Enumerable.Range(0, o.Length / 2).Max(i => o[2 * i + 1]));
        var simple = outline.Count == 1 && outline[0].Length is 8 or 10;
        double w = maxX - minX, h = maxY - minY;
        // A thin filled bar (a staff or bar line drawn as a rectangle) is read as a line too, as PdfContent does for a PDF.
        if (simple && Math.Min(w, h) <= 1.2 && Math.Max(w, h) >= 3 * Math.Max(Math.Min(w, h), 0.01))
            page.Lines.Add(w >= h ? new PdfLine(minX, (minY + maxY) / 2, maxX, (minY + maxY) / 2, h) : new PdfLine((minX + maxX) / 2, minY, (minX + maxX) / 2, maxY, w));
        if (page.Fills.Count < InputLimits.MaxPdfOperatorsPerPage)
            page.Fills.Add(new PdfFill(minX, minY, maxX, maxY, simple ? outline[0] : null, !simple) { Outline = outline });
    }

    /// <summary>The subpaths of path data, every command read (curves flattened, an arc as its chord), in user units; more than
    /// <paramref name="allowed"/> points refuse the file.</summary>
    private static List<(List<double> Points, bool Closed)> PathData(string d, long allowed)
    {
        var result = new List<(List<double>, bool)>();
        List<double>? current = null;
        double x = 0, y = 0, startX = 0, startY = 0, lastCx = 0, lastCy = 0;
        var previous = ' ';
        var at = 0;
        long made = 0;
        var numbers = new List<double>();
        while (at < d.Length)
        {
            var command = d[at];
            if (!char.IsLetter(command)) { at++; continue; }
            var end = at + 1;
            while (end < d.Length && !(char.IsLetter(d[end]) && d[end] is not ('e' or 'E'))) end++;
            numbers = Numbers(d[(at + 1)..end]);
            at = end;
            var relative = char.IsLower(command);
            var upper = char.ToUpperInvariant(command);
            var k = 0;
            void Point(double px, double py)
            {
                if (++made > allowed) throw TooManyPoints();
                current ??= new List<double>();
                current.Add(px); current.Add(py);
                x = px; y = py;
            }
            void Curve(double x1, double y1, double x2, double y2, double x3, double y3)
            {
                double x0 = x, y0 = y;
                for (var s = 1; s <= CurveSteps; s++)
                {
                    double t = (double)s / CurveSteps, u = 1 - t;
                    Point(u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3, u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3);
                }
                lastCx = x2; lastCy = y2;
            }
            double Rx(double v) => relative ? x + v : v;
            double Ry(double v) => relative ? y + v : v;
            if (upper == 'Z')
            {
                if (current is { Count: >= 4 }) result.Add((current, true));
                current = null;
                x = startX; y = startY;
                previous = upper;
                continue;
            }
            do
            {
                switch (upper)
                {
                    case 'M' when k + 1 < numbers.Count:
                        if (k == 0)
                        {
                            if (current is { Count: >= 4 }) result.Add((current, false));
                            current = null;
                            Point(Rx(numbers[0]), Ry(numbers[1]));
                            (startX, startY) = (x, y);
                        }
                        else Point(Rx(numbers[k]), Ry(numbers[k + 1]));
                        k += 2;
                        break;
                    case 'L' when k + 1 < numbers.Count: Point(Rx(numbers[k]), Ry(numbers[k + 1])); k += 2; break;
                    case 'H' when k < numbers.Count: Point(Rx(numbers[k]), y); k++; break;
                    case 'V' when k < numbers.Count: Point(x, Ry(numbers[k])); k++; break;
                    case 'C' when k + 5 < numbers.Count:
                        Curve(Rx(numbers[k]), Ry(numbers[k + 1]), Rx(numbers[k + 2]), Ry(numbers[k + 3]), Rx(numbers[k + 4]), Ry(numbers[k + 5]));
                        k += 6;
                        break;
                    case 'S' when k + 3 < numbers.Count:
                        {
                            double x1 = previous is 'C' or 'S' ? 2 * x - lastCx : x, y1 = previous is 'C' or 'S' ? 2 * y - lastCy : y;
                            Curve(x1, y1, Rx(numbers[k]), Ry(numbers[k + 1]), Rx(numbers[k + 2]), Ry(numbers[k + 3]));
                            k += 4;
                            previous = 'S';
                            break;
                        }
                    case 'Q' when k + 3 < numbers.Count:
                        {
                            double qx = Rx(numbers[k]), qy = Ry(numbers[k + 1]), ex = Rx(numbers[k + 2]), ey = Ry(numbers[k + 3]);
                            Curve(x + 2.0 / 3 * (qx - x), y + 2.0 / 3 * (qy - y), ex + 2.0 / 3 * (qx - ex), ey + 2.0 / 3 * (qy - ey), ex, ey);
                            k += 4;
                            break;
                        }
                    case 'T' when k + 1 < numbers.Count: Point(Rx(numbers[k]), Ry(numbers[k + 1])); k += 2; break;
                    case 'A' when k + 6 < numbers.Count: Point(Rx(numbers[k + 5]), Ry(numbers[k + 6])); k += 7; break;
                    default: k = numbers.Count + 1; break;
                }
                if (upper != 'S') previous = upper;
            } while (k < numbers.Count);
        }
        if (current is { Count: >= 4 }) result.Add((current, false));
        return result;
    }

    /// <summary>The characters of a text element (its own and its tspans') as glyphs of the plain font, placed by x, y and text-anchor.</summary>
    private static void Text(XmlReader reader, Style style, PdfPage page)
    {
        double x = Attr(reader, "x"), y = Attr(reader, "y");
        var anchor = reader.GetAttribute("text-anchor") ?? (reader.GetAttribute("style") is { } css && css.Contains("text-anchor:middle", StringComparison.Ordinal) ? "middle" : "start");
        var content = reader.IsEmptyElement ? "" : reader.ReadInnerXml();
        var text = System.Text.RegularExpressions.Regex.Replace(content, "<[^>]*>", "", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        if (text.Length == 0 || style.Hidden || !style.Fill && !style.Stroke) return;
        var m = style.Matrix;
        var size = style.FontSize * Math.Sqrt(Math.Abs(m.A * m.D - m.B * m.C));
        var advance = 0.556 * style.FontSize;
        var start = anchor == "middle" ? x - advance * text.Length / 2 : anchor == "end" ? x - advance * text.Length : x;
        for (var i = 0; i < text.Length && page.Glyphs.Count < InputLimits.MaxPdfGlyphsPerPage; i++)
        {
            var (px, py) = m.Apply(start + i * advance, y);
            page.Glyphs.Add(new PdfGlyph(0, text[i], px, py, size));
        }
    }
}
