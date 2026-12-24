using TabForge.Models;
using TabForge.Services.Files;

namespace TabForge.Services.Import;

/// <summary>One uncertain item of a PDF import: track and bar (1-based; bar 0 = the whole song), the page and system it was read from, and why.</summary>
internal sealed record PdfReviewItem(int Track, int Bar, int Page, int System, string Reason);

/// <summary>The song a PDF import made and the list of items it could not read with certainty.</summary>
internal sealed record PdfImportResult(SongProject Project, List<PdfReviewItem> Review);

/// <summary>One bar of the song as read: where it came from, its time signature, tempo change, section and each track's beats.</summary>
internal sealed class PdfBar
{
    public int Page { get; init; }
    public int System { get; init; }
    public int Numerator { get; set; }
    public int Denominator { get; set; }
    public double EndX { get; init; }
    public int? Tempo { get; set; }
    public string? Section { get; set; }
    /// <summary>A repeat starts at this bar's left line or ends at its right line (a picture's repeat signs).</summary>
    public bool RepeatStart { get; set; }
    public bool RepeatEnd { get; set; }
    public List<PdfBeat>?[] Beats { get; set; } = Array.Empty<List<PdfBeat>?>();
    /// <summary>The beats of a grand staff's lower staff, by the track of its upper staff (PdfGrandStaff).</summary>
    public Dictionary<int, List<PdfBeat>?> Lower { get; } = new();
}

// Owns: the PDF import pipeline (File > Import > PDF, run in the import worker): structure, pages, systems, then each system's bars and
//   each track's beats with everything uncertain collected as review items; pages that are only pictures (and picture files) go through
//   the picture reader first; the plain refusals for unreadable pictures and tab-less PDFs.
// Does not own: the file structure (PdfDocument), the drawing (PdfContent), the picture reading (RasterPageReader), the geometry rules
//   (PdfTabLayout, PdfRhythm, PdfHeader) or the song building and notice (PdfSongBuilder).
// Tests: PdfImportTests, PdfRasterImportTests.
/// <summary>Reads a PDF with a tab staff (drawn, as Guitar Pro exports it, or pictured, as TabForge exports and scans hold it) into a song.
/// Pitch is open string plus fret; the notation staff gives rhythm only.</summary>
internal static class PdfScoreImport
{
    public const string PicturesOnly = "This PDF holds only pictures of the pages (a scan or photo), and TabForge could not read them. "
        + "Convert it to MusicXML with an OMR (music recognition) program and import that.";
    public const string NoTabStaff = "TabForge found no tab or notation staff it could read in this PDF, so there is no music to import.";
    public const string NoFrets = "This PDF has a tab staff, but TabForge could not read its fret numbers.";
    public const string RhythmGuessed = "rhythm guessed", LengthMismatch = "bar length does not match the time signature", UnknownSymbol = "unknown symbol skipped",
        Unconfirmed = "fret glyph code not confirmed", LegatoSkipped = "slur or legato mark skipped", PalmMuteGuessed = "palm mute length guessed",
        StaffCountChanged = "staff count changed", NotationOnly = "notation-only staff skipped", TuningGuessed = "tuning not found: standard tuning assumed",
        TempoGuessed = "tempo not found: 120 assumed", RhythmFilled = "one note value taken from what the bar leaves",
        SignatureGuessed = "time signature not found: 4/4 assumed",
        TuningUnconfirmed = "tuning name and string notes disagree: the notes were used", TuningFromFirstTrack = "tuning taken from the first track's label",
        TieGuessed = "tied notes copied from the previous beat", FretUnsure = "fret number not read with certainty",
        PitchUnsure = "note pitch not read with certainty", NothingRead = "no note or rest read in this bar";
    public const string NoStaffInPictures = "TabForge read the page pictures of this file but found no staff lines in them, so there is no music to import.";
    public const string NoFretsInPictures = "TabForge found a tab staff in the page pictures of this file, but could not read its fret numbers.";
    public const string EmptyStavesInPictures = "The staves in the page pictures of this file are empty (no fret numbers or notes are written on them), so there is no music to import.";
    /// <summary>The smallest share of its page a picture covers to be read as (part of) the page: logos and icons are smaller.</summary>
    internal const double PictureShare = 0.1;
    /// <summary>What the notice calls each way in (the vector drawing, a PDF's page pictures, a picture file).</summary>
    internal const string VectorKind = "PDF import", PicturesKind = "PDF import (page pictures)", PictureFileKind = "Picture import",
        PaintedKind = "PDF import (drawn pages read as pictures)", SvgKind = "SVG import";
    public const string NoPictureDecoder = "This picture format can be read only inside the TabForge app.";
    public const string TooManyPixels = "The pictures in this file are too large to read (over 100 megapixels each, or 4,000 megapixels in all).";

