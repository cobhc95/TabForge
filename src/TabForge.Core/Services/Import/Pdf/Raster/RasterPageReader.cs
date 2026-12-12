using System.Runtime.ExceptionServices;
using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: reading picture-only pages: each page's largest picture (covering at least half of it) decoded and measured in parallel (at most
//   three pages, cancellable, under the import's budget), then every fret glyph of the document read by the digit classifier (which first
//   learns the document's own clear glyphs), and the results written into the page as staves, bar lines, tempo text and a RasterReading
//   scaled so a tab spacing is 7 points; the pages it cannot read become review items. Also whether the document is letter tablature
//   (its staves hold far more sure letters than sure digits; a page with no tab staff has its five-line staves of letters taken as tab):
//   then the letters are its frets, flagged when unsure, and each staff gets the usual tuning of its period. Also a piano's brace joining
//   two notation staves and repeat signs (dots beside a bar line), written into the page for PdfGrandStaff and the bars.
// Does not own: decoding (PdfImageRef), the picture geometry (RasterPage, RasterGlyphs, RasterRhythm) or the score (PdfScoreImport).
// Tests: PdfRasterImportTests, RasterPageReaderRuleTests, RasterPianoRuleTests.
/// <summary>Turns page pictures into the page model the vector reader uses, so systems, bars, rhythm fitting and the song are shared.</summary>
internal static class RasterPageReader
{
    /// <summary>The tab line spacing every picture page is scaled to, in points (near the Guitar Pro spacing the vector thresholds come from).</summary>
    public const double TabSpacingPoints = 7.0;

