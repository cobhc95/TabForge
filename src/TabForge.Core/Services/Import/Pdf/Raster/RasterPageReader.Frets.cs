using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: the glyph-level helpers of RasterPageReader: time-signature digits told apart and read as numbers (Alike, Unsure, Number),
//   a glyph classified plain or with staff lines through it, legato marks found by LegatoNet, triplets of lone notes, the tuning voted
//   from notation pitches over frets, bends and legatos put on frets, letter tab's frets, and the fret numbers of a staff's digits.
// Does not own: the page reading and writing (RasterPageReader.cs) or the classifiers (DigitClassifier, LegatoNet).
// Tests: PdfRasterImportTests, RasterPageReaderRuleTests.
internal static partial class RasterPageReader
{
    private static bool Alike(DigitFeatures a, DigitFeatures b, float least = 0.8f) => a.Vector.Zip(b.Vector, (x, y) => x * y).Sum() >= least;

    /// <summary>The page-level review items of a time signature or tempo whose digits were not all read for certain.</summary>
    public const string SignatureUnsure = "time signature not read with certainty", TempoUnsure = "tempo not read with certainty";

    /// <summary>A notation time signature whose digits were not all read for certain (a bold engraved digit is not a fret digit), taken as
    /// the digits read when they make a usual signature (2 to 12 over 2, 4, 8 or 16); a denominator read as no such value is the one read
    /// for the page's signature glyph it looks like (<paramref name="bottoms"/>). Null when it still makes none.</summary>
    internal static (int Top, int Bottom)? Unsure(RasterSignature sig, DigitClassifier classifier, List<(DigitFeatures Glyph, int? Value)> bottoms)
    {
        if (sig.Top.Count == 0 || sig.Bottom.Count != 1 || Number(sig.Top, classifier, sure: false) is not { } top || top is < 2 or > 12) return null;
        var bottom = Number(sig.Bottom, classifier, sure: false);
        if (bottom is not (2 or 4 or 8 or 16)) bottom = bottoms.FirstOrDefault(b => !ReferenceEquals(b.Glyph, sig.Bottom[0]) && Alike(b.Glyph, sig.Bottom[0])).Value;
        return bottom is { } b2 and (2 or 4 or 8 or 16) ? (top, b2) : null;
    }

    /// <summary>The number the glyphs spell when every one is a (surely, unless <paramref name="sure"/> is false) read digit, else null. A
    /// glyph not read for certain takes the class of a surely read one of <paramref name="peers"/> it looks like (0.7: the two bold 2s of
    /// the owner's "= 220" in a JPEG score 0.72).</summary>
    private static int? Number(List<DigitFeatures> glyphs, DigitClassifier classifier, bool sure = true, List<DigitFeatures>? peers = null)
    {
        var value = 0;
        foreach (var g in glyphs)
        {
            var read = classifier.ClassifyMark(g);
            if (sure && !DigitClassifier.IsSure(read) && peers?.Where(p => !ReferenceEquals(p, g) && Alike(p, g, 0.7f)).Select(classifier.ClassifyMark)
                .FirstOrDefault(DigitClassifier.IsSure) is { Class: >= '0' and <= '9' } peer) read = peer;
            if (read.Class is < '0' or > '9' || sure && !DigitClassifier.IsSure(read)) return null;
            value = value * 10 + read.Class - '0';
        }
        return glyphs.Count > 0 ? value : null;
    }

    /// <summary>The reading of a digit, or of its features with the staff lines kept when that one is surer; a reading that gives no fret
    /// (a 1 whose flag went paler than the glyph level reads as a bracket) gives way to a sure fret read from the patch read fainter, which stays
    /// unsure when the plain reading was sure (two sure readings disagree).</summary>
    private static (char Class, float Score, float Margin) Surer(DigitClassifier classifier, RasterDigit d)
    {
        static bool Fret(char c) => c is >= '0' and <= '9' or 'X';
        var read = PlainOrWithLines(classifier, d);
        if (d.Fainter is null || Fret(read.Class)) return read;
        var faint = classifier.Classify(d.Fainter);
        if (!Fret(faint.Class) || !DigitClassifier.IsSure(faint)) return read;
        return DigitClassifier.IsSure(read) ? (faint.Class, faint.Score, Math.Min(faint.Margin, DigitClassifier.SureMargin / 2)) : faint;
    }

