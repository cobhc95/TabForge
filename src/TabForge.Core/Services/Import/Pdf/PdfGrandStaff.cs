namespace TabForge.Services.Import;

// Owns: a piano's grand staff (two staves joined by a brace) read as one instrument: the lower staff's track of every system taken out of
//   the bars and kept beside the upper staff's beats, and the review items of the tracks after it renumbered.
// Does not own: finding the brace (RasterPageReader), reading either staff (PdfScoreImport) or the piano track, whose second voice the
//   lower staff becomes (PdfSongBuilder).
// Tests: PdfGrandStaffTests.
/// <summary>Joins the two tracks of each braced pair of staves into one.</summary>
internal static class PdfGrandStaff
{
    /// <summary>Joins track pairs whose upper staff is braced to the lower one in every system that has both (notation-only staves): the
    /// lower track's beats move to each bar's <see cref="PdfBar.Lower"/> (each staff keeps its own rhythm), the lower track is removed from
    /// the bars and the systems, and the upper unit remembers its lower staff.</summary>
    public static void Merge(List<PdfSystem> systems, List<PdfBar> bars, List<PdfReviewItem> review)
    {
        if (bars.Count == 0) return;
        for (var u = bars[0].Beats.Length - 2; u >= 0; u--)
        {
            var both = systems.Where(s => s.Units.Count > u + 1).ToList();
            if (both.Count == 0 || bars[0].Lower.ContainsKey(u + 1)
                || !both.All(s => s.Units[u].Tab.BracedBelow && s.Units[u].Notation is null && s.Units[u + 1].Notation is null)) continue;
            foreach (var system in both)
            {
                system.Units[u] = system.Units[u] with { Lower = system.Units[u + 1].Tab };
                system.Units.RemoveAt(u + 1);
            }
            foreach (var bar in bars)
            {
                var beats = bar.Beats.ToList();
                foreach (var k in bar.Lower.Keys.Where(k => k > u + 1).Order().ToList()) { bar.Lower[k - 1] = bar.Lower[k]; bar.Lower.Remove(k); }
                bar.Lower[u] = beats[u + 1];
                beats.RemoveAt(u + 1);
                bar.Beats = beats.ToArray();
            }
            for (var i = 0; i < review.Count; i++)
                if (review[i].Track > u + 1) review[i] = review[i] with { Track = review[i].Track - 1 };
        }
    }
}
