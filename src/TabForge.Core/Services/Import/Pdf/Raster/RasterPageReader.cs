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
internal static partial class RasterPageReader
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
        public bool SmallPiano { get; init; }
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
        var piano = PianoLines(page, all);
        var sheet = new Sheet
        {
            Height = page.Height, TabSpacing = tabSpacing, Scale = page.Scale, StaffSpacing = page.StaffSpacing, KindGuessed = page.KindGuessed, Staves = all,
            SmallPiano = piano != null, Verticals = piano ?? page.Verticals, LettersMade = byLetters,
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
                if (tabSpacing <= 0) sheet.Pitches[staff] = RasterPitch.Read(page, staff, sheet.Notations[staff], sheet.Verticals, piano != null && i % 2 == 1);
                // The first page's notes over a tab whose tuning the header did not give: their pitches tell the strings' (TuningFromNotes).
                else if (first && sheet.Tuning?.HighToLow is not { Length: > 0 } && i + 1 < staves.Count && staves[i + 1].IsTab)
                    sheet.TabPitches[staves[i + 1]] = RasterPitch.Read(page, staff, sheet.Notations[staff], page.Verticals);
            }
            if (i == 0 || staves[i - 1].IsTab) sheet.Tempos.AddRange(Tempos(page, staff, above));
            sheet.Repeats[staff] = Repeats(page, staff);
            if (tabSpacing <= 0 && i + 1 < staves.Count && !staff.IsTab && !staves[i + 1].IsTab && (piano != null ? i % 2 == 0 : Braced(page, staff, staves[i + 1]))) sheet.Braced.Add(staff);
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
}
