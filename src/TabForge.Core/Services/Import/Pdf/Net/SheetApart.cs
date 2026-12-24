namespace TabForge.Services.Import;

// Owns: taking what hangs from a neighbouring staff out of the picture while one system is read: on closely printed pages the low notes of the
//   line above stand where high notes of this line would.
// Does not own: which staves belong together (SheetReader) or the cutting itself (SheetStrips).
// Tests: SheetReaderTests.
internal static class SheetApart
{
    private const float Dark = .35f;
    private const double Clear = .3, Widest = 24;        // line distances: how far off its last line a staff ends, and gaps too wide to matter

    /// <summary>Wipes from <paramref name="page"/> all ink joined to <paramref name="other"/> on the side of <paramref name="own"/>, except what joins the
    /// two, unless it is a plain stroke: a bar line drawn through both staves ends at its own staff then, as anywhere else. Returns what stood there, for <see cref="Restore"/>.</summary>
    public static List<(int At, float Was)> Wipe(SheetPlane page, SheetStaff own, SheetStaff other)
    {
        var wiped = new List<(int, float)>();
        var below = own.Y > other.Y;
        var line = other.Height / (other.Lines - 1);
        Func<double, double> from = below ? other.Bottom : other.Top, to = below ? own.Top : own.Bottom;
        int x0 = (int)Math.Max(0, other.Left - line), x1 = (int)Math.Min(page.Width - 1, other.Right + line);
        if (x1 - x0 < 8 * line || line < 3) return wiped;
        var way = below ? 1 : -1;
        var starts = Enumerable.Range(x0, x1 - x0 + 1).Select(x => (int)Math.Round(from(x) + way * Clear * line)).ToArray();
        var ends = Enumerable.Range(x0, x1 - x0 + 1).Select(x => (int)Math.Round(to(x) - way * Clear * line)).ToArray();
        int y0 = Math.Max(0, Math.Min(starts.Min(), ends.Min())), y1 = Math.Min(page.Height - 1, Math.Max(starts.Max(), ends.Max()));
        if (y1 - y0 < line || y1 - y0 > Widest * line) return wiped;
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var part = new SheetPlane(w, h);
        for (var y = 0; y < h; y++) page.Values.AsSpan((y0 + y) * page.Width + x0, w).CopyTo(part.Values.AsSpan(y * w, w));
        var ink = part.Ink();
        var seen = new bool[w * h];
        var paper = default(SheetPlane);
        var some = new List<int>();
        for (var x = 0; x < w; x++)
        {
            var first = (starts[x] - y0) * w + x;
            if (first < 0 || first >= seen.Length || seen[first] || ink.Values[first] < Dark) continue;
            some.Clear();
            some.Add(first);
            seen[first] = true;
            var joined = false;
            for (var i = 0; i < some.Count; i++)
            {
                int cx = some[i] % w, cy = some[i] / w;
                if ((ends[cx] - y0 - cy) * way <= 0) { joined = true; continue; }
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = cx + dx, ny = cy + dy, at = ny * w + nx;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h || seen[at] || ink.Values[at] < Dark || (ny + y0 - starts[nx]) * way < 0) continue;
                        seen[at] = true;
                        some.Add(at);
                    }
            }
            if (joined && some.Max(at => at % w) - some.Min(at => at % w) > line) continue;
            paper ??= part.Extreme((int)(1.5 * line) | 1, (int)(1.5 * line) | 1, true);
            var edge = Math.Max(1, (int)Math.Round(.12 * line));                    // the grey rim of the ink too
            foreach (var at in some)
                for (var dy = -edge; dy <= edge; dy++)
                    for (var dx = -edge; dx <= edge; dx++)
                    {
                        int nx = at % w + dx, ny = at / w + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        ref var value = ref page.Values[(ny + y0) * page.Width + nx + x0];
                        if (value == paper[ny, nx]) continue;
                        wiped.Add(((ny + y0) * page.Width + nx + x0, value));
                        value = paper[ny, nx];
                    }
        }
        return wiped;
    }

    public static void Restore(SheetPlane page, List<(int At, float Was)> wiped)
    {
        for (var i = wiped.Count - 1; i >= 0; i--) page.Values[wiped[i].At] = wiped[i].Was;
    }
}