    private static (char Class, float Score, float Margin) PlainOrWithLines(DigitClassifier classifier, RasterDigit d)
    {
        var read = classifier.Classify(d.Features);
        if (d.WithLines is null) return read;
        var other = classifier.Classify(d.WithLines);
        bool sure = DigitClassifier.IsSure(read), otherSure = DigitClassifier.IsSure(other);
        if (sure != otherSure) return otherSure ? other : read;
        // Both unsure: a fret reading (flagged) is kept before a bracket, which would drop the note unseen.
        bool fret = read.Class is >= '0' and <= '9' or 'X', otherFret = other.Class is >= '0' and <= '9' or 'X';
        if (!sure && fret != otherFret) return otherFret ? other : read;
        return other.Score > read.Score ? other : read;
    }

    /// <summary>Kinds of legato mark between two frets of one string.</summary>
    private const int Hopo = 0, ShiftSlide = 1, LegatoSlide = 2;

    /// <summary>Hammer-ons, pull-offs and slides between neighbouring numbers of one string, each gap read by <see cref="LegatoNet"/>
    /// (no network, no marks). A kind is taken only when the network is sure (<see cref="Sure"/>): an unsure gap is plain.</summary>
    private static List<(int String, int Left, int Right, int Kind)> Legatos(RasterPage page, RasterStaff staff, List<RasterDigit> digits, LegatoNet? net)
    {
        var marks = new List<(int String, int Left, int Right, int Kind)>();
        if (net is null) return marks;
        var s = staff.Spacing;
        foreach (var line in digits.Where(d => d.String < staff.Ys.Length).GroupBy(d => d.String))
        {
            var at = line.OrderBy(d => d.Blob.Left).ToList();
            for (var j = 0; j + 1 < at.Count; j++)
            {
                RasterBlob a = at[j].Blob, b = at[j + 1].Blob;
                if (b.Left - a.Right - 2 < 0.4 * Math.Max(a.Height, b.Height) || b.Left - a.Right - 2 > 5 * s) continue;
                var odds = net.Probabilities(LegatoNet.Patch(page, a.Right, b.Left, staff.Ys[line.Key], s));
                var best = Enumerable.Range(0, LegatoNet.Outputs).MaxBy(k => odds[k]);
                if (best != LegatoNet.None && odds[best] >= Sure)
                    marks.Add((line.Key, a.Right, b.Left, best == LegatoNet.Hopo ? Hopo : best == LegatoNet.ShiftSlide ? ShiftSlide : LegatoSlide));
            }
        }
        return marks;
    }

    /// <summary>The least network probability that marks a gap (chosen on the training songs).</summary>
    private const float Sure = 0.95f;

    /// <summary>A note alone under a tuplet's 3 (its bracket not found, the mark reaching only the note under it) with a note of the same
    /// value either side that has none: the three are the tuplet.</summary>
    private static List<RasterValue> Triplets(List<RasterValue> notes, double spacing)
    {
        var sorted = notes.OrderBy(n => n.X).ToList();
        for (var i = 1; i + 1 < sorted.Count; i++)
        {
            RasterValue a = sorted[i - 1], m = sorted[i], b = sorted[i + 1];
            if (m.Tuplet != 3 || a.Tuplet != 0 || b.Tuplet != 0 || a.Up != m.Up || b.Up != m.Up) continue;
            if ((a.Denominator, a.Dots) != (m.Denominator, m.Dots) || (b.Denominator, b.Dots) != (m.Denominator, m.Dots)) continue;
            if (m.X - a.X > 7 * spacing || b.X - m.X > 7 * spacing) continue;
            sorted[i - 1] = a with { Tuplet = 3 };
            sorted[i + 1] = b with { Tuplet = 3 };
        }
        return sorted;
    }

    /// <summary>For each string, pitch less fret of the notes over a tab: each column with as many heads as frets (strings top down against
    /// pitches high to low) votes.</summary>
    private static List<int>[] Votes(List<PdfFret> frets, RasterPitchReading pitched, int strings, double spacing, double k)
    {
        var votes = Enumerable.Range(0, strings).Select(_ => new List<int>()).ToArray();
        foreach (var column in frets.Where(f => !f.Dead && f.String < strings && f.Pitch == 0).GroupBy(f => Math.Round(f.X / spacing * 2)))
        {
            var near = pitched.Notes.Where(n => Math.Abs(n.X * k - column.First().X) <= 0.8 * spacing).ToList();
            if (near.Count != 1 || near[0].Unsure || near[0].Pitches.Length != column.Count()) continue;
            var heads = near[0].Pitches.OrderDescending().ToList();
            var ordered = column.OrderBy(f => f.String).ToList();
            for (var j = 0; j < ordered.Count; j++) votes[ordered[j].String].Add(heads[j] - ordered[j].Fret);
        }
        return votes;
    }

