namespace TabForge.Services.Import;

// Owns: a small-print piano page's bar lines, found in the gap between the hands of each pair of staves.
// Does not own: the staves (RasterPageReader.cs) or the reading of the notes (RasterNotation).
// Tests: none of its own.
internal static partial class RasterPageReader
{
    // A thin piano barline may be broken on either staff yet visible in the gap between the hands.
    private static List<RasterVertical>? PianoLines(RasterPage page, List<RasterStaff> staves)
    {
        if (page.Scale < 3 || page.TabSpacing > 0 || staves.Count < 2 || staves.Count % 2 != 0 ||
            staves.Any(s => s.IsTab || s.Spacing / page.Scale is < 2.6 or > 5.3)) return null;
        var result = new List<RasterVertical>();
        for (var i = 0; i < staves.Count; i += 2)
        {
            var a = staves[i];
            var b = staves[i + 1];
            var sp = a.Spacing;
            if (b.Top - a.Bottom > 13 * sp || Math.Abs(a.Left - b.Left) > 3 * sp || Math.Abs(a.Right - b.Right) > 3 * sp) return null;
            var top = (int)a.Top;
            var bottom = (int)b.Bottom;
            var bars = new List<double>();
            for (int x = Math.Max(0, (int)(Math.Min(a.Left, b.Left) - 2.5 * sp)); x <= a.Right && x < page.Width; x += page.Scale)
            {
                var ink = 0;
                for (int y = top; y <= bottom; y += page.Scale)
                    if (page.At(x, y) < page.Paper - 30) ink++;
                if (ink * page.Scale < (bottom - top) * 0.86) continue;
                var middle = 0;
                for (int y = (int)a.Bottom; y < b.Top; y += page.Scale)
                    if (page.At(x, y) < page.Paper - 30) middle++;
                if (middle * page.Scale < (b.Top - a.Bottom) * 0.88) continue;
                if (bars.Count == 0 || x - bars[^1] > 3.5 * sp) bars.Add(x);
            }
            if (bars.Count < 2 || bars[0] - a.Left > 3 * sp) return null;
            if (staves.Count == 2 && !Braced(page, a, b)) return null;
            foreach (var x in bars.Skip(1).Where(x => x > a.Left + 3 * sp && x < a.Right - 3.5 * sp))
                result.Add(new RasterVertical(x + page.Scale / 2.0, top, bottom, page.Scale));
            result.Add(new RasterVertical(a.Left, top, bottom, page.Scale));
        }
        return result;
    }
}
