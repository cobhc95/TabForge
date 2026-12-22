namespace TabForge.Services.Import;

// Owns: finding the note heads of small printed notation in the original grey pixels.
// Does not own: the network itself (HeadNet, SmallHeadNetWeights) or normal-size heads (RasterNotation).
// Tests: none of its own.
// Small print loses stems and joins accidentals to staff lines. Search the original grey pixels for heads.
internal static class SmallPrint
{
    private static readonly Lazy<HeadNet?> Model = new(() => HeadNet.Decode(SmallHeadNetWeights.Text));
    private readonly record struct Head(double X, double Y, float Score, bool Hollow);

    public static void Read(RasterPage page, RasterStaff staff, RasterNotation notation, ImportContext context, IReadOnlyList<RasterStaff>? staves)
    {
        if (Model.Value is not { } net || staves is null || staves.Any(s => s.IsTab)) return;
        var sp = staff.Spacing;
        var stride = page.Scale / 2.0;
        var input = new float[HeadNet.Inputs];
        var hidden = new float[HeadNet.Hidden];
        var output = new float[HeadNet.Outputs];
        var candidates = new List<Head>();
        var first = staves[0] == staff || staves.Count > 1 && staves[1] == staff;
        var left = staff.Left + (first ? 8.8 : 4.6) * sp;
        var min = Math.Max(0, staff.Top - 3.3 * sp);
        var max = Math.Min(page.Height, staff.Bottom + 3.3 * sp);
        foreach (var other in staves)
        {
            if (other.Bottom < staff.Top) min = Math.Max(min, (other.Bottom + staff.Top) / 2);
            if (other.Top > staff.Bottom) max = Math.Min(max, (other.Top + staff.Bottom) / 2);
        }
        for (var y = Math.Floor(min / stride) * stride + stride / 2; y < max; y += stride)
        {
            context.Check();
            for (var x = Math.Floor(left / stride) * stride + stride / 2; x < staff.Right - sp * 0.65; x += stride)
            {
                if (page.At((int)x, (int)y) > page.Paper - 45 &&
                    page.At((int)(x - 0.5 * sp), (int)y) > page.Paper - 45) continue;
                HeadNet.Patch(page, x, y, sp * 1.5, input);
                net.Forward(input, hidden, output);
                var hollow = output[HeadNet.Hollow] > output[HeadNet.Filled];
                var score = output[hollow ? HeadNet.Hollow : HeadNet.Filled];
                if (first && x < left + 5 * sp && y < staff.Top - 1.5 * sp) continue;
                // Keep the original reading on dense noise rather than sorting unbounded candidates.
                if (candidates.Count >= 4096) return;
                if (score >= 0.92) candidates.Add(new Head(x, y, score, hollow));
            }
        }
        var heads = new List<Head>();
        foreach (var h in candidates.OrderByDescending(h => h.Score))
            if (!heads.Any(a => Math.Abs(a.X - h.X) < 0.85 * sp && Math.Abs(a.Y - h.Y) < 0.72 * sp)) heads.Add(h);
        var old = notation.Notes.ToArray();
        notation.Notes.Clear();
        var sorted = heads.OrderBy(h => h.X).ToArray();
        for (var i = 0; i < sorted.Length;)
        {
            var start = i++;
            while (i < sorted.Length && sorted[i].X - sorted[start].X < 0.65 * sp) i++;
            var group = sorted[start..i];
            var x = group.Average(h => h.X);
            var spans = group.OrderBy(h => h.Y).Select(h => (h.Y - 0.42 * sp, h.Y + 0.42 * sp)).ToArray();
            var near = old.MinBy(n => Math.Abs(n.X - x));
            if (near != null && Math.Abs(near.X - x) < 0.6 * sp)
                notation.Notes.Add(near with { X = x, Heads = group.Length, HeadSpans = spans });
            else notation.Notes.Add(new RasterNote(x, group[0].Hollow ? 2 : 0, 0, group.Length, group[0].Y, false, spans) { Doubtful = true });
        }
    }
}
