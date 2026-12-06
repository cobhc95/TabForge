using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Score;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

// Owns: the band score PDF: one private score view per chosen track, all given the widest need of each bar (as the Band view shares its
//   cards' bar widths) so every track breaks its systems at the same bars with bar N at one x; each page stacks whole groups of the tracks'
//   system rows in song order, with a name column, a bracket and a joining line at the left. The song title header is drawn once, on page 1.
// Does not own: the single-track pages and the rasteriser (ScorePdfExport.cs), the page split and scale (Core ScorePdfPagination), the
//   names and the too-many-tracks text (ScorePdfExportPresenter).
// Tests: TabForge.Avalonia.Tests.ScorePdfExportOutputTests.
public static partial class ScorePdfExport
{
    /// <summary>One staff of a band score: its probe, its header and system heights, and its full and short names.</summary>
    internal sealed record BandStaff(ScoreGeometryProbe Probe, double Header, double SystemHeight, string Name, string ShortName);

    /// <summary>
    /// A laid-out band score: the staves top to bottom, the system groups, the page width in DIPs, the scale, the raster density and the pages.
    /// <see cref="FittedPercent"/> is the size the page was reduced to so one group fits, or null when the chosen size fits.
    /// </summary>
    internal sealed record BandScore(IReadOnlyList<BandStaff> Staves, int Systems, double Header, double GroupHeight, double PageWidth,
        double PointsPerDip, double PixelsPerDip, IReadOnlyList<ScorePdfPage> Pages, int? FittedPercent);

    /// <summary>
    /// Writes the chosen tracks as one band score PDF and returns its page count and the size it was reduced to (null when not reduced); one
    /// track writes what <see cref="WritePartsAsync"/> does. <paramref name="beforePage"/> runs before each page is drawn (a progress line).
    /// Throws when one system group cannot fit a page even reduced.
    /// </summary>
    public static async Task<(int Pages, int? FittedPercent)> WriteBandScoreAsync(SongDocument document, AppSettings settings, ScorePdfExportChoice options,
        string path, Func<int, int, Task>? beforePage = null)
    {
        if (options.Tracks.Count == 1) return (await WritePartsAsync(document, settings, options, path), null);
        var band = LayOutBand(document, settings, options);
        var pages = BandPages(band);
        var count = await WriteBufferedAsync(document.Project, options.AttachSong, path, async writer =>
        {
            for (var i = 0; i < pages.Count; i++)
            {
                if (beforePage is not null) await beforePage(i, pages.Count);
                AddPage(writer, pages[i]);
            }
        });
        return (count, band.FittedPercent);
    }

    /// <summary>Lays the chosen tracks out on shared bar widths at the chosen size and splits their system groups into pages.</summary>
    internal static BandScore LayOutBand(SongDocument document, AppSettings settings, ScorePdfExportChoice options)
    {
        var tracks = options.Tracks;
        var views = tracks.Select((track, i) => NewView(document, settings, NotationTrack(document.Project, track), options.Show, drawsHeader: i == 0, options.Size)).ToList();
        double[]? widest = null;
        foreach (var view in views)
        {
            if (view.NaturalBarWidths() is not { } natural) continue;
            if (widest is null) { widest = (double[])natural.Clone(); continue; }
            if (natural.Length > widest.Length) Array.Resize(ref widest, natural.Length);
            for (var bar = 0; bar < natural.Length; bar++) widest[bar] = Math.Max(widest[bar], natural[bar]);
        }
        foreach (var view in views) view.ShareBarWidths(widest);
        var staves = views.Select((view, i) =>
        {
            var (header, systemHeight, _) = view.Probe.PrintRows();
            var name = document.Project.Tracks[tracks[i]].Name;
            return new BandStaff(view.Probe, header, systemHeight, name, ScorePdfExportPresenter.ShortName(name));
        }).ToList();
        var systems = staves.Max(staff => staff.Probe.PrintRows().Systems);
        var groupHeight = staves.Sum(staff => staff.SystemHeight);
        var pageWidth = ScorePdfPagination.BandNameGutter + staves[0].Probe.ContentSize().Width;
        var scale = ScorePdfPagination.BandPointsPerDip(pageWidth, staves[0].Header, groupHeight)
                    ?? throw new InvalidOperationException(ScorePdfExportPresenter.TooManyTracks);
        var normal = ScorePdfPagination.PointsPerDip(pageWidth);
        int? fitted = scale < normal - 1e-9 ? (int)Math.Floor(options.Size * scale / normal) : null;
        var pages = ScorePdfPagination.Paginate(pageWidth, staves[0].Header, groupHeight, systems, scale);
        return new BandScore(staves, systems, staves[0].Header, groupHeight, pageWidth, scale, RasterDensity(options.Size), pages, fitted);
    }

