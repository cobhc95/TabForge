namespace TabForge.Services.Import;

// Owns: writing one read page into its PdfPage: staves, frets, bar lines, rhythm and the page's review items, in points.
// Does not own: reading the picture (RasterPageReader.cs) or building the song (PdfSongBuilder).
// Tests: none of its own.
internal static partial class RasterPageReader
{
    /// <summary>Writes one page's reading into its <see cref="PdfPage"/> in points (y up), with its page-level review items.</summary>
    private static void Write(PdfPage pdf, Sheet sheet, DigitClassifier classifier, List<PdfReviewItem> review, int number, bool letters)
    {
        var page = sheet;
        if (page.Staves.Count == 0) { review.Add(new PdfReviewItem(0, 0, number, 0, $"no staff found in the picture of page {number}")); return; }
        if (TooCoarse(page.TabSpacing, page.Scale)) review.Add(new PdfReviewItem(0, 0, number, 0, $"the picture of page {number} is too coarse to read reliably"));
        if (sheet.HeaderUnread) review.Add(new PdfReviewItem(0, 0, number, 0, $"the text over the first staff on page {number} could not be read: capo and tuning not checked"));
        if (page.KindGuessed) review.Add(new PdfReviewItem(0, 0, number, 0, $"a 5-line staff on page {number} was taken for tab by its spacing"));
        // Points per pixel: a tab spacing becomes 7 points; on a notation-only page a staff spacing becomes the probe's notation spacing.
        var k = page.TabSpacing > 0 ? TabSpacingPoints / page.TabSpacing : PdfTabLayout.ProbeNotationSpacing / page.StaffSpacing;
        double Y(double y) => (page.Height - y) * k;
        var staves = new Dictionary<RasterStaff, PdfStaff>(ReferenceEqualityComparer.Instance);
        foreach (var staff in page.Staves.OrderBy(s => s.Top)) staves[staff] = new PdfStaff(staff.Left * k, staff.Right * k, staff.Ys.Select(Y).ToArray(), staff.IsTab)
            {
                Pitched = sheet.Pitches.ContainsKey(staff),
                SmallPiano = sheet.SmallPiano, BracedBelow = sheet.Braced.Contains(staff),
            };
        pdf.Staves = staves.Values.ToList();
        // A painted page's own drawing is in PDF points, not the picture's: its strokes would cross the staves read here as stray bar lines.
        pdf.Lines.Clear();
        pdf.Fills.Clear();
        // On a page with no tab, stems through a staff are as tall as bar lines: a vertical beside a head is left out, and so is an upright
        // stroke of a time signature's digits (the 3 over 8 of a change of signature after a bar line).
        bool Stem(RasterVertical v) => page.TabSpacing <= 0 && !sheet.SmallPiano && sheet.Notations.Any(n => v.Top <= n.Key.Bottom && v.Bottom >= n.Key.Top
            && (n.Value.Notes.Any(note => Math.Abs(note.X - v.X) <= 0.9 * n.Key.Spacing)
                || n.Value.Signatures.Any(s => v.X >= s.X - 0.3 * n.Key.Spacing && v.X <= s.X + 2 * n.Key.Spacing)));
        foreach (var v in RasterPage.OneStrokePerBar(page.Verticals.Where(v => !Stem(v)).ToList(), page.TabSpacing))
            pdf.Lines.Add(new PdfLine(v.X * k, Y(v.Bottom), v.X * k, Y(v.Top), v.Width * k));
        var reading = new RasterReading();
        var heardVotes = new List<(RasterStaff Staff, List<int>[] Votes)>();
        var heights = sheet.Tabs.Values.SelectMany(t => t.Digits).Select(d => d.Blob.Height).Order().ToList();
        var typical = heights.Count > 0 ? heights[heights.Count / 2] : 0;
        if (letters) review.Add(new PdfReviewItem(0, 0, number, 0, LetterTablature));
        foreach (var (staff, (digits, unknown)) in sheet.Tabs)
        {
            var (frets, skipped) = letters ? (LetterFrets(sheet.Letters.GetValueOrDefault(staff), k), new List<double>()) : Frets(digits, classifier, typical, k);
            if (!letters) frets = Bent(sheet.Bends.GetValueOrDefault(staff), Legato(sheet.Legatos.GetValueOrDefault(staff), frets, k), k);
            if (!letters && sheet.Marks.TryGetValue(staff, out var marks)) frets = TechNet.Marked(marks, frets, staff.Spacing * k, k);
            if (letters) unknown.Clear();
            if (letters && RasterLetterTab.PeriodTuning(staff.Ys.Length) is { } period) sheet.StaffTunings.TryAdd(staff, period);
            // Only a staff whose clef was seen votes (a bass clef taken for treble puts every pitch a sixth out), and a bass's only under a bass clef.
            if (!letters && sheet.TabPitches.TryGetValue(staff, out var pitched) && !sheet.StaffTunings.ContainsKey(staff) && pitched.ClefFound
                && (staff.Ys.Length >= 6 || pitched.Clef == RasterClef.Bass))
                heardVotes.Add((staff, Votes(frets, pitched, staff.Ys.Length, staff.Spacing * k, k)));
            reading.AddTab(staves[staff], frets, skipped.Concat(unknown.Select(x => x * k)).ToList());
            reading.AddSpans(staves[staff], (sheet.Spans.GetValueOrDefault(staff) ?? new()).Select(p => (p.From * k, p.To * k, p.LetRing)).ToList(),
                (sheet.Taps.GetValueOrDefault(staff) ?? new()).Select(x => x * k).ToList());
            if (sheet.TabRhythms.TryGetValue(staff, out var over)) AddTabRhythm(reading, staves[staff], over.Rhythm, over.Signature, frets, classifier, k);
        }
        var bottoms = sheet.Notations.Values.SelectMany(n => n.Signatures).Where(s => s.Bottom.Count == 1).Select(s => s.Bottom[0])
            .Select(f => (Glyph: f, Value: Number(new List<DigitFeatures> { f }, classifier, sure: false))).Where(b => b.Value is 2 or 4 or 8 or 16).ToList();
        foreach (var (staff, notation) in sheet.Notations)
        {
            var tuplets = notation.Marks.Where(m => classifier.ClassifyMark(m.Features) is { Class: '3' } read && DigitClassifier.IsSure(read)).ToList();
            var notes = notation.Notes.Select(n => new RasterValue(n.X * k, n.Denominator, n.Dots, tuplets.Any(m => n.X >= m.From - 0.7 * staff.Spacing && n.X <= m.To) ? 3 : 0, n.Heads, n.Up, n.Odds)).ToList();
            notes = Triplets(notes, staff.Spacing * k);
            reading.AddAccents(staves[staff], notation.Accents.Select(x => x * k).ToList());
            var signatures = new List<(double, int, int)>();
            foreach (var sig in notation.Signatures)
                if (Number(sig.Top, classifier) is { } top and >= 1 and <= 32 && Number(sig.Bottom, classifier) is { } bottom && bottom is 1 or 2 or 4 or 8 or 16 or 32 or 64)
                    signatures.Add((sig.X * k, top, bottom));
                else if (Unsure(sig, classifier, bottoms) is { } guess)
                {
                    signatures.Add((sig.X * k, guess.Top, guess.Bottom));
                    review.Add(new PdfReviewItem(0, 0, number, 0, SignatureUnsure));
                }
            // A rest well above the middle line belongs to the upper voice, well below to the lower; one near the middle to either.
            var middle = (staff.Top + staff.Bottom) / 2;
            var rests = notation.Rests.Select(r => (r.X * k, r.Denominator, r.Y < middle - 0.9 * staff.Spacing ? true : r.Y > middle + 0.9 * staff.Spacing ? false : (bool?)null,
                tuplets.Any(m => r.X >= m.From - 0.7 * staff.Spacing && r.X <= m.To) ? 3 : 0, r.Dots)).ToList();
            reading.AddNotation(staves[staff], notes, rests, signatures);
        }
        foreach (var (staff, repeats) in sheet.Repeats) reading.AddRepeats(staves[staff], repeats.Select(r => (r.X * k, r.Start)).ToList());
        foreach (var (staff, pitches) in sheet.Pitches)
        {
            var notes = pitches.Notes.SelectMany(n => n.Pitches.Select((p, i) => new PdfFret(n.X * k, i, 0, n.Unsure, Pitch: p, TiedIn: n.Tied[i]))).ToList();
            reading.AddTab(staves[staff], notes, new List<double>());
            reading.AddClef(staves[staff], pitches.Clef, pitches.ClefFound);
        }
        foreach (var (x, baseline, height, digits) in sheet.Tempos)
        {
            // A bold metronome digit the classifier is unsure of is the surely read digit of the same number it looks like ("220" in bold).
            var bpm = Number(digits, classifier);
            if (bpm is null && Number(digits, classifier, peers: digits) is { } alike and >= 20 and <= 400)
            {
                bpm = alike;
                review.Add(new PdfReviewItem(0, 0, number, 0, TempoUnsure));
            }
            if (bpm is { } read) pdf.Texts.Add(new PdfText(-1, "= " + read.ToString(System.Globalization.CultureInfo.InvariantCulture), x * k, Y(baseline), height * k));
        }
        // The votes of all the page's tab staves with as many strings are pooled (a staff's first bars may hold too few notes).
        foreach (var group in heardVotes.GroupBy(v => v.Staff.Ys.Length))
        {
            var pooled = Enumerable.Range(0, group.Key).Select(s => group.SelectMany(v => v.Votes[s]).ToList()).ToArray();
            // Every tab staff of the page with as many strings takes it: the first system's may not have voted.
            if (TuningFromNotes(pooled, group.Key) is { } heard)
                foreach (var staff in staves.Keys.Where(t => t.IsTab && t.Ys.Length == group.Key && !sheet.StaffTunings.ContainsKey(t)).ToList()) sheet.StaffTunings[staff] = heard;
        }
        reading.Tuning = sheet.Tuning;
        foreach (var (staff, tuning) in sheet.StaffTunings) reading.AddStaffTuning(staves[staff], tuning);
        pdf.Raster = reading;
    }