    /// <summary>What one page picture holds, in pixels, kept after the picture itself is released.</summary>
    private sealed class Sheet
    {
        public required int Height { get; init; }
        public required double TabSpacing { get; init; }
        /// <summary>The factor the picture was enlarged by before it was read (RasterPage.Scale): TabSpacing / Scale is the spacing as decoded.</summary>
        public int Scale { get; init; } = 1;
        public required double StaffSpacing { get; init; }
        public required bool KindGuessed { get; init; }
        /// <summary>Its 5-line staves were made tab because they hold letters (LetterStaves).</summary>
        public bool LettersMade { get; init; }
        public required List<RasterStaff> Staves { get; init; }
        public required List<RasterVertical> Verticals { get; init; }
        public Dictionary<RasterStaff, (List<RasterDigit> Digits, List<double> Unknown)> Tabs { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<RasterStaff, List<(int String, int Left, int Right, int Kind)>> Legatos { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<RasterStaff, List<(double From, double To, bool LetRing)>> Spans { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<RasterStaff, List<(int String, int X)>> Bends { get; } = new(ReferenceEqualityComparer.Instance);
        /// <summary>The techniques TechNet reads round each fret glyph of a tab staff (bits of TechNet.Names; glyphs with none left out).</summary>
        public Dictionary<RasterStaff, List<(int String, double X, int Marks)>> Marks { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<RasterStaff, List<double>> Taps { get; } = new(ReferenceEqualityComparer.Instance);
        public Dictionary<RasterStaff, RasterNotation> Notations { get; } = new(ReferenceEqualityComparer.Instance);
        /// <summary>The rhythm drawn over a tab staff and the time signature beside its clef (tab with no notation staff).</summary>
        public Dictionary<RasterStaff, (RasterNotation Rhythm, RasterSignature? Signature)> TabRhythms { get; } = new(ReferenceEqualityComparer.Instance);
        public List<(double X, double Baseline, double Height, List<DigitFeatures> Digits)> Tempos { get; } = new();
        /// <summary>First page only: the tuning label above the first staff, and string letters left of each tab staff.</summary>
        public RasterTuningLabel? Tuning { get; set; }
        public Dictionary<RasterStaff, int[]> StaffTunings { get; } = new(ReferenceEqualityComparer.Instance);
        /// <summary>The pitches of the notation staff over a tab staff, read only when the first page's header gave no tuning.</summary>
        public Dictionary<RasterStaff, RasterPitchReading> TabPitches { get; } = new(ReferenceEqualityComparer.Instance);
        public bool HeaderUnread { get; set; }
        public Dictionary<RasterStaff, RasterPitchReading> Pitches { get; } = new(ReferenceEqualityComparer.Instance);
        /// <summary>Each staff's repeat signs: the x of the bar line and whether its dots stand right of it (a start) or left (an end).</summary>
        public Dictionary<RasterStaff, List<(double X, bool Start)>> Repeats { get; } = new(ReferenceEqualityComparer.Instance);
        /// <summary>The notation staves a brace joins to the next staff down (a piano's grand staff, on a page with no tab).</summary>
        public HashSet<RasterStaff> Braced { get; } = new(ReferenceEqualityComparer.Instance);
        /// <summary>Each tab staff's letters, when a letter network is embedded (old tablature; used only when the document reads as letters).</summary>
        public Dictionary<RasterStaff, List<RasterLetter>> Letters { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>The page-level review item of a document read as letter tablature.</summary>
    public const string LetterTablature = "letter tablature read: the usual tuning of its period assumed";

    /// <summary>Reads the pictures of <paramref name="set"/>; throws the reason (or <see cref="PdfScoreImport.PicturesOnly"/>) when none could be decoded.</summary>
    public static void Read(PdfPageSet set, ImportContext context, List<PdfReviewItem> review)
    {
        var pictures = set.Pages.Select(p => p.Images.Where(i => i.Area >= PdfScoreImport.PictureShare * p.Area).MaxBy(i => i.Area)).ToArray();
        var sheets = new Sheet?[set.Pages.Count];
        var pixelsLeft = InputLimits.MaxPdfImagePixelsInAll;
        // The trained networks are decoded once for the document and shared by its pages (each reads only).
        var nets = new Nets(DigitNet.LoadLetters(), LegatoNet.Load(), TechNet.Load(), RhythmNet.Load(), DenoiseNet.Load());
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(3, Environment.ProcessorCount / 2)),
            CancellationToken = context.Guard?.Token ?? CancellationToken.None,
        };
        try
        {
            Parallel.For(0, sheets.Length, options, i =>
            {
                context.Check();
                if (pictures[i]?.Decode(context.Pictures, ref pixelsLeft, context) is { } image) sheets[i] = ReadSheet(Measure(image, context, nets.Denoise), context, i == 0, nets);
            });
        }
        catch (AggregateException ex)
        {
            var inner = ex.Flatten().InnerExceptions;
            ExceptionDispatchInfo.Capture(inner.FirstOrDefault(e => e is OperationCanceledException or InvalidDataException or OutOfMemoryException) ?? inner[0]).Throw();
        }
        if (sheets.All(s => s is null)) throw new InvalidDataException(pictures.FirstOrDefault(p => p?.Refusal is not null)?.Refusal ?? PdfScoreImport.PicturesOnly);

        var (classifier, digits) = Learned(sheets, _ => true);
        // Old tablature: a document whose tab staves hold more than twice as many sure letters as sure digits, a fifth of its letters sure,
        // is read as letters (note heads on a staff taken for tab read as letters too, but seldom surely).
        var read = sheets.Where(s => s is not null).SelectMany(s => s!.Letters.Values.SelectMany(l => l)).ToList();
        var sureDigits = digits.Count(f => DigitClassifier.IsSure(classifier.Classify(f)));
        var sure = read.Count(l => l.Sure);
        var letters = sure >= LeastLetters && sure > 2 * sureDigits && sure >= 0.2 * read.Count && Plausible(read);
        // Not letter tablature: the pages whose notation was cut up as letter-tab digits are read again below as notation, so their glyphs
        // are no fret digits and must not be the document's templates. Learned again without them (the decision above stays as it was).
        if (!letters && sheets.Any(s => s is { LettersMade: true })) classifier = Learned(sheets, s => LearnsFrom(s.LettersMade, letters)).Classifier;
        for (var i = 0; i < sheets.Length; i++)
        {
            context.Check();
            // A page whose notation staves were taken for letter tab, in a document not read as letters, is read again as the notation it is.
            // Decoded again from what is left of the document's one pixel budget.
            if (!letters && sheets[i] is { LettersMade: true } && pictures[i] is { } picture
                && picture.Decode(context.Pictures, ref pixelsLeft, context) is { } image) sheets[i] = ReadSheet(Measure(image, context, nets.Denoise), context, i == 0, nets with { Letters = null });
            if (sheets[i] is { } sheet) Write(set.Pages[i], sheet, classifier, review, i + 1, letters);
            else if (pictures[i] is not null) review.Add(new PdfReviewItem(0, 0, i + 1, 0, $"the picture of page {i + 1} could not be read"));
        }
    }

    /// <summary>The page geometry of a picture (cleaned by RasterCleanup: even light, level, straight), enlarged first when its staves are too close to read the glyphs between them.</summary>
    internal static RasterPage Measure(GreyImage image, ImportContext context, DenoiseNet? denoise)
    {
        var prepared = RasterCleanup.Prepare(image, context, denoise);
        var darkened = Darkened(prepared);
        var page = Tracked(RasterPage.Analyse(darkened, context), context);
        page.Faint = !ReferenceEquals(darkened, prepared);
        // The enlarged-pixel cap also holds for the picture enlarged: a photo squared by RasterCleanup may be up to 16 times the one decoded.
        var factor = Math.Min(RasterPage.EnlargeFactor(image, page.StaffSpacing), RasterPage.EnlargeFactor(page.Image, page.StaffSpacing));
        if (factor <= 1) return page;
        context.Check();
        var enlarged = RasterPage.Analyse(RasterPage.Enlarged(page.Image, factor, context, page.StaffSpacing >= RasterPage.ReadableSpacing), context, factor);
        if (enlarged.Staves.Count < page.Staves.Count) return page;
        (enlarged.Faint, enlarged.Tracked) = (page.Faint, page.Tracked);   // the enlarged page is the same paper: pale ink and a bent staff still say how to read it
        return enlarged;
    }

    /// <summary>A page written in pale ink (its darkest ink well above black: pencil, faded brown ink) with its greys stretched so that ink
    /// reaches black and paper stays paper; a page with dark ink as it was.</summary>
    internal static GreyImage Darkened(GreyImage image)
    {
        var histogram = new int[256];
        foreach (var p in image.Pixels) histogram[p]++;
        var paper = Array.IndexOf(histogram, histogram.Max());
        if (paper < 128) return image;
        // The ink level: the grey a twentieth of the clearly-not-paper pixels are at or under (a sparse page's black is still black).
        long marks = 0;
        for (var v = 0; v < paper - 20; v++) marks += histogram[v];
        if (marks == 0) return image;
        long seen = 0;
        var ink = 0;
        for (; ink < 256 && (seen += histogram[ink]) < 0.05 * marks; ink++) { }
        if (ink < 0.45 * paper || ink >= paper - 20) return image;
        var pixels = new byte[image.Pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)Math.Clamp((int)Math.Round((image.Pixels[i] - ink) * (double)paper / (paper - ink)), 0, 255);
        return image with { Pixels = pixels };
    }

    /// <summary>The page flattened along its traced staff lines (RasterStaffTracker) when that finds more staves, or the same staves with a
    /// fifth of a staff's line length bent off its row or a tenth longer (a hand-ruled or bowed page); else the page as it was. A page with tab staves is kept as it was
    /// unless flattening finds more staves: fret digits sit on the lines and are bent by the flattening, and RasterCleanup's strip shifts
    /// already straighten a wobbly tab page.</summary>
    private static RasterPage Tracked(RasterPage page, ImportContext context)
    {
        if (RasterStaffTracker.Flatten(page.Image, context) is not { } flat) return page;
        var other = RasterPage.Analyse(flat.Image, context);
        if (page.Staves.Any(s => s.IsTab) && other.Staves.Count <= page.Staves.Count) return page;
        // As many staves but a tenth more of their length found (a bowed staff whose straight-row reading starts or ends early) also says bent.
        static double Length(RasterPage p) => p.Staves.Sum(s => s.Right - s.Left);
        var same = other.Staves.Count == page.Staves.Count && other.Staves.Count > 0;
        if (!(other.Staves.Count > page.Staves.Count || same && (flat.Warp >= 0.2 || Length(other) >= 1.1 * Length(page)))) return page;
        other.Tracked = true;
        return other;
    }

    /// <summary>The frets a tab staff's glyphs read as (in page pixels), each with the glyphs it was read from: for training the digit network on what
    /// the reader itself makes of them.</summary>
    internal static List<(PdfFret Fret, List<RasterDigit> Glyphs)> GlyphFrets(List<RasterDigit> digits, DigitClassifier classifier, int typical)
    {
        var glyphs = new List<(PdfFret, List<RasterDigit>)>();
        Frets(digits, classifier, typical, 1, glyphs);
        return glyphs;
    }

    /// <summary>The digit glyphs of each metronome mark over a page's first staff, left to right: for training the notation-digit network.</summary>
    internal static List<List<DigitFeatures>> TempoGlyphs(RasterPage page)
    {
        var (all, _, _) = LetterStaves(page, null);
        return all.OrderBy(s => s.Top).Take(1).SelectMany(s => Tempos(page, s, 0)).OrderBy(t => t.Item1).Select(t => t.Item4).ToList();
    }

    /// <summary>The notes of each notation staff of a page, top to bottom, as read without the value network: for training it.</summary>
    internal static List<(RasterStaff Staff, RasterNotation Notation)> NotationNotes(RasterPage page)
    {
        var (all, _, _) = LetterStaves(page, null);
        var staves = all.OrderBy(s => s.Top).ToList();
        var result = new List<(RasterStaff, RasterNotation)>();
        for (var i = 0; i < staves.Count; i++)
        {
            if (staves[i].IsTab) continue;
            var above = i > 0 ? staves[i - 1].Bottom + 0.5 * staves[i - 1].Spacing : 0;
            var below = i + 1 < staves.Count ? staves[i + 1].Top - (staves[i + 1].IsTab ? 0.7 : 0.5) * staves[i + 1].Spacing : page.Height;
            result.Add((staves[i], RasterRhythm.Read(page, staves[i], above, below, new ImportContext(), staves)));
        }
        return result;
    }

    /// <summary>The tab staves of a page picture, top to bottom, with the digit patches found on each (for the harness that trains the
    /// networks on pages TabForge draws).</summary>
    internal static List<(RasterStaff Staff, List<RasterDigit> Digits)> TabDigits(RasterPage page)
    {
        var (all, _, _) = LetterStaves(page, null);
        return all.Where(s => s.IsTab).OrderBy(s => s.Top).Select(s => (s, RasterGlyphs.TabGlyphs(page, s, RasterTabRhythm.Header(page, s).Item2).Digits)).ToList();
    }

    /// <summary>The trained networks a document's pages are read with (null: none shipped).</summary>
    private sealed record Nets(DigitNet? Letters, LegatoNet? Legato, TechNet? Tech, RhythmNet? Rhythm, DenoiseNet? Denoise);

    private static Sheet ReadSheet(RasterPage page, ImportContext context, bool first, Nets nets)
    {
        var letterNet = nets.Letters;
        var (all, tabSpacing, byLetters) = LetterStaves(page, letterNet);
        var sheet = new Sheet
        {
            Height = page.Height, TabSpacing = tabSpacing, Scale = page.Scale, StaffSpacing = page.StaffSpacing, KindGuessed = page.KindGuessed, Staves = all,
            Verticals = page.Verticals, LettersMade = byLetters,
        };
        var staves = all.OrderBy(s => s.Top).ToList();
        var (legatoNet, techNet, rhythmNet) = (nets.Legato, nets.Tech, nets.Rhythm);
        if (first && staves.Count > 0 && page.TabSpacing > 0) ReadTunings(page, sheet, staves);
        for (var i = 0; i < staves.Count; i++)
        {
            context.Check();
            var staff = staves[i];
            var above = i > 0 ? staves[i - 1].Bottom + 0.5 * staves[i - 1].Spacing : 0;
            if (staff.IsTab)
            {
                var (signature, from) = RasterTabRhythm.Header(page, staff);
                sheet.Tabs[staff] = RasterGlyphs.TabGlyphs(page, staff, from);
                sheet.Legatos[staff] = Legatos(page, staff, sheet.Tabs[staff].Digits, legatoNet);
                if (techNet is not null) sheet.Marks[staff] = TechNet.Read(techNet, page, staff, sheet.Tabs[staff].Digits);
                sheet.Spans[staff] = RasterSpans.Find(page, staff, above);
                sheet.Taps[staff] = RasterSpans.Taps(page, staff, above);
                sheet.Bends[staff] = RasterSpans.Bends(page, staff, above);
                if (letterNet is not null) sheet.Letters[staff] = RasterLetterTab.Read(page, staff, letterNet, from);
                if (i == 0 || staves[i - 1].IsTab) sheet.TabRhythms[staff] = (RasterTabRhythm.Read(page, staff, above, from), signature);
            }
            else
            {
                var below = i + 1 < staves.Count ? staves[i + 1].Top - (staves[i + 1].IsTab ? 0.7 : 0.5) * staves[i + 1].Spacing : page.Height;
                sheet.Notations[staff] = RasterRhythm.Read(page, staff, above, below, context, staves, rhythmNet);
                // A page with no tab: the notes' pitches are read, and the fingering engine chooses their frets.
                if (tabSpacing <= 0) sheet.Pitches[staff] = RasterPitch.Read(page, staff, sheet.Notations[staff], page.Verticals);
                // The first page's notes over a tab whose tuning the header did not give: their pitches tell the strings' (TuningFromNotes).
                else if (first && sheet.Tuning?.HighToLow is not { Length: > 0 } && i + 1 < staves.Count && staves[i + 1].IsTab)
                    sheet.TabPitches[staves[i + 1]] = RasterPitch.Read(page, staff, sheet.Notations[staff], page.Verticals);
            }
            if (i == 0 || staves[i - 1].IsTab) sheet.Tempos.AddRange(Tempos(page, staff, above));
            sheet.Repeats[staff] = Repeats(page, staff);
            if (tabSpacing <= 0 && i + 1 < staves.Count && !staff.IsTab && !staves[i + 1].IsTab && Braced(page, staff, staves[i + 1])) sheet.Braced.Add(staff);
        }
        return sheet;
    }

    /// <summary>The repeat signs on a staff: a bar line with two dots beside it, one in each of the two middle spaces (a 5-line staff; on a
    /// tab staff the spaces either side of its middle), level with each other; dots right of it start a repeat, left of it end one (both:
    /// an end and a start). Each dot is a filled round patch a quarter to three quarters of a spacing across.</summary>
    internal static List<(double X, bool Start)> Repeats(RasterPage page, RasterStaff staff)
    {
        var sp = staff.Spacing;
        var found = new List<(double X, bool Start)>();
        var lines = page.Verticals.Where(v => v.X > staff.Left + 2 * sp && v.X < staff.Right + 0.5 * sp && v.Top <= staff.Top + 0.3 * sp && v.Bottom >= staff.Bottom - 0.3 * sp)
            .Select(v => v.X).Order().ToList();
        if (lines.Count == 0) return found;
        var mid = staff.Ys.Length / 2;
        double upper = (staff.Ys[mid - 1] + staff.Ys[mid]) / 2, lower = (staff.Ys[mid] + staff.Ys[Math.Min(staff.Ys.Length - 1, mid + 1)]) / 2;
        if (staff.Ys.Length % 2 == 0) (upper, lower) = ((staff.Ys[mid - 2] + staff.Ys[mid - 1]) / 2, (staff.Ys[mid] + staff.Ys[mid + 1]) / 2);
        var blobs = new RasterBlobs(page, (int)(staff.Left + sp), (int)staff.Top, (int)Math.Min(page.Width, staff.Right + sp), (int)staff.Bottom + 1, staff: staff);
        var dots = blobs.Blobs.Where(b => b.Width >= 0.25 * sp && b.Width <= 0.75 * sp && b.Height >= 0.25 * sp && b.Height <= 0.75 * sp
            && b.Pixels >= 0.5 * b.Width * b.Height).ToList();
        foreach (var side in new[] { 1, -1 })
        {
            var pairs = dots.Where(a => Math.Abs(a.CentreY - upper) <= 0.3 * sp).SelectMany(a => dots.Where(b => Math.Abs(b.CentreY - lower) <= 0.3 * sp
                && Math.Abs(b.CentreX - a.CentreX) <= 0.3 * sp).Select(b => (a.CentreX + b.CentreX) / 2));
            foreach (var x in pairs)
            {
                var line = lines.Where(l => side * (x - l) >= 0.2 * sp && side * (x - l) <= 1.6 * sp).OrderBy(l => Math.Abs(x - l)).Select(l => (double?)l).FirstOrDefault();
                if (line is { } at && !found.Any(f => f.Start == (side > 0) && Math.Abs(f.X - at) < sp)) found.Add((at, side > 0));
            }
        }
        return found;
    }

    /// <summary>Whether a brace joins two notation staves: a stroke just left of their start (clear of the system's line) inked on nearly
    /// every row from the upper staff's top to the lower one's bottom, no wider than a spacing and a half, whose centre swings by a third of
    /// a spacing or more (a brace's curves; a band score's bracket or line is straight).</summary>
    internal static bool Braced(RasterPage page, RasterStaff upper, RasterStaff lower)
    {
        var sp = upper.Spacing;
        var left = Math.Min(upper.Left, lower.Left);
        if (Math.Abs(upper.Left - lower.Left) > sp || lower.Top - upper.Bottom > 12 * sp) return false;
        int x0 = (int)Math.Max(0, left - 3 * sp), x1 = (int)Math.Min(page.Width - 1, left - 0.25 * sp), y0 = (int)Math.Ceiling(upper.Top), y1 = (int)lower.Bottom;
        if (x1 - x0 < 2 || y1 <= y0) return false;
        var centres = new List<double>();
        for (var y = y0; y <= y1; y++)
        {
            var dark = Enumerable.Range(x0, x1 - x0 + 1).Where(x => page.At(x, y) <= page.LineLevel).ToList();
            if (dark.Count > 0 && dark[^1] - dark[0] <= 1.5 * sp) centres.Add(dark.Average());
        }
        if (centres.Count < 0.85 * (y1 - y0 + 1)) return false;
        var middle = centres.Skip(centres.Count / 10).Take(centres.Count * 8 / 10).ToList();
        return middle.Max() - middle.Min() >= 0.33 * sp;
    }

    /// <summary>A page whose 5-line staves were all taken for notation, but some hold mostly letters (old tablature on five lines, as Spanish
    /// guitar books print it): those staves made tab, with their spacing as the page's tab spacing (ByLetters set); any other page as it was measured.</summary>
    private static (List<RasterStaff> Staves, double TabSpacing, bool ByLetters) LetterStaves(RasterPage page, DigitNet? net)
    {
        if (page.TabSpacing > 0 || net is null) return (page.Staves, page.TabSpacing, false);
        var made = page.Staves.Select(s =>
        {
            var read = RasterLetterTab.Read(page, s, net);
            var sure = read.Count(l => l.Sure);
            return sure >= LeastLetters && sure >= 0.15 * RasterLetterTab.Glyphs(page, s).Count && Plausible(read) ? s with { IsTab = true } : s;
        }).ToList();
        var spacings = made.Where(s => s.IsTab).Select(s => s.Spacing).Order().ToList();
        return spacings.Count == 0 ? (page.Staves, 0, false) : (made, spacings[spacings.Count / 2], true);
    }

    /// <summary>The sure letters a document (or a 5-line staff) holds at least to be read as letter tablature.</summary>
    private const int LeastLetters = 8;

    /// <summary>Whether the sure letters read look like tablature: three in four within the first eight frets (a to h), as lute and guitar
    /// music mostly is; beamed notes and stems taken for letters read as m and p.</summary>
    private static bool Plausible(List<RasterLetter> read)
    {
        var sure = read.Where(l => l.Sure).ToList();
        return sure.Count(l => l.Fret <= 7) >= 0.75 * sure.Count;
    }

    /// <summary>The first page's tuning: the label text above the first staff (clear of the tempo and section line just over it) and
    /// letters left of each tab staff.</summary>
    private static void ReadTunings(RasterPage page, Sheet sheet, List<RasterStaff> staves)
    {
        var text = DigitClassifier.LoadText();
        if (text.TemplateCount == 0) return;
        var bottom = (int)(staves[0].Top - 1.8 * page.TabSpacing);
        if (bottom > 0)
        {
            var lines = RasterText.Lines(page, text, 0, 0, page.Width, bottom);
            sheet.Tuning = RasterTuning.FromHeader(lines);
            // Text in a small enlarged picture reads poorly: a capo or tuning printed there may have been missed.
            sheet.HeaderUnread = sheet.Tuning is null && page.Scale > 1 && lines.Count > 0;
        }
        foreach (var tab in staves.Where(s => s.IsTab))
            if (RasterTuning.FromStaffLetters(page, tab, text) is { } letters) sheet.StaffTunings[tab] = letters;
    }

    /// <summary>"= 120" above a staff (up to seven spacings over it: a metronome mark stands above the dynamics and the notes over the staff):
    /// two thin bars stacked like an equals sign, then up to three digits on one baseline right of it (a piece of a digit, inside another's
    /// width, is no digit of its own). A blurred picture's equals sign may be one patch, and two digits one patch.</summary>
    private static List<(double, double, double, List<DigitFeatures>)> Tempos(RasterPage page, RasterStaff staff, double above, int? level = null)
    {
        // None found at the staff lines' level (blur can join a mark to the text round it): once more at a level between ink and paper.
        if (level is null)
            return Tempos(page, staff, above, page.LineLevel) is { Count: > 0 } atLines ? atLines : Tempos(page, staff, above, (page.Ink + page.Paper) / 2);
        var u = staff.IsTab ? 0.55 * staff.Spacing : staff.Spacing;
        var blobs = new RasterBlobs(page, (int)staff.Left - (int)(2 * u), (int)Math.Max(above, staff.Top - (staff.IsTab ? 5 : 7) * u), (int)staff.Right, (int)(staff.Top - 0.3 * u), level ?? page.LineLevel);
        var found = new List<(double, double, double, List<DigitFeatures>)>();
        var bars = blobs.Blobs.Where(b => b.Height <= 0.35 * u && b.Width >= 0.35 * u && b.Width <= 1.3 * u).OrderBy(b => b.Top).ToList();
        // A blurred picture joins the two bars into one patch: its middle third is lighter than its top and bottom thirds.
        bool Banded(RasterBlob b)
        {
            double Row(int y) => Enumerable.Range(b.Left, b.Width).Average(x => page.InkOf(x, y));
            int third = Math.Max(1, b.Height / 3);
            var middle = Enumerable.Range(b.Top + third, Math.Max(1, b.Height - 2 * third)).Min(Row);
            var bands = Math.Min(Enumerable.Range(b.Top, third).Max(Row), Enumerable.Range(b.Bottom - third + 1, third).Max(Row));
            return bands - middle >= 0.08 && middle < 0.87 * bands;
        }
        var joined = blobs.Blobs.Where(b => b.Height >= 0.2 * u && b.Height <= 0.7 * u && b.Width >= 0.35 * u && b.Width <= 1.3 * u && b.Height >= 4 && Banded(b));
        foreach (var a in bars.Concat(joined))
        {
            if (!bars.Any(b => b.Top - a.Bottom >= 0.05 * u && b.Top - a.Bottom <= 0.6 * u && Math.Abs(b.Left - a.Left) <= 0.2 * u && Math.Abs(b.Right - a.Right) <= 0.2 * u)
                && a.Height <= 0.35 * u)
                continue;
            // Blur can join the digits to a line of text just over them: then the digits are looked for again in a band level with the sign,
            // at a darker level than the staff lines' (the blurred gap between two lines of text is lighter than ink).
            var source = blobs;
            var digits = Digits(source, a);
            if (digits.Count < 2)
            {
                source = new RasterBlobs(page, a.Right, (int)Math.Max(0, a.Top - 0.9 * u), Math.Min((int)staff.Right, a.Right + (int)(4 * u)), (int)(a.Bottom + 0.45 * u), (page.Ink + page.Paper) / 2);
                digits = Digits(source, a);
            }
            // A blurred equals sign is one patch: the digits after it stand well over it (a letter of a heading, banded like an "s", does not).
            if (a.Height > 0.35 * u && digits.Any(d => d.Height < 1.4 * a.Height)) continue;
            if (digits.Count >= 2) found.Add((a.Left, digits.Max(d => d.Bottom), digits.Max(d => d.Height), digits.Select(d => RasterGlyphs.Features(page, source, d)).ToList()));
        }
        return found;

        // Up to three digits on one baseline right of the sign, level with it (not a header line just over or under it).
        List<RasterBlob> Digits(RasterBlobs from, RasterBlob a)
        {
            var digits = new List<RasterBlob>();
            var right = a.Right;
            var tall = from.Blobs.Where(b => b.Left > a.Right && b.Height >= 0.6 * u && b.Height <= (staff.IsTab ? 1.6 : 1.8) * u
                && b.Top <= a.Top && b.Bottom >= a.Bottom).SelectMany(b => Split(from, b)).ToList();
            foreach (var b in tall.Where(b => !tall.Any(o => o != b && o.Left <= b.Left && o.Right >= b.Right && o.Height > b.Height)).OrderBy(b => b.Left))
            {
                if (b.Left - right > (digits.Count == 0 ? 1.2 : 0.5) * u || digits.Count == 3) break;
                if (digits.Count > 0 && Math.Abs(b.Bottom - digits[0].Bottom) > 0.25 * u) break;
                digits.Add(b);
                right = b.Right;
            }
            return digits;
        }

        // Digits run together (a blurred picture): as many as its width holds at a bold digit's 0.7 of its height, each cut at the
        // lightest column near where the even division falls.
        IEnumerable<RasterBlob> Split(RasterBlobs blobs, RasterBlob b)
        {
            var pieces = Math.Clamp((int)Math.Round(b.Width / (0.7 * b.Height)), 1, 3);
            if (b.Width <= 1.1 * b.Height) pieces = 1;
            var left = b.Left;
            for (var n = 1; n < pieces; n++)
            {
                var aim = b.Left + n * b.Width / pieces;
                var cut = Enumerable.Range(aim - b.Width / (3 * pieces), 2 * b.Width / (3 * pieces) + 1)
                    .MinBy(x => Enumerable.Range(b.Top, b.Height).Sum(y => blobs.LabelAt(x, y) == b.Label ? page.InkOf(x, y) : 0));
                yield return b with { Left = left, Right = cut - 1 };
                left = cut + 1;
            }
            yield return b with { Left = left };
        }
    }

    /// <summary>The digit classifier after learning the clear fret glyphs of the sheets <paramref name="learns"/> takes, and those glyphs.</summary>
    private static (DigitClassifier Classifier, List<DigitFeatures> Digits) Learned(IEnumerable<Sheet?> sheets, Func<Sheet, bool> learns)
    {
        var classifier = DigitClassifier.Load();
        var digits = sheets.Where(s => s is not null && learns(s)).SelectMany(s => s!.Tabs.Values.SelectMany(t => t.Digits)).Select(d => d.Features).ToList();
        classifier.Learn(digits.Select(f => (f, classifier.Classify(f))));
        return (classifier, digits);
    }

    /// <summary>Whether a sheet's tab glyphs teach the classifier: not when its 5-line staves were taken for letter tab in a document that is
    /// not letter tablature (those glyphs are note heads and accidentals, and the page is read again as notation).</summary>
    internal static bool LearnsFrom(bool lettersMade, bool letters) => letters || !lettersMade;

    /// <summary>The "too coarse" warning: a tab spacing under 12 pixels as decoded (<paramref name="tabSpacing"/> is measured on the picture
    /// enlarged <paramref name="scale"/> times, which reads the glyphs but adds no detail).</summary>
    internal static bool TooCoarse(double tabSpacing, int scale) => tabSpacing / Math.Max(1, scale) is > 0 and < 12;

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
                BracedBelow = sheet.Braced.Contains(staff),
            };
        pdf.Staves = staves.Values.ToList();
        // A painted page's own drawing is in PDF points, not the picture's: its strokes would cross the staves read here as stray bar lines.
        pdf.Lines.Clear();
        pdf.Fills.Clear();
        // On a page with no tab, stems through a staff are as tall as bar lines: a vertical beside a head is left out, and so is an upright
        // stroke of a time signature's digits (the 3 over 8 of a change of signature after a bar line).
        bool Stem(RasterVertical v) => page.TabSpacing <= 0 && sheet.Notations.Any(n => v.Top <= n.Key.Bottom && v.Bottom >= n.Key.Top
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
