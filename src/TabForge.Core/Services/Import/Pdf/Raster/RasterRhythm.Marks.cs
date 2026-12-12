namespace TabForge.Services.Import;

// Owns: the rests of a notation staff (whole, half, quarter, eighth, sixteenth, with their dots) and the marks over and under its
//   notes (accents and the like, read at the bar lines), with the tuplet brackets beside them.
// Does not own: the staff's heads, stems, beams and signatures (RasterRhythm.cs) or what the reader makes of them (RasterPageReader).
// Tests: none of its own; measured by the PDF round-trip harness.
internal sealed partial class RasterRhythm
{
    /// <summary>Rests: a solid block hanging from the second line (whole) or sitting on the middle line (half); hole-free patches inside the
    /// staff told by height and their thick spots (quarter: zigzag, eighth: one hook, sixteenth: two hooks).</summary>
    private void ReadRests()
    {
        var holeFree = new HashSet<int>();
        foreach (var b in _blobs.Blobs)
        {
            if (InHeader(b.CentreX) || b.CentreY < _staff.Top - 0.5 * _s || b.CentreY > _staff.Bottom + 0.5 * _s) continue;
            double w = b.Width / _s, h = b.Height / _s;
            if (w is >= 0.8 and <= 1.6 && h is >= 0.3 and <= 0.75 && b.Pixels >= 0.8 * b.Width * b.Height)
            {
                if (Math.Abs(b.Top - _staff.Ys[1]) <= 0.3 * _s) _result.Rests.Add((b.CentreX, 1, b.CentreY, RestDot(b)));
                else if (Math.Abs(b.Bottom - _staff.Ys[2]) <= 0.3 * _s) _result.Rests.Add((b.CentreX, 2, b.CentreY, RestDot(b)));
                continue;
            }
            if (w is < 0.6 or > 1.3 || h is < 1.2 or > 3.0 || RasterGlyphs.Features(_page, _blobs, b).Holes > 0) continue;
            if (_result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 0.8 * _s)) continue;
            // A key's sharp, natural or flat after the header has a rest's height and thick spots (its bars), but its uprights tell it.
            if (RasterPitch.Shape(_blobs, b, _s) is '#' or 'n' or 'b') continue;
            // A fingering digit stands just left of its head and level with it; a rest keeps clear of the heads at its height.
            if (_result.Notes.Any(n => n.X - b.Right >= 0 && n.X - b.Right <= 1.5 * _s
                && n.HeadSpans is { } spans && spans.Any(h => h.Bottom >= b.Top && h.Top <= b.Bottom))) continue;
            var spots = ThickSpots(b);
            // A quarter rest zigzags: its rows swing right and left again at least twice (a thin one shows no thick spots).
            var value = h >= 1.9 && h <= 2.9 && (spots >= 3 || Turns(b) >= 2) ? 4 : h <= 2.2 && spots == 1 ? 8 : h >= 2.2 && spots == 2 ? 16 : 0;
            if (value > 0) _result.Rests.Add((b.CentreX, value, b.CentreY, RestDot(b)));
        }
    }

    /// <summary>1 when a dot stands 0.1 to 1.3 spacings right of the rest <paramref name="rest"/>, level with it or in the space over it; the note in the same column
    /// that took that dot for its own (a dotted rest of one voice over a note of the other) loses it.</summary>
    private int RestDot(RasterBlob rest)
    {
        var dots = _blobs.Blobs.Where(b => b.Width >= 0.2 * _s && b.Width <= 0.6 * _s && b.Height >= 0.2 * _s && b.Height <= 0.6 * _s
            && b.Pixels >= 0.5 * b.Width * b.Height && b.Left >= rest.Right + 0.1 * _s && b.Left <= rest.Right + 1.3 * _s
            && b.CentreY >= rest.Top - 0.8 * _s && b.CentreY <= rest.Bottom + 0.3 * _s).Take(1).ToList();
        if (dots.Count == 0) return 0;
        var dot = dots[0];
        for (var i = 0; i < _result.Notes.Count; i++)
        {
            var n = _result.Notes[i];
            if (n.Dots == 0 || Math.Abs(n.X - rest.CentreX) > 1.5 * _s || n.HeadSpans is not { } spans) continue;
            if (dot.CentreY >= spans.Min(h => h.Top) - 0.7 * _s && dot.CentreY <= spans.Max(h => h.Bottom) + 0.2 * _s && dot.Left > n.X)
                _result.Notes[i] = n with { Dots = 0 };
        }
        return 1;
    }

    /// <summary>How often the middle of a patch's rows changes direction across (by at least 0.15 spacings each way).</summary>
    private int Turns(RasterBlob b)
    {
        int turns = 0, direction = 0;
        double? anchor = null;
        for (var y = b.Top; y <= b.Bottom; y++)
        {
            var xs = Enumerable.Range(b.Left, b.Width).Where(x => _blobs.LabelAt(x, y) == b.Label).ToList();
            if (xs.Count == 0) continue;
            var mid = xs.Average();
            if (anchor is null) { anchor = mid; continue; }
            var move = mid - anchor.Value;
            if (Math.Abs(move) < 0.15 * _s) continue;
            var now = Math.Sign(move);
            if (direction != 0 && now != direction) turns++;
            direction = now;
            anchor = mid;
        }
        return turns;
    }

    /// <summary>Groups of rows of a patch that hold a pixel whose ink runs at least 0.3 spacings both ways.</summary>
    private int ThickSpots(RasterBlob b)
    {
        int groups = 0, last = -2;
        for (var y = b.Top; y <= b.Bottom; y++)
        {
            var thick = false;
            for (var x = b.Left; x <= b.Right && !thick; x++)
                thick = _blobs.LabelAt(x, y) == b.Label && Across(x, y) >= 0.3 * _s && Down(x, y) >= 0.3 * _s;
            if (!thick) continue;
            if (y - last > 1) groups++;
            last = y;
        }
        return groups;
    }

    /// <summary>Tuplet-number candidates: digit-sized patches outside the staff (inside it with a bracket), beyond a nearby stem's end (within 3 spacings of it) and not
    /// at a bar line (bar numbers), with the bracket either side of them (a thin run of ink level with the number) as their range, else the
    /// 1.2 spacings around them.</summary>
    private void ReadMarks(List<RasterVertical> bars)
    {
        foreach (var b in _blobs.Blobs)
        {
            if (b.Height < 0.6 * _s || b.Height > 1.4 * _s || b.Width < 0.35 * _s || b.Width > 1.0 * _s) continue;
            // Inside the staff (low notes' tuplets) only with its bracket out both sides.
            var inside = b.Bottom > _staff.Top - 0.3 * _s && b.Top < _staff.Bottom + 0.3 * _s;
            if (bars.Any(v => v.Top <= _staff.Bottom && v.Bottom >= _staff.Top && b.Left - v.X >= -0.2 * _s && b.Left - v.X <= 1.5 * _s)) continue;   // this staff's bar lines only
            if (!_result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 3.5 * _s && (n.Up ? b.Bottom < n.Far && b.Bottom > Math.Min(n.Far, _staff.Top) - 3 * _s : b.Top > n.Far && b.Top < Math.Max(n.Far, _staff.Bottom) + 3 * _s)))
                continue;
            double from = b.CentreX - 1.2 * _s, to = b.CentreX + 1.2 * _s;
            (int L, int R)? bracket = null;
            // A bracket level with the number or with its foot; the shortest run found (a row lower may run on along a beam or staff line).
            for (var y = (int)(b.CentreY - 0.4 * _s); y <= b.Bottom + 0.25 * _s; y++)
                if (Bracket(b.Left - 1, y, -1) is { } l && Bracket(b.Right + 1, y, 1) is { } r && r - l > 2.5 * _s && (bracket is null || r - l < bracket.Value.R - bracket.Value.L))
                    bracket = (l, r);
            if (inside && bracket is null) continue;
            if (bracket is { } found) (from, to) = (Math.Min(from, found.L), Math.Max(to, found.R));
            _result.Marks.Add(new RasterMark(RasterGlyphs.Features(_page, _blobs, b), from, to));
        }
    }

    /// <summary>Accents: a ">" (about a spacing wide, half as tall: ink at the left's top and foot and at the right's middle, none at the
    /// left's middle) over a note's top (its stem's end when up, else its top head), within 3 spacings of it or of the staff's top line.</summary>
    private void ReadAccents()
    {
        foreach (var b in _blobs.Blobs)
        {
            if (b.Width < 0.5 * _s || b.Width > 1.3 * _s || b.Height < 0.3 * _s || b.Height > 0.9 * _s || b.Width < b.Height) continue;
            var over = _result.Notes.Any(n => Math.Abs(n.X - b.CentreX) < 1.0 * _s
                && (n.Up ? n.Far : n.HeadSpans is { Length: > 0 } heads ? heads.Min(h => h.Top) : double.NaN) is var top && !double.IsNaN(top)
                && b.Bottom < top && b.Bottom > Math.Min(top, _staff.Top) - 3 * _s);
            if (!over) continue;
            bool Ink(double fx, double fy0, double fy1)
            {
                var x = (int)Math.Round(b.Left + fx * (b.Width - 1));
                for (var y = (int)Math.Round(b.Top + fy0 * (b.Height - 1)); y <= (int)Math.Round(b.Top + fy1 * (b.Height - 1)); y++)
                    if (_blobs.LabelAt(x, y) == b.Label) return true;
                return false;
            }
            if (Ink(0.08, 0, 0.25) && Ink(0.08, 0.75, 1) && !Ink(0.08, 0.4, 0.6) && Ink(0.92, 0.35, 0.65) && !Ink(0.92, 0, 0.15) && !Ink(0.92, 0.85, 1))
                _result.Accents.Add(b.CentreX);
        }
    }

    /// <summary>The far end of a bracket line that starts within 0.6 spacings of <paramref name="x"/> going in <paramref name="direction"/>, or null.</summary>
    private int? Bracket(int x, int y, int direction)
    {
        var gap = 0;
        // A bracket is a hairline: it is read at the staff-line level, which keeps its grey anti-aliased pixels.
        bool Line(int px) => px >= 0 && px < _page.Width && y >= 0 && y < _page.Height && _page.At(px, y) <= _page.LineLevel;
        while (!Line(x) && gap++ < 0.6 * _s) x += direction;
        if (!Line(x) || Down(x, y) > 0.3 * _s) return null;
        while (Line(x + direction)) x += direction;
        return x;
    }
}
