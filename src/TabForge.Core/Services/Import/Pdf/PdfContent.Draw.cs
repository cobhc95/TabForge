using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: PdfContent's path building and painting operators: segments for strokes, points for a fill's box, flattened outlines (capped).
// Does not own: the page walk and text operators (PdfContent, PdfContent.Text) or what the shapes mean (PdfTabLayout).
// Tests: PdfImportTests, VectorPainterTests.
internal sealed partial class PdfContent
{
    /// <summary>The path being built, in page points: straight segments (for strokes) and every point (for the box of a fill).</summary>
    private sealed class PathBuilder
    {
        public readonly List<(double X1, double Y1, double X2, double Y2)> Segments = new();
        public readonly List<double> Points = new();
        /// <summary>Each subpath as drawn, curves flattened (for painting the shape; capped).</summary>
        public readonly List<List<double>> Outline = new();
        public const int MaxOutlinePoints = 4000;
        public int OutlinePoints;

        public void Trace(double x, double y)
        {
            if (Outline.Count == 0 || OutlinePoints >= MaxOutlinePoints) return;
            Outline[^1].Add(x);
            Outline[^1].Add(y);
            OutlinePoints++;
        }
        public (double X, double Y) Current, Start;
        public int SubpathStart;
        public int Subpaths;
        public bool Curved;

        public void Move((double X, double Y) p)
        {
            // A moveto with nothing drawn after it (Guitar Pro writes "0 842 m" before its curves) is no part of the shape.
            if (Subpaths > 0 && Points.Count - SubpathStart == 2) { Points.RemoveRange(SubpathStart, 2); Subpaths--; }
            Subpaths++;
            SubpathStart = Points.Count;
            Current = Start = p;
            Points.Add(p.X); Points.Add(p.Y);
            if (Outline.Count < 256) Outline.Add(new List<double>());
            Trace(p.X, p.Y);
        }

        public void Line((double X, double Y) p)
        {
            Segments.Add((Current.X, Current.Y, p.X, p.Y));
            Current = p;
            Points.Add(p.X); Points.Add(p.Y);
            Trace(p.X, p.Y);
        }

        public void Close()
        {
            if (Current != Start) Segments.Add((Current.X, Current.Y, Start.X, Start.Y));
            Current = Start;
        }

        public void Clear()
        {
            Segments.Clear(); Points.Clear(); Subpaths = 0; SubpathStart = 0; Curved = false; Outline.Clear(); OutlinePoints = 0;
        }
    }

    private bool PathOperator(string name, List<object?> o, PathBuilder path, ref State state)
    {
        var ctm = state.Ctm;
        var points = name switch { "m" or "l" => 1, "c" or "v" or "y" => 3, "re" => 4, _ => 0 };
        if (points > 0 && (_pathPoints += points) > InputLimits.MaxPdfPathPointsInAll) throw PdfDocument.Bad();
        switch (name)
        {
            case "cm":
                state.Ctm = new Matrix(Num(o, 0), Num(o, 1), Num(o, 2), Num(o, 3), Num(o, 4), Num(o, 5)).Times(state.Ctm);
                return true;
            case "w": state.LineWidth = Num(o, 0); return true;
            case "m": path.Move(ctm.Apply(Num(o, 0), Num(o, 1))); return true;
            case "l": if (path.Subpaths == 0) path.Move(ctm.Apply(Num(o, 0), Num(o, 1))); else path.Line(ctm.Apply(Num(o, 0), Num(o, 1))); return true;
            case "c": Curve(path, ctm, Num(o, 0), Num(o, 1), Num(o, 2), Num(o, 3), Num(o, 4), Num(o, 5)); return true;
            case "v": Curve(path, ctm, Num(o, 0), Num(o, 1), Num(o, 0), Num(o, 1), Num(o, 2), Num(o, 3)); return true;
            case "y": Curve(path, ctm, Num(o, 0), Num(o, 1), Num(o, 2), Num(o, 3), Num(o, 2), Num(o, 3)); return true;
            case "re":
                double x = Num(o, 0), y = Num(o, 1), w = Num(o, 2), h = Num(o, 3);
                path.Move(ctm.Apply(x, y)); path.Line(ctm.Apply(x + w, y)); path.Line(ctm.Apply(x + w, y + h)); path.Line(ctm.Apply(x, y + h)); path.Close();
                return true;
            case "h": path.Close(); return true;
            case "S": Paint(path, state, stroke: true, fill: false); return true;
            case "s": path.Close(); Paint(path, state, stroke: true, fill: false); return true;
            case "f" or "F" or "f*": Paint(path, state, stroke: false, fill: true); return true;
            case "B" or "B*": Paint(path, state, stroke: true, fill: true); return true;
            case "b" or "b*": path.Close(); Paint(path, state, stroke: true, fill: true); return true;
            case "n": path.Clear(); return true;
            default: return name is "W" or "W*" or "d" or "j" or "J" or "M" or "i" or "ri" or "gs" or "sh";
        }
    }

