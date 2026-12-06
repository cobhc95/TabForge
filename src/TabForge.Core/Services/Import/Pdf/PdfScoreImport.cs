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
    public int Numerator { get; init; }
    public int Denominator { get; init; }
    public double EndX { get; init; }
    public int? Tempo { get; set; }
    public string? Section { get; set; }
    public List<PdfBeat>?[] Beats { get; init; } = Array.Empty<List<PdfBeat>?>();
}

// Owns: the PDF import pipeline (File > Import > PDF, run in the import worker): structure, pages, systems, then each system's bars and
//   each track's beats with everything uncertain collected as review items; the plain refusals for pictures-only and tab-less PDFs.
// Does not own: the file structure (PdfDocument), the drawing (PdfContent), the geometry rules (PdfTabLayout, PdfRhythm, PdfHeader)
//   or the song building and notice (PdfSongBuilder).
// Tests: PdfImportTests.
/// <summary>Reads a vector PDF with a tab staff (a Guitar Pro export) into a song. Pitch is open string plus fret; the notation staff gives rhythm only.</summary>
internal static class PdfScoreImport
{
    public const string PicturesOnly = "This PDF holds only pictures of the pages (a scan or photo), which TabForge cannot read. "
        + "Convert it to MusicXML with an OMR (music recognition) program and import that.";
    public const string NoTabStaff = "TabForge can read only PDFs that contain a tab staff for now, such as a Guitar Pro PDF export.";
    public const string NoFrets = "This PDF has a tab staff, but its fret numbers could not be read: only Guitar Pro PDF exports are supported for now.";
    public const string RhythmGuessed = "rhythm guessed", LengthMismatch = "bar length does not match the time signature", UnknownSymbol = "unknown symbol skipped",
        Unconfirmed = "fret glyph code not confirmed", LegatoSkipped = "slur or legato mark skipped", PalmMuteGuessed = "palm mute length guessed",
        StaffCountChanged = "staff count changed", NotationOnly = "notation-only staff skipped", TuningGuessed = "tuning not found: standard tuning assumed",
        TempoGuessed = "tempo not found: 120 assumed", TieGuessed = "tied notes copied from the previous beat";

    public static PdfImportResult Read(byte[] raw, string path, ImportContext context)
    {
        try { return ReadPdf(raw, path, context); }
        catch (Exception ex) when (ex is not (InvalidDataException or OperationCanceledException or OutOfMemoryException))
        {
            throw new InvalidDataException(PdfDocument.Standard, ex);
        }
    }

    private static PdfImportResult ReadPdf(byte[] raw, string path, ImportContext context)
    {
        var document = PdfDocument.Open(raw, context);
        if (AttachedSong(document) is { } song) return new PdfImportResult(song, new List<PdfReviewItem>());
        var set = PdfContent.Read(document, context);
        var picturesOnly = set.Pages.All(p => p.Glyphs.Count == 0) && set.Pages.Sum(p => p.ImageArea) >= 0.5 * set.Pages.Sum(p => p.Area);
        var systems = new List<PdfSystem>();
        for (var i = 0; i < set.Pages.Count; i++)
        {
            context.Check();
            systems.AddRange(PdfTabLayout.Systems(set.Pages[i], i + 1));
        }
        if (systems.Count == 0) throw new InvalidDataException(picturesOnly ? PicturesOnly : NoTabStaff);
        var review = new List<PdfReviewItem>();
        var bars = ReadBars(set, systems, review, context);
        if (bars.All(b => b.Beats.All(beats => beats is null || beats.All(beat => beat.IsRest))))
            throw new InvalidDataException(picturesOnly ? PicturesOnly : NoFrets);
        return PdfSongBuilder.Build(set, systems, bars, review, path, context);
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
        try { return Project.ProjectService.RestorePersistedBytes(document.Decode(stream)); }
        catch (InvalidDataException ex)
        {
            Log.Trace.Error(Log.Trace.Import, "PDF attached song: " + ex.Message);
            return null;
        }
    }

    private static List<PdfBar> ReadBars(PdfPageSet set, List<PdfSystem> systems, List<PdfReviewItem> review, ImportContext context)
    {
        var tracks = systems.Max(s => s.Units.Count);
        var bars = new List<PdfBar>();
        var signature = (Numerator: 4, Denominator: 4);
        var previousUnits = systems[0].Units.Count;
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
            var signatures = PdfRhythm.TimeSignatures(lead.Notation ?? lead.Tab, music);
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
        }
        return bars;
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

    private static int BarAt(PdfSystem system, double x)
    {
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
        var frets = PdfTabLayout.Frets(page, set, tab, unknown);
        var palmMutes = PdfHeader.PalmMutes(page, tab);
        for (var b = 0; b + 1 < system.BarXs.Count; b++)
        {
            double x0 = system.BarXs[b], x1 = system.BarXs[b + 1];
            var beats = new List<PdfBeat>();
            foreach (var column in PdfTabLayout.Columns(frets.Where(f => f.X >= x0 && f.X < x1), sp))
            {
                var beat = new PdfBeat { X = column[0].X, Denominator = notation is null ? 0 : PdfRhythm.ValueAt(column[0].X, notation, tabScale, notationZone, page) };
                beat.Frets.AddRange(column);
                beats.Add(beat);
            }
            if (notation is not null) beats.AddRange(PdfRhythm.Rests(notation, x0, x1, notationZone, page));
            if (notation is not null) beats.AddRange(PdfRhythm.TiedOver(notation, tabScale, x0, x1, notationZone, page, beats));
            beats.Sort((a, c) => a.X.CompareTo(c.X));
            var track = u + 1;
            HoldTies(beats, first + b > 0 ? bars[first + b - 1].Beats[u] : null, () => flag(track, b, TieGuessed));
            foreach (var accent in zone.Where(g => g.Code == PdfRhythm.Accent && g.X >= x0 && g.X < x1))
                if (beats.Where(beat => !beat.IsRest).MinBy(beat => Math.Abs(beat.X - accent.X)) is { } near && Math.Abs(near.X - accent.X) <= 3 * tabScale) near.Accent = true;
            if (zone.Any(g => g.X >= x0 && g.X < x1 && !PdfRhythm.IsKnown(g.Code)) || unknown.Any(i => page.Glyphs[i].X >= x0 && page.Glyphs[i].X < x1))
                flag(track, b, UnknownSymbol);
            if (beats.Any(beat => beat.Frets.Any(f => f.Unconfirmed))) flag(track, b, Unconfirmed);
            if (page.Fills.Any(f => f.Curved && f.MinX >= x0 && f.MaxX < x1 && f.MinY >= tab.Bottom - 0.5 * sp && f.MaxY <= tab.Top + 0.5 * sp))
                flag(track, b, LegatoSkipped);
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
