using System;
using System.Linq;
using Avalonia.Media.Imaging;
using TabForge.Documents;
using TabForge.Presenters;
using TabForge.Score;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

// Owns: what the Export PDF window shows for the chosen options: the page count, the systems on page 1 and bars a line, the size a band score
//   is reduced to, the reason it cannot be printed, and page 1 drawn by the export's own page drawing on a small A4 bitmap.
// Does not own: the window and its debounce (ScorePdfExportWindow), the page layout and drawing (ScorePdfExport.cs, ScorePdfExport.Band.cs).
// Tests: TabForge.Avalonia.Tests.ScorePdfExportOutputTests, ScorePdfExportWindowTests.

/// <summary>The window's view of an export: pages in all, systems on page 1, bars a line, the reduced size (null: none), a problem, and page 1.</summary>
public sealed record ScorePdfPreview(int Pages, int SystemsOnFirstPage, double BarsPerLine, int? FittedPercent, string? Problem, Bitmap? FirstPage);

public static partial class ScorePdfExport
{
    /// <summary>
    /// Lays the chosen tracks out as the export would and draws page 1 at <paramref name="pixelsPerPoint"/> (a thumbnail). UI thread; the caller
    /// disposes <see cref="ScorePdfPreview.FirstPage"/>.
    /// </summary>
    public static ScorePdfPreview Preview(SongDocument document, AppSettings settings, ScorePdfExportChoice options, double pixelsPerPoint)
    {
        if (options.Tracks.Count == 0) return new ScorePdfPreview(0, 0, 0, null, null, null);
        try
        {
            if (options.Output == ScorePdfOutput.BandScore && options.Tracks.Count > 1)
            {
                var band = LayOutBand(document, settings, options);
                var systems = (int)Math.Round((band.Pages[0].Height - band.Header) / band.GroupHeight);
                return new ScorePdfPreview(band.Pages.Count, systems, BarsPerLine(band.Staves[0].Probe, band.Systems), band.FittedPercent, null,
                    Thumbnail(BandPages(band)[0], pixelsPerPoint));
            }
            var parts = options.Tracks.Select((_, i) => LayOutPart(document, settings, options, i)).ToList();
            var part = parts[0];
            var named = options.Output == ScorePdfOutput.Parts && options.Tracks.Count > 1 ? document.Project.Tracks[options.Tracks[0]].Name : null;
            return new ScorePdfPreview(parts.Sum(p => p.Pages.Count), (int)Math.Round((part.Pages[0].Height - part.Header) / part.SystemHeight),
                BarsPerLine(part.Probe, part.Systems), null, null, Thumbnail(PartPages(part, named).First(), pixelsPerPoint));
        }
        catch (InvalidOperationException ex)
        {
            return new ScorePdfPreview(0, 0, 0, null, ex.Message, null);
        }
    }

    private static double BarsPerLine(ScoreGeometryProbe probe, int systems) => (double)(probe.Track?.Measures.Count ?? 0) / Math.Max(1, systems);

    /// <summary>The whole A4 sheet, white, with the page drawn where the PDF places it (centred across, the margin from the top).</summary>
    private static Bitmap Thumbnail(PdfPagePlan page, double pixelsPerPoint)
    {
        var width = (int)Math.Ceiling(ScorePdfPagination.PageWidthPoints * pixelsPerPoint);
        var height = (int)Math.Ceiling(ScorePdfPagination.PageHeightPoints * pixelsPerPoint);
        var scale = page.PointsPerDip * pixelsPerPoint;
        var left = (ScorePdfPagination.PageWidthPoints - page.Width * page.PointsPerDip) / 2 * pixelsPerPoint;
        return Render(width, height, d =>
        {
            d.Rect(page.Paper, null, 0, 0, width, height);
            d.PushTranslate(left, ScorePdfPagination.MarginPoints * pixelsPerPoint);
            d.PushScale(scale, scale);
            d.PushClip(0, 0, page.Width, page.Height);
            page.Draw(d);
            d.Pop();
            d.Pop();
            d.Pop();
        });
    }
}