    /// <summary>The tuning the notes over a tab give: from the votes of <see cref="Votes"/> (six at least): standard tuning moved by
    /// one shift for all strings, a string most of whose votes agree on another shift moved by that. Null when the votes do not agree or give
    /// standard tuning.</summary>
    private static int[]? TuningFromNotes(List<int>[] votes, int strings)
    {
        int[] standard = strings switch
        {
            4 => new[] { 43, 38, 33, 28 },
            5 => new[] { 43, 38, 33, 28, 23 },
            6 => new[] { 64, 59, 55, 50, 45, 40 },
            7 => new[] { 64, 59, 55, 50, 45, 40, 35 },
            8 => new[] { 64, 59, 55, 50, 45, 40, 35, 30 },
            _ => Array.Empty<int>(),
        };
        if (standard.Length == 0) return null;
        // A sharp the picture lost reads its head a semitone low (TabForge spells with sharps), never high: the highest shift a quarter of the
        // votes give is taken for all strings.
        static int Octave(int shift) { while (shift > 6) shift -= 12; while (shift < -6) shift += 12; return shift; }
        var all = Enumerable.Range(0, strings).SelectMany(s => votes[s].Select(v => Octave(v - standard[s]))).ToList();
        if (all.Count < 6) return null;
        if (Enumerable.Range(-6, 9).Reverse().Where(d => all.Count(v => v == d) >= 0.25 * all.Count).Cast<int?>().FirstOrDefault() is not { } shift) return null;
        if (all.Count(v => v == shift || v == shift - 1) * 2 < all.Count) return null;
        // A string most of whose votes agree on another value is tuned apart (a dropped low string).
        var result = Enumerable.Range(0, strings).Select(s =>
        {
            var own = votes[s].Select(v => Octave(v - standard[s])).ToList();
            var other = own.GroupBy(v => v).Where(g => g.Key != shift && g.Key != shift - 1).MaxBy(g => g.Count());
            return standard[s] + (own.Count >= 4 && other is not null && other.Count() >= 0.7 * own.Count ? other.Key : shift);
        }).ToArray();
        return result.SequenceEqual(standard) ? null : result;
    }

    /// <summary>Marks the fret each bend curve leaves (<see cref="RasterSpans.Bends"/>): the last fret on its string left of where it ends,
    /// and the frets under it in its column (Guitar Pro draws a double-stop bend once).</summary>
    private static List<PdfFret> Bent(List<(int String, int X)>? bends, List<PdfFret> frets, double k)
    {
        if (bends is null || bends.Count == 0) return frets;
        var result = frets.ToList();
        foreach (var (str, x) in bends)
        {
            var at = -1;
            for (var i = 0; i < result.Count; i++)
                if (result[i].String == str && result[i].X / k < x && (at < 0 || result[i].X > result[at].X)) at = i;
            if (at < 0) continue;
            // A double-stop bend is one arrow from its upper note: the notes under it in the column bend with it.
            var column = result[at].X;
            for (var i = 0; i < result.Count; i++)
                if (i == at || result[i].String > str && Math.Abs(result[i].X - column) < 0.5) result[i] = result[i] with { Bend = true };
        }
        return result;
    }

    /// <summary>Puts the legato marks read on the page (<see cref="Legatos"/>) on the frets either side of each.</summary>
    private static List<PdfFret> Legato(List<(int String, int Left, int Right, int Kind)>? marks, List<PdfFret> frets, double k)
    {
        if (marks is null || marks.Count == 0) return frets;
        var result = frets.ToList();
        foreach (var (str, left, right, kind) in marks)
        {
            int from = -1, to = -1;
            for (var i = 0; i < result.Count; i++)
            {
                if (result[i].String != str) continue;
                if (result[i].X / k <= left + 1 && (from < 0 || result[i].X > result[from].X)) from = i;
                if (result[i].X / k >= right - 1 && (to < 0 || result[i].X < result[to].X)) to = i;
            }
            if (from < 0 || to < 0 || result[from].Dead || result[to].Dead) continue;
            if (kind == Hopo)
            {
                result[from] = result[from] with { HopoFrom = true };
                result[to] = result[to] with { HopoTo = true };
            }
            else result[from] = result[from] with { SlideTo = result[to].Fret, SlideLegato = kind == LegatoSlide };
        }
        return result;
    }

    /// <summary>The frets of one staff of letter tablature: one letter, one fret; an unsure letter keeps its best guess and marks the fret.</summary>
    private static List<PdfFret> LetterFrets(List<RasterLetter>? letters, double k) =>
        (letters ?? new List<RasterLetter>()).Select(l => new PdfFret(l.Blob.CentreX * k, l.String, l.Fret, !l.Sure)).OrderBy(f => f.X).ThenBy(f => f.String).ToList();

