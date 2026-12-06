namespace TabForge.Services.Import;

/// <summary>A letter of old tablature read on a tab staff: its patch, the course it is on (0 = top line), its fret and how sure the reader is.</summary>
internal sealed record RasterLetter(RasterBlob Blob, int String, int Fret, char Class, bool Sure);

// Owns: letter tablature (French, Italian, Spanish and baroque guitar, lute) on a tab staff of a page picture: the letter-sized patches over
//   and on its lines (the lines left out where no stroke crosses them), each read by the trained letter network (a = open, b = first fret,
//   no j), and the course each belongs to: printed letters either sit on their line (struck through) or rest on it in the space above, so
//   the staff's own habit is taken from where its letters' feet fall between the lines (the median), and every letter goes to the line
//   that habit puts it on. Also the period tuning of a staff by its number of courses.
// Does not own: finding the staff (RasterPage), the network (DigitNet) or choosing letters over digits for a document (RasterPageReader).
// Tests: LetterNetTrainingTests, PdfRasterImportTests.
/// <summary>Reads the letters of one tab staff; a staff of digits gives few sure letters, which is how the reader tells the two apart.</summary>
internal static class RasterLetterTab
{
    /// <summary>Letters whose foot hangs below the others (g, p): their foot is raised by this share of the line spacing before it is placed.</summary>
    private const double Descender = 0.3;
    /// <summary>The network's least probability for a letter it is sure of.</summary>
    private const float Sure = 0.9f, Taken = 0.5f;

    /// <summary>The letter-sized patches of <paramref name="tab"/> with their features: between 0.3 and 1.6 line spacings tall and at most 1.6
    /// wide, their foot from just over the top line to just under the bottom one; a bar line and the rhythm signs over the staff are too tall.</summary>
    public static List<(RasterBlob Blob, DigitFeatures Features)> Glyphs(RasterPage page, RasterStaff tab, double? from = null)
    {
        var sp = tab.Spacing;
        int x0 = (int)(from ?? tab.Left + 0.5 * sp), y0 = (int)(tab.Top - 1.7 * sp), x1 = (int)tab.Right, y1 = (int)(tab.Bottom + 0.9 * sp) + 1;
        var blobs = new RasterBlobs(page, x0, y0, x1, y1, staff: tab);
        return blobs.Blobs
            .Where(b => b.Height >= 0.3 * sp && b.Height <= 1.6 * sp && b.Width >= 0.15 * sp && b.Width <= 1.6 * sp)
            .Where(b => b.Bottom >= tab.Top - 0.35 * sp && b.Bottom <= tab.Bottom + 0.75 * sp)
            .Select(b => (b, RasterGlyphs.Features(page, blobs, b))).ToList();
    }

    /// <summary>The letters of <paramref name="tab"/> read by <paramref name="net"/>, each on its course.</summary>
    public static List<RasterLetter> Read(RasterPage page, RasterStaff tab, DigitNet net, double? from = null)
    {
        var sp = tab.Spacing;
        var read = new List<(RasterBlob Blob, char Class, float P)>();
        foreach (var (blob, features) in Glyphs(page, tab, from))
        {
            var p = net.Probabilities(features);
            var top = Array.IndexOf(p, p.Max());
            var cls = net.Names[top];
            if (cls != DigitNet.Reject && p[top] >= Taken) read.Add((blob, cls, p[top]));
        }
        if (read.Count == 0) return new List<RasterLetter>();
        double Foot((RasterBlob Blob, char Class, float P) r) => (r.Blob.Bottom + 0.5 - tab.Top) / sp - (r.Class is 'g' or 'p' ? Descender : 0);
        // Where the feet fall between two lines (0 resting on a line, about 0.3 struck through it): the median, on the circle of one spacing.
        var feet = read.Where(r => r.P >= Sure).DefaultIfEmpty(read[0]).Select(r => Foot(r) - Math.Floor(Foot(r) + 0.5)).Order().ToList();
        var habit = feet[feet.Count / 2];
        var letters = new List<RasterLetter>();
        foreach (var r in read)
        {
            var line = (int)Math.Round(Foot(r) - habit);
            if (line < 0 || line >= tab.Ys.Length) continue;
            letters.Add(new RasterLetter(r.Blob, line, DigitNet.LetterClasses.IndexOf(r.Class), r.Class, r.P >= Sure));
        }
        return letters;
    }

    /// <summary>The usual tuning of the period (high to low) for a staff of <paramref name="courses"/> lines: four-course guitar (a' e' c' g),
    /// five-course baroque guitar (e' b g d a, re-entrant), six-course lute in G and its seven- and eight-course kin, else null.</summary>
    public static int[]? PeriodTuning(int courses) => courses switch
    {
        4 => new[] { 69, 64, 60, 55 },
        5 => new[] { 64, 59, 55, 50, 57 },
        6 => new[] { 67, 62, 57, 53, 48, 43 },
        7 => new[] { 67, 62, 57, 53, 48, 43, 41 },
        8 => new[] { 67, 62, 57, 53, 48, 43, 41, 38 },
        _ => null,
    };
}