    /// <summary>The rhythm over a tab staff: each stem is a note column; a rest shape over a fret column gives that column its value (the other
    /// voice's note rings under it), elsewhere it is a rest. Only stems or rests over frets count, so a stray stroke adds nothing.</summary>
    private static void AddTabRhythm(RasterReading reading, PdfStaff tab, RasterNotation rhythm, RasterSignature? signature, List<PdfFret> frets,
        DigitClassifier classifier, double k)
    {
        var near = 0.8 * tab.Spacing;
        bool OverFret(double x) => frets.Any(f => Math.Abs(f.X - x) <= near);
        var notes = rhythm.Notes.Select(n => new RasterValue(n.X * k, n.Denominator, n.Dots, 0, n.Heads)).Where(n => OverFret(n.X)).ToList();
        var rests = new List<(double X, int Denominator, bool? Up, int Tuplet, int Dots)>();
        foreach (var (x, value) in rhythm.Rests.Select(r => (r.X * k, r.Denominator)))
            if (!OverFret(x)) rests.Add((x, value, null, 0, 0));
            else if (!notes.Any(n => Math.Abs(n.X - x) <= near)) notes.Add(new RasterValue(x, value, 0, 0, 0));
        var signatures = new List<(double, int, int)>();
        // A bottom digit that looks like the read top one is the same digit (4/4 and 2/2 are the usual signatures; an outlined digit reads poorly).
        var top = signature is null ? null : Number(signature.Top, classifier);
        var bottom = signature is null ? null : top is not null && signature.Top.Count == 1 && signature.Bottom.Count == 1 && Alike(signature.Top[0], signature.Bottom[0])
            ? top : Number(signature.Bottom, classifier);
        if (top is >= 1 and <= 32 && bottom is 2 or 4 or 8 or 16) signatures.Add((signature!.X * k, top.Value, bottom.Value));
        if (notes.Count > 0 || signatures.Count > 0) reading.AddNotation(tab, notes.OrderBy(n => n.X).ToList(), rests, signatures);
    }
}