    /// <summary>The frets of one tab staff: digits on one string closer than half their height form one number (never after a 0); an X is a dead note, brackets
    /// either side make a ghost note; an unsure digit keeps its best guess and marks the fret; a digit under 0.8 of the page's usual height
    /// (a grace note) and a bracket pair that encloses no fret are skipped and reported; a bracket with no partner (a 1 that lost its flag,
    /// or a serif 1, reads as one) is read as an unsure 1.</summary>
    private static (List<PdfFret> Frets, List<double> Skipped) Frets(List<RasterDigit> digits, DigitClassifier classifier, int typical, double k,
        List<(PdfFret Fret, List<RasterDigit> Glyphs)>? glyphs = null)
    {
        var frets = new List<PdfFret>();
        var skipped = new List<double>();
        foreach (var line in digits.Select(d => (Digit: d, Read: Surer(classifier, d))).GroupBy(r => r.Digit.String))
        {
            var items = line.OrderBy(r => r.Digit.Blob.Left).ToList();
            // A ghost note's brackets come in pairs round its fret: a bracket with no partner is a 1 misread (a serif 1 looks like one), kept unsure.
            bool Paired(int at)
            {
                var opening = items[at].Read.Class == '(';
                for (var j = at + (opening ? 1 : -1); j >= 0 && j < items.Count; j += opening ? 1 : -1)
                {
                    var c = items[j].Read.Class;
                    if (c == (opening ? ')' : '(')) return Math.Abs(items[j].Digit.Blob.CentreX - items[at].Digit.Blob.CentreX) <= 3 * items[at].Digit.Blob.Height;
                    if (c is not (>= '0' and <= '9')) return false;
                }
                return false;
            }
            var lone = Enumerable.Range(0, items.Count).Where(i => items[i].Read.Class is '(' or ')' && !Paired(i)).ToList();
            foreach (var i in lone) items[i] = (items[i].Digit, ('1', items[i].Read.Score, 0f));
            var enclosing = new HashSet<RasterDigit>();
            for (var i = 0; i < items.Count; i++)
            {
                var (d, read) = items[i];
                if (read.Class is '(' or ')') continue;
                if (read.Class == '?' || d.Blob.Height < 0.8 * typical) { skipped.Add(d.Blob.CentreX * k); continue; }
                var dead = read.Class == 'X';
                var fret = dead ? 0 : read.Class - '0';
                var unsure = !DigitClassifier.IsSure(read);
                int left = d.Blob.Left, right = d.Blob.Right, height = d.Blob.Height;
                var used = glyphs is null ? null : new List<RasterDigit> { d };
                // No fret number starts with 0, so a 0 right before a digit is a fret of its own (fast notes crowd their frets together).
                // Digits of one number sit one advance apart (centres under a height apart; a narrow 1 leaves a wide gap, so the gap alone misleads).
                while (!dead && fret > 0 && i + 1 < items.Count && items[i + 1].Read.Class is >= '0' and <= '9'
                    && (items[i + 1].Digit.Blob.Left - right < 0.6 * height || items[i + 1].Digit.Blob.CentreX - items[i].Digit.Blob.CentreX <= 1.05 * height)
                    && fret * 10 + items[i + 1].Read.Class - '0' <= InputLimits.MaxFrets)
                {
                    i++;
                    fret = fret * 10 + items[i].Read.Class - '0';
                    unsure |= !DigitClassifier.IsSure(items[i].Read);
                    right = items[i].Digit.Blob.Right;
                    used?.Add(items[i].Digit);
                }
                var open = items.Where(o => o.Read.Class == '(' && o.Digit.Blob.Right <= left && left - o.Digit.Blob.Right < 0.6 * height).ToList();
                var close = items.Where(o => o.Read.Class == ')' && o.Digit.Blob.Left >= right && o.Digit.Blob.Left - right < 0.6 * height).ToList();
                var ghost = open.Count > 0 && close.Count > 0;
                if (ghost) enclosing.UnionWith(open.Concat(close).Select(o => o.Digit));
                frets.Add(new PdfFret((left + right) / 2.0 * k, d.String, fret, unsure, dead, ghost));
                if (used is not null) glyphs!.Add((frets[^1], used));
            }
            skipped.AddRange(items.Where(o => o.Read.Class is '(' or ')' && !enclosing.Contains(o.Digit)).Select(o => o.Digit.Blob.CentreX * k));
        }
        return (frets.OrderBy(f => f.X).ThenBy(f => f.String).ToList(), skipped);
    }
}