    public static PdfImportResult Read(byte[] raw, string path, ImportContext context) => Guarded(context, () => ReadPdf(raw, path, context));

    /// <summary>Reads a picture file (PNG or JPEG) as one page of tab: one picture is one song.</summary>
    public static PdfImportResult ReadPicture(byte[] raw, string path, ImportContext context) => Guarded(context, () =>
    {
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase)) return ReadSvg(raw, path, context);
        var set = new PdfPageSet();
        var page = new PdfPage { Area = 1 };
        page.Images.Add(PdfImageRef.ForFile(raw, Path.GetExtension(path)));
        set.Pages.Add(page);
        var review = new List<PdfReviewItem>();
        return FromPictures(set, review, path, context, PictureFileKind);
    });

    /// <summary>An SVG drawing: painted (VectorPainter) and read as a picture, since no program's SVG carries the music as such.</summary>
    private static PdfImportResult ReadSvg(byte[] raw, string path, ImportContext context)
    {
        var set = SvgPage.Read(raw, context);
        var review = new List<PdfReviewItem>();
        if (!Paint(set, context)) throw new InvalidDataException(NoTabStaff);
        return FromPictures(set, review, path, context, SvgKind);
    }

    private static PdfImportResult Guarded(ImportContext context, Func<PdfImportResult> read)
    {
        context.PicturePixelsLeft = InputLimits.MaxPdfImagePixelsInAll;
        try { return read(); }
        catch (Exception ex) when (ex is not (InvalidDataException or OperationCanceledException or OutOfMemoryException))
        {
            throw new InvalidDataException(PdfDocument.Standard, ex);
        }
    }

    private static PdfImportResult ReadPdf(byte[] raw, string path, ImportContext context)
    {
        var document = PdfDocument.Open(raw, context);
        if (!context.PdfPagesOnly && AttachedSong(document) is { } song)
        {
            context.PdfFacts = new PdfImportFacts(PdfReadKind.AttachedSong, PageCount(document), 0, 0);
            return new PdfImportResult(song, new List<PdfReviewItem>());
        }
        var set = PdfContent.Read(document, context);
        // No text at all and a page-sized picture somewhere (a short song's export or a cropped scan covers only part of its page).
        var picturesOnly = set.Pages.All(p => p.Glyphs.Count == 0) && set.Pages.Any(p => p.Images.Any(i => i.Area >= PictureShare * p.Area));
        var review = new List<PdfReviewItem>();
        var vectorSystems = Systems(set, context).Count;
        // Text with a picture of the tab (a document with a screenshot pasted in): with no staff drawn as lines, its pictures are read.
        var picturesToo = !picturesOnly && vectorSystems == 0 && set.Pages.Any(p => p.Images.Any(i => i.Area >= PictureShare * p.Area));
        if (picturesToo)
        {
            try
            {
                return FromPictures(set, review, path, context, PicturesKind);
            }
            catch (InvalidDataException ex)
            {
                Log.Trace.Error(Log.Trace.Import, "PDF pictures beside text: " + ex.Message);
                set = PdfContent.Read(document, context);
                review.Clear();
            }
        }
        if (!picturesOnly || vectorSystems > 0)
        {
            try { return FromPages(set, review, path, context, VectorKind); }
            catch (InvalidDataException ex) when (ex.Message is NoTabStaff or NoFrets)
            {
                // Notation or tab from another program: the pages are painted and read like a scan, so no drawn PDF is refused for being drawn.
                Log.Trace.Error(Log.Trace.Import, "PDF drawing: " + ex.Message + " Reading the painted pages.");
                review.Clear();
                if (!Paint(set, context)) throw;
                try
                {
                    return FromPictures(set, review, path, context, PaintedKind);
                }
                catch (InvalidDataException painted) when (painted.Message is NoStaffInPictures or PicturesOnly)
                {
                    Log.Trace.Error(Log.Trace.Import, "PDF painted pages: " + painted.Message);
                    throw new InvalidDataException(ex.Message);
                }
            }
        }
        return FromPictures(set, review, path, context, PicturesKind);
    }

    /// <summary>Gives every drawn page its painting (VectorPainter, made when the picture reader decodes it) as its one page picture; false when no page draws anything.</summary>
    private static bool Paint(PdfPageSet set, ImportContext context)
    {
        var painted = false;
        foreach (var font in set.Fonts) (_, _) = (font.Program?.Value, font.Bitmaps?.Value);   // read once, here, before pages are painted in parallel
        foreach (var page in set.Pages)
        {
            context.Check();
            var pictures = page.Images.Where(i => i.Refusal is null).ToList();
            page.Images.Clear();
            page.Staves = null;
            page.Raster = null;
            if (page.Lines.Count + page.Fills.Count + page.Glyphs.Count + pictures.Count == 0) continue;
            var drawn = page;
            page.Images.Add(PdfImageRef.ForPainting(() => VectorPainter.Paint(drawn, set, context, pictures), Math.Max(page.Area, 1)));
            painted = true;
        }
        return painted;
    }

    private static List<PdfSystem> Systems(PdfPageSet set, ImportContext context)
    {
        var systems = new List<PdfSystem>();
        for (var i = 0; i < set.Pages.Count; i++)
        {
            context.Check();
            systems.AddRange(PdfTabLayout.Systems(set.Pages[i], i + 1));
        }
        return systems;
    }

    private static PdfImportResult FromPages(PdfPageSet set, List<PdfReviewItem> review, string path, ImportContext context, string kind)
    {
        var pictured = kind != VectorKind;   // read from pictures, even when no page picture held a staff
        var systems = Systems(set, context);
        if (systems.Count == 0) throw new InvalidDataException(pictured ? NoStaffInPictures : NoTabStaff);
        var bars = ReadBars(set, systems, review, context);
        PdfGrandStaff.Merge(systems, bars, review);
        if (bars.All(b => b.Beats.All(beats => beats is null || beats.All(beat => beat.IsRest))))
            throw new InvalidDataException(!pictured ? NoFrets : set.Pages.All(p => p.Raster?.Blank != false) ? EmptyStavesInPictures : NoFretsInPictures);
        return PdfSongBuilder.Build(set, systems, bars, review, path, context, kind);
    }

    private const double AsMany = .95;

    private static int Notes(PdfImportResult song) => song.Project.Tracks.Sum(t => t.Measures.Sum(m => m.Cells.Concat(m.Voice2Cells).Sum(c => c.Notes.Count)));

    /// <summary>A song from page pictures: read by the sheet networks when they ship with this build and the pages hold one part they can read, else by
    /// the picture reader (pianos, scores of several parts, letter tablature).</summary>
    private static PdfImportResult FromPictures(PdfPageSet set, List<PdfReviewItem> review, string path, ImportContext context, string kind)
    {
        var read = SheetImport.Read(set, path, context, kind, out var unsure);
        if (read is not null && unsure == 0) return read;
        var report = (context.PdfNotice, context.PdfReview, context.PdfFacts);
        try
        {
            RasterPageReader.Read(set, context, review);
            var other = FromPages(set, review, path, context, kind);
            // Fewer bars in doubt are no gain when notes were left out of them.
            if (read is null || context.PdfFacts!.FlaggedBars < unsure * other.Project.Tracks.Max(t => t.Measures.Count) && Notes(other) >= AsMany * Notes(read)) return other;
        }
        catch (InvalidDataException ex) when (read is not null)
        {
            Log.Trace.Error(Log.Trace.Import, "Picture reader: " + ex.Message + " The sheet networks' reading stays.");
        }
        (context.PdfNotice, context.PdfReview, context.PdfFacts) = report;
        return read;
    }

    /// <summary>The catalogue key of the song a TabForge PDF export attaches: the same text as Score.ScorePdfWriter.SongKey (that namespace is not referenced here).</summary>
    internal const string AttachedSongKey = "TabForgeProject";

    /// <summary>
    /// The song a TabForge PDF export attached (<see cref="AttachedSongKey"/>), or null when there is none or it cannot be used: the pages are then
    /// read as usual. Bounded like an embedded .gp project.
    /// </summary>
    private static SongProject? AttachedSong(PdfDocument document)
    {
        if (document.Dict(document.Trailer.GetValueOrDefault("Root"))?.GetValueOrDefault(AttachedSongKey) is not { } reference
            || document.Resolve(reference) is not PdfStream stream || stream.Length > InputLimits.MaxTforgeFileBytes) return null;
        try
        {
            // Validated like a .tforge from disk and migrated the same way; only the music is kept (SharedSong), whatever the file carries.
            var song = Project.ProjectService.RestorePersistedBytes(document.Decode(stream));
            Project.ProjectService.RunLoadMigrations(song);
            Project.SharedSong.Strip(song);
            return song;
        }
        catch (InvalidDataException ex)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF attached song: " + ex.Message);
            return null;
        }
    }

    /// <summary>The page count the document's page tree states (0 when it states none).</summary>
    private static int PageCount(PdfDocument document)
    {
        var pages = document.Dict(document.Dict(document.Trailer.GetValueOrDefault("Root"))?.GetValueOrDefault("Pages"));
        return (int)Math.Clamp(document.Number(pages?.GetValueOrDefault("Count")), 0, int.MaxValue);
    }

    private static List<PdfBar> ReadBars(PdfPageSet set, List<PdfSystem> systems, List<PdfReviewItem> review, ImportContext context)
    {
        var tracks = systems.Max(s => s.Units.Count);
        var bars = new List<PdfBar>();
        var signature = (Numerator: 4, Denominator: 4);
        var previousUnits = systems[0].Units.Count;
        var signatureRead = false;
        foreach (var system in systems)
        {
            context.Check();
            var page = set.Pages[system.Page - 1];
            var first = bars.Count;
            void Flag(int track, int bar, string reason) => review.Add(new PdfReviewItem(track, first + bar + 1, system.Page, system.Number, reason));
            if (PdfHeader.PrintedBarNumber(page, system) is { } printed && printed != first + 1)
                Flag(0, 0, $"bar count differs from the printed bar number {printed}");
            if (system.Units.Count != previousUnits) Flag(0, 0, StaffCountChanged);
            previousUnits = system.Units.Count;
            if (system.NotationOnlyStaves > 0) Flag(0, 0, NotationOnly);
            var lead = system.Units[0];
            var music = page.Glyphs.Where(g => g.Font >= 0 && set.Fonts[g.Font].IsMusic).ToList();
            var signatures = page.Raster?.Signatures(lead.Notation ?? lead.Tab) ?? PdfRhythm.TimeSignatures(lead.Notation ?? lead.Tab, music);
            signatureRead |= signatures.Count > 0;
            for (var b = 0; b + 1 < system.BarXs.Count; b++)
            {
                foreach (var ts in signatures.Where(t => t.X >= system.BarXs[b] && t.X < system.BarXs[b + 1])) signature = (ts.Numerator, ts.Denominator);
                bars.Add(new PdfBar { Page = system.Page, System = system.Number, Numerator = signature.Numerator, Denominator = signature.Denominator,
                    EndX = system.BarXs[b + 1], Beats = new List<PdfBeat>?[tracks] });
            }
            for (var u = 0; u < system.Units.Count; u++)
                ReadUnit(page, set, system, u, music, bars, first, (track, bar, reason) => Flag(track, bar, reason));
            foreach (var (x, bpm) in PdfHeader.Tempos(page, system, 10 * (lead.Notation?.Spacing ?? lead.Tab.Spacing)))
                if (BarAt(system, x) is var bar and >= 0) bars[first + bar].Tempo ??= bpm;
            foreach (var (bar, name) in PdfHeader.Sections(page, set, system)) bars[first + bar].Section ??= name;
            var sp = lead.Notation?.Spacing ?? lead.Tab.Spacing;
            foreach (var (x, start) in page.Raster?.Repeats(lead.Notation ?? lead.Tab) ?? new())
                if (BarAt(system, start ? x + 2 * sp : x - 2 * sp) is var bar and >= 0)
                {
                    if (start) bars[first + bar].RepeatStart = true;
                    else bars[first + bar].RepeatEnd = true;
                }
        }
        Unchanged(bars);
        // A picture may leave the signature out or draw it unreadably (a lone "3", an outlined digit): the length most bars add up to gives
        // it, and only the song is flagged; with no such length the bars stay at 4/4 and the first bar is flagged.
        if (!signatureRead && bars.Count > 0 && set.Pages.Any(p => p.Raster is not null))
        {
            if ((SmallPianoRhythm.Infer(systems, bars) ?? MeterFromBars(bars)) is { } meter)
            {
                foreach (var bar in bars) (bar.Numerator, bar.Denominator) = meter;
                review.Add(new PdfReviewItem(0, 0, bars[0].Page, bars[0].System, meter == (4, 4) ? SignatureGuessed
                    : FormattableString.Invariant($"time signature not found: {meter.Numerator}/{meter.Denominator} taken from the bar lengths")));
            }
            else review.Add(new PdfReviewItem(0, 1, bars[0].Page, bars[0].System, SignatureGuessed));
        }
        return bars;
    }

    /// <summary>A change of signature read in a picture (a stray "7" over a "4") that the bars after it do not bear out: when more of them,
    /// up to the next change, add up to the signature before it than to the new one, the change is dropped.</summary>
    private static void Unchanged(List<PdfBar> bars)
    {
        if (bars.Count == 0 || bars[0].Beats.Length == 0 || !bars.Any(b => b.Beats.Any(x => x is { Count: > 0 }))) return;
        bool Fits(PdfBar bar, int slots) => bar.Beats.FirstOrDefault(b => b is { Count: > 0 } && b.All(x => x.Denominator > 0)) is { } beats
            && PdfVoices.Lengths(beats).Any(l => Math.Abs(l - slots) < 1e-6);
        for (var c = 1; c < bars.Count; c++)
        {
            var (old, now) = ((bars[c - 1].Numerator, bars[c - 1].Denominator), (bars[c].Numerator, bars[c].Denominator));
            if (old == now) continue;
            var end = c;
            while (end < bars.Count && (bars[end].Numerator, bars[end].Denominator) == now) end++;
            int oldSlots = TabForge.Services.Music.MusicTime.BarSlots(old.Item1, old.Item2), newSlots = TabForge.Services.Music.MusicTime.BarSlots(now.Item1, now.Item2);
            var run = bars.Skip(c).Take(end - c).ToList();
            if (run.Count(b => Fits(b, oldSlots)) <= run.Count(b => Fits(b, newSlots))) continue;
            foreach (var bar in run) (bar.Numerator, bar.Denominator) = old;
            c = end - 1;
        }
    }

    /// <summary>The signature of the length (in sixteenths) that at least two bars and 40% of the bars whose values were all read add up to,
    /// among the lengths that have a plain signature (a length no signature gives, from a misread value, is no meter); null when none is that common.</summary>
    internal static (int Numerator, int Denominator)? MeterFromBars(List<PdfBar> bars)
    {
        static (int, int)? Plain(double length) => length switch
        {
            4 => (1, 4), 8 => (2, 4), 12 => (3, 4), 16 => (4, 4), 20 => (5, 4), 24 => (6, 4), 28 => (7, 4),
            6 => (3, 8), 10 => (5, 8), 14 => (7, 8), 18 => (9, 8), 30 => (15, 8), 32 => (4, 2),
            _ => null,
        };
        // A bar in two voices may add up as either voice alone: each length it may have counts once for it.
        var lengths = new List<double>();
        var read = 0;
        foreach (var bar in bars)
        {
            var beats = bar.Beats.FirstOrDefault(b => b is { Count: > 0 } && b.All(x => x.Denominator > 0));
            if (beats is null) continue;
            read++;
            lengths.AddRange(PdfVoices.Lengths(beats).Select(l => Math.Round(l, 3)).Distinct());
        }
        var common = lengths.Where(l => Plain(l) is not null).GroupBy(l => l).MaxBy(g => g.Count());
        return common is null || common.Count() < Math.Max(2, 0.4 * read) ? null : Plain(common.Key);
    }

    /// <summary>Gives each tied-over beat the frets of the beat before it (the previous bar's last for the first); one with nothing before it is
    /// dropped, and a head count that differs from the frets copied is reported.</summary>
    private static void HoldTies(List<PdfBeat> beats, List<PdfBeat>? previousBar, Action guessed)
    {
        for (var i = 0; i < beats.Count; i++)
        {
            if (!beats[i].Tied) continue;
            var before = beats.Take(i).LastOrDefault(b => !b.IsRest) ?? (i == 0 ? previousBar?.LastOrDefault(b => !b.IsRest) : null);
            if (before is null) { beats.RemoveAt(i--); continue; }
            beats[i].Frets.AddRange(before.Frets);
            if (beats[i].Heads != before.Frets.Count) guessed();
        }
    }

    /// <summary>The bar of <paramref name="system"/> that x lies in; -1 when the system has no bar (one bar line: a staff too narrow for its right edge).</summary>
    internal static int BarAt(PdfSystem system, double x)
    {
        if (system.BarXs.Count < 2) return -1;
        var bar = system.BarXs.FindLastIndex(b => b <= x + 0.5);
        return Math.Clamp(bar, 0, system.BarXs.Count - 2);
    }

    /// <summary>One track's staves in one system: frets, columns, rhythm, rests, accents and palm mutes per bar, and what was skipped.</summary>
    private static void ReadUnit(PdfPage page, PdfPageSet set, PdfSystem system, int u, List<PdfGlyph> music, List<PdfBar> bars, int first, Action<int, int, string> flag)
    {
        var unit = system.Units[u];
        var tab = unit.Tab;
        var sp = tab.Spacing;
        var tabScale = sp / PdfTabLayout.ProbeTabSpacing;
        var notation = unit.Notation;
        var top = (notation?.Top ?? tab.Top) + 10 * (notation?.Spacing ?? sp);
        if (u > 0) top = Math.Min(top, system.Units[u - 1].Tab.Bottom - 2.2 * sp);
        var bottom = tab.Bottom - 2.2 * sp;
        var zone = music.Where(g => g.Y >= bottom && g.Y <= top).ToList();
        var notationZone = notation is null ? zone : zone.Where(g => g.Y > tab.Top + sp).ToList();
        var unknown = new List<int>();
        var raster = page.Raster;
        var frets = raster?.Frets(tab) ?? PdfTabLayout.Frets(page, set, tab, unknown);
        var rhythm = notation ?? (raster?.HasRhythm(tab) == true ? tab : null);   // a picture's tab may carry its rhythm over it
        var palmMutes = PdfHeader.PalmMutes(page, tab);
        for (var b = 0; b + 1 < system.BarXs.Count; b++)
        {
            double x0 = system.BarXs[b], x1 = system.BarXs[b + 1];
            var beats = new List<PdfBeat>();
            foreach (var column in PdfTabLayout.Columns(frets.Where(f => f.X >= x0 && f.X < x1), sp))
            {
                var beat = new PdfBeat { X = column[0].X, Denominator = notation is null || raster is not null ? 0 : PdfRhythm.ValueAt(column[0].X, notation, tabScale, notationZone, page) };
                if (rhythm is not null) raster?.Fill(beat, rhythm);
                beat.Frets.AddRange(column);
                beats.Add(beat);
            }
            if (notation is not null) beats.AddRange(raster?.Rests(notation, x0, x1) ?? PdfRhythm.Rests(notation, x0, x1, notationZone, page));
            else if (rhythm is not null) beats.AddRange(raster!.Rests(rhythm, x0, x1));
            if (notation is not null) beats.AddRange(raster?.TiedOver(notation, x0, x1, beats) ?? PdfRhythm.TiedOver(notation, tabScale, x0, x1, notationZone, page, beats));
            // A note column with no fret under it but a glyph the reader could not read there: its fret was missed, it is no tie.
            if (raster is not null)
                foreach (var beat in beats.Where(b => b.Tied && raster.UnknownIn(tab, b.X - 0.8 * sp, b.X + 0.8 * sp))) beat.Unread = true;
            beats.Sort((a, c) => a.X.CompareTo(c.X));
            var track = u + 1;
            HoldTies(beats, first + b > 0 ? bars[first + b - 1].Beats[u] : null, () => flag(track, b, TieGuessed));
            foreach (var accent in zone.Where(g => g.Code == PdfRhythm.Accent && g.X >= x0 && g.X < x1))
                if (beats.Where(beat => !beat.IsRest).MinBy(beat => Math.Abs(beat.X - accent.X)) is { } near && Math.Abs(near.X - accent.X) <= 3 * tabScale) near.Accent = true;
            if (raster is not null && notation is not null)
                foreach (var ax in raster.Accents(notation).Where(x => x >= x0 && x < x1))
                    if (beats.Where(beat => !beat.IsRest).MinBy(beat => Math.Abs(beat.X - ax)) is { } near && Math.Abs(near.X - ax) <= 0.8 * notation.Spacing) near.Accent = true;
            if (zone.Any(g => g.X >= x0 && g.X < x1 && !PdfRhythm.IsKnown(g.Code)) || unknown.Any(i => page.Glyphs[i].X >= x0 && page.Glyphs[i].X < x1)
                || raster?.UnknownIn(tab, x0, x1) == true)
                flag(track, b, UnknownSymbol);
            if (beats.Any(beat => beat.Frets.Any(f => f.Unconfirmed))) flag(track, b, raster is null ? Unconfirmed : tab.IsTab ? FretUnsure : PitchUnsure);
            // Two frets on one string in one column cannot both be played: a picture's digit was misread or put on the wrong string.
            else if (raster is not null && tab.IsTab && beats.Any(beat => beat.Frets.GroupBy(f => f.String).Any(g => g.Count() > 1))) flag(track, b, FretUnsure);
            // A picture's bar with nothing read in it plays as a rest, but a printed bar holds at least a rest: what it holds was missed.
            if (raster is not null && beats.Count == 0) flag(track, b, NothingRead);
            if (page.Fills.Any(f => f.Curved && f.MinX >= x0 && f.MaxX < x1 && f.MinY >= tab.Bottom - 0.5 * sp && f.MaxY <= tab.Top + 0.5 * sp))
                flag(track, b, LegatoSkipped);
            foreach (var tap in raster?.Taps(tab) ?? new())
                if (beats.Where(beat => !beat.IsRest).MinBy(beat => Math.Abs(beat.X - tap)) is { } near && Math.Abs(near.X - tap) <= 0.6 * sp) near.Tapping = true;
            // A span's end tick stands just before the first note it does not cover.
            foreach (var (from, to, ring) in raster?.Spans(tab) ?? new())
                foreach (var beat in beats.Where(beat => beat.X >= from && beat.X <= to - 0.5 * sp && !beat.IsRest))
                    if (ring) beat.LetRing = true; else beat.PalmMute = true;
            foreach (var (from, to, single) in palmMutes)
            {
                var muted = beats.Where(beat => beat.X >= from && beat.X <= to && !beat.IsRest).ToList();
                foreach (var beat in muted) beat.PalmMute = true;
                if (single && muted.Count > 1) flag(track, b, PalmMuteGuessed);
            }
            bars[first + b].Beats[u] = beats;
        }
    }
}