    private static void Curve(PathBuilder path, Matrix ctm, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        if (path.Subpaths == 0) path.Move(ctm.Apply(x1, y1));
        var (ax, ay) = ctm.Apply(x1, y1);
        var (bx, by) = ctm.Apply(x2, y2);
        path.Points.Add(ax); path.Points.Add(ay); path.Points.Add(bx); path.Points.Add(by);
        var end = ctm.Apply(x3, y3);
        var (sx, sy) = path.Current;
        for (var i = 1; i <= 8; i++)
        {
            double t = i / 8.0, u = 1 - t;
            path.Trace(u * u * u * sx + 3 * u * u * t * ax + 3 * u * t * t * bx + t * t * t * end.X, u * u * u * sy + 3 * u * u * t * ay + 3 * u * t * t * by + t * t * t * end.Y);
        }
        path.Current = end;
        path.Points.Add(end.X); path.Points.Add(end.Y);
        path.Curved = true;
    }

    private void Paint(PathBuilder path, State state, bool stroke, bool fill)
    {
        if (stroke && !IsWhite(state.StrokeGray))
        {
            var width = state.LineWidth * Math.Sqrt(Math.Abs(state.Ctm.A * state.Ctm.D - state.Ctm.B * state.Ctm.C));
            foreach (var (x1, y1, x2, y2) in path.Segments) AddLine(new PdfLine(x1, y1, x2, y2, width));
        }
        if (fill && !IsWhite(state.FillGray) && path.Points.Count >= 6) AddFill(path);
        path.Clear();
    }

    private void AddLine(PdfLine line)
    {
        if (_page.Lines.Count >= InputLimits.MaxPdfOperatorsPerPage) throw PdfDocument.Bad();
        _page.Lines.Add(line);
    }

    private void AddFill(PathBuilder path)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (var i = 0; i + 1 < path.Points.Count; i += 2)
        {
            minX = Math.Min(minX, path.Points[i]); maxX = Math.Max(maxX, path.Points[i]);
            minY = Math.Min(minY, path.Points[i + 1]); maxY = Math.Max(maxY, path.Points[i + 1]);
        }
        var simple = !path.Curved && path.Subpaths == 1 && path.Points.Count <= 16;
        // A thin filled bar is how some programs draw staff and bar lines: it is read as a line too.
        double w = maxX - minX, h = maxY - minY;
        if (!path.Curved && path.Points.Count is 8 or 10 && Math.Min(w, h) <= 1.2 && Math.Max(w, h) >= 3 * Math.Max(Math.Min(w, h), 0.01))
            AddLine(w >= h ? new PdfLine(minX, (minY + maxY) / 2, maxX, (minY + maxY) / 2, h) : new PdfLine((minX + maxX) / 2, minY, (minX + maxX) / 2, maxY, w));
        if (_page.Fills.Count >= InputLimits.MaxPdfOperatorsPerPage) throw PdfDocument.Bad();
        var outline = path.OutlinePoints < PathBuilder.MaxOutlinePoints ? path.Outline.Where(o => o.Count >= 6).Select(o => o.ToArray()).ToList() : null;
        _page.Fills.Add(new PdfFill(minX, minY, maxX, maxY, simple ? path.Points.ToArray() : null, path.Curved) { Outline = outline });
    }
}