    /// <summary>The band score's pages to draw.</summary>
    internal static IReadOnlyList<PdfPagePlan> BandPages(BandScore band) =>
        band.Pages.Select(page => new PdfPagePlan(band.PageWidth, page.Height, band.PointsPerDip, band.PixelsPerDip,
            band.Staves[0].Probe.Appearance.PaperColor, d => DrawBandPage(d, band, page))).ToList();

    /// <summary>One band page: the header on page 1, then each system group that lies whole on the page.</summary>
    private static void DrawBandPage(IDrawContext d, BandScore band, ScorePdfPage page)
    {
        var first = band.Staves[0].Probe;
        d.Rect(first.Appearance.PaperColor, null, 0, 0, band.PageWidth, page.Height);
        d.PushTranslate(0, -page.Top);
        if (page.Top < band.Header) DrawRow(d, first, 0, band.Header, 0);
        for (var system = 0; system < band.Systems; system++)
        {
            var top = band.Header + system * band.GroupHeight;
            if (top >= page.Top - 0.5 && top + band.GroupHeight <= page.Top + page.Height + 0.5) DrawGroup(d, band, system, top);
        }
        d.Pop();
    }

    /// <summary>System <paramref name="system"/> of every staff stacked from <paramref name="top"/>, each labelled, joined at the left.</summary>
    private static void DrawGroup(IDrawContext d, BandScore band, int system, double top)
    {
        var ink = band.Staves[0].Probe.Appearance.InkColor;
        double? groupTop = null;
        var groupBottom = top;
        var y = top;
        foreach (var staff in band.Staves)
        {
            var probe = staff.Probe;
            var rowTop = staff.Header + system * staff.SystemHeight;
            DrawRow(d, probe, y, staff.SystemHeight, rowTop);
            var (linesTop, linesBottom) = StaffLines(probe, system);
            linesTop += y - rowTop;
            linesBottom += y - rowTop;
            DrawStaffName(d, staff, system == 0 ? staff.Name : staff.ShortName, (linesTop + linesBottom) / 2, ink);
            groupTop ??= linesTop;
            groupBottom = linesBottom;
            y += staff.SystemHeight;
        }
        var left = ScorePdfPagination.BandNameGutter;
        var bracketX = left + band.Staves[0].Probe.PagePadding / 2;
        d.Line(new UiStroke(ink, ScorePdfPagination.BandBracketWidth), bracketX, groupTop ?? top, bracketX, groupBottom);
        var lineX = left + band.Staves[0].Probe.GridLeft;
        d.Line(new UiStroke(ink, ScorePdfPagination.BandSystemLineWidth), lineX, groupTop ?? top, lineX, groupBottom);
    }

    /// <summary>Draws the probe's rows <paramref name="rowTop"/> to <paramref name="rowTop"/> + <paramref name="height"/> at page y <paramref name="y"/>, right of the name column.</summary>
    private static void DrawRow(IDrawContext d, ScoreGeometryProbe probe, double y, double height, double rowTop)
    {
        d.PushClip(ScorePdfPagination.BandNameGutter, y, probe.ContentSize().Width, height);
        d.PushTranslate(ScorePdfPagination.BandNameGutter, y - rowTop);
        // Rows a pixel inside the band: the systems above and below touch its edges and must not be drawn under it.
        probe.DrawPage(d, int.MaxValue, withPlayhead: false, visibleRows: (rowTop + 1, rowTop + height - 1));
        d.Pop();
        d.Pop();
    }

    /// <summary>The top and bottom line of the staves system <paramref name="system"/> of the probe draws (staff, TAB or both), in its own page y.</summary>
    private static (double Top, double Bottom) StaffLines(ScoreGeometryProbe probe, int system)
    {
        var staffTop = probe.StaffTop(system);
        var tabTop = probe.TabTop(system);
        var strings = Math.Max(1, probe.Track?.StringTunings.Count is > 0 and var count ? count : 6);
        var top = probe.Notation == NotationMode.TabOnly ? tabTop : staffTop;
        var bottom = probe.Notation == NotationMode.StaffOnly ? staffTop + 4 * probe.StaffGap : tabTop + (strings - 1) * probe.StringGap;
        return (top, bottom);
    }

    /// <summary>The staff's name right-aligned before the bracket, centred on its lines; the short name when the full one does not fit (cut at the right if even that is too long).</summary>
    private static void DrawStaffName(IDrawContext d, BandStaff staff, string name, double centreY, UiColor ink)
    {
        var pad = ScorePdfPagination.BandNamePad;
        var right = ScorePdfPagination.BandNameGutter + staff.Probe.PagePadding / 2 - pad;
        var text = ScoreText.MakeText(d, name, ScorePdfPagination.NameFontSize, ink, 600);
        if (text.Width > right - pad && name != staff.ShortName) text = ScoreText.MakeText(d, staff.ShortName, ScorePdfPagination.NameFontSize, ink, 600);
        d.PushClip(pad, centreY - text.Height, right - pad, text.Height * 2);
        d.DrawText(text, Math.Max(pad, right - text.Width), centreY - text.Height / 2);
        d.Pop();
    }
}
