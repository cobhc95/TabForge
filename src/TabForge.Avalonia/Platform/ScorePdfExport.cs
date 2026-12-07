using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TabForge.Audio.Contracts;
using TabForge.Avalonia.Settings;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Score;
using TabForge.Services.Files;
using TabForge.Services.Project;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

// Owns: writing the score as a PDF (File > Export PDF). A private score view per track takes the song and the Score settings and draws the
//   track on light paper in fixed pages; each A4 page is rasterised on an off-screen RenderTargetBitmap and embedded by ScorePdfWriter.
//   One track (Write), the chosen tracks one after another (WritePartsAsync), one file per track (WriteFilePerTrackAsync) and the band score
//   (ScorePdfExport.Band.cs). The song is not changed: the private views write no notation, zoom or cursor back to it.
// Does not own: the window, the file dialog and the menu row (ScorePdfExportWindow, MainWindowScorePdf), the pagination (Core
//   ScorePdfPagination), the PDF bytes (Core ScorePdfWriter), the score drawing (Core ScoreGeometryProbe), the choices (ScorePdfExportPresenter).
// Tests: TabForge.Avalonia.Tests.ScorePdfExportTests, ScorePdfExportOutputTests.
// Threads: UI thread only (the pages are drawn with Avalonia); the async writers yield to the caller between tracks or pages.
public static partial class ScorePdfExport
{
    /// <summary>Writes the song's score to <paramref name="path"/> and returns its page count. <paramref name="trackIndex"/> is the track the score shows; an audio track (or a bad index) prints the first notation track.</summary>
    public static int Write(SongDocument document, AppSettings settings, int trackIndex, string path, bool attachSong = true)
    {
        var part = LayOutPart(NewView(document, settings, PrintTrackIndex(document.Project, trackIndex), NotationMode.TabAndStaff, drawsHeader: true,
            ScorePdfExportPresenter.DefaultSize).Probe, ScorePdfExportPresenter.DefaultSize);
        var pageCount = 0;
        // Staged beside the destination and moved over it only when complete: a failed draw or write leaves an existing PDF untouched.
        FilePathPolicy.WriteAtomically(path, stream =>
        {
            var writer = new ScorePdfWriter(stream, document.Project.Title);
            foreach (var page in PartPages(part, trackName: null)) AddPage(writer, page);
            if (attachSong && SongAttachment(document.Project) is { } attached) writer.AttachSong(attached.Bytes, attached.Name);
            writer.Finish();
            pageCount = writer.PageCount;
        });
        return pageCount;
    }

    /// <summary>
    /// Writes the chosen tracks one after another to one PDF, each from a new page with the song title and, for more than one track, the
    /// track name in its header. <paramref name="beforeTrack"/> runs before each track (a progress line). One track at size 100 writes what <see cref="Write"/> does.
    /// </summary>
    public static Task<int> WritePartsAsync(SongDocument document, AppSettings settings, ScorePdfExportChoice options, string path,
        Func<int, Task>? beforeTrack = null) =>
        WriteBufferedAsync(document.Project, options.AttachSong, path, async writer =>
        {
            var tracks = options.Tracks;
            for (var i = 0; i < tracks.Count; i++)
            {
                if (beforeTrack is not null) await beforeTrack(i);
                foreach (var page in PartPages(LayOutPart(document, settings, options, i), tracks.Count > 1 ? document.Project.Tracks[tracks[i]].Name : null))
                    AddPage(writer, page);
            }
        });

    /// <summary>Writes each chosen track to its own PDF at the same index of <paramref name="paths"/>; each file is replaced only when complete.</summary>
    public static async Task WriteFilePerTrackAsync(SongDocument document, AppSettings settings, ScorePdfExportChoice options,
        IReadOnlyList<string> paths, Func<int, Task>? beforeTrack = null)
    {
        for (var i = 0; i < options.Tracks.Count; i++)
        {
            if (beforeTrack is not null) await beforeTrack(i);
            await WritePartsAsync(document, settings, options with { Tracks = [options.Tracks[i]] }, paths[i]);
        }
    }

    /// <summary>One page to draw: its size in DIPs, points and raster pixels per DIP, its paper colour, and its drawing.</summary>
    internal sealed record PdfPagePlan(double Width, double Height, double PointsPerDip, double PixelsPerDip, UiColor Paper, Action<IDrawContext> Draw);

    /// <summary>One track laid out for print: its probe, header and system heights, systems, page width, scale, raster density and pages.</summary>
    internal sealed record PartLayout(ScoreGeometryProbe Probe, double Header, double SystemHeight, int Systems, double PageWidth, double PointsPerDip,
        double PixelsPerDip, IReadOnlyList<ScorePdfPage> Pages);

    /// <summary>Chosen track <paramref name="index"/> laid out at the options' Show mode and size.</summary>
    internal static PartLayout LayOutPart(SongDocument document, AppSettings settings, ScorePdfExportChoice options, int index) =>
        LayOutPart(NewView(document, settings, NotationTrack(document.Project, options.Tracks[index]), options.Show, drawsHeader: true, options.Size).Probe, options.Size);

    private static PartLayout LayOutPart(ScoreGeometryProbe probe, int size)
    {
        var (header, systemHeight, systems) = probe.PrintRows();
        var pageWidth = probe.ContentSize().Width;
        return new PartLayout(probe, header, systemHeight, systems, pageWidth, ScorePdfPagination.PointsPerDip(pageWidth), RasterDensity(size),
            ScorePdfPagination.Paginate(pageWidth, header, systemHeight, systems));
    }

    /// <summary>A part's pages: the header and whole systems as Core ScorePdfPagination splits them; a part name goes on its first page.</summary>
    internal static IEnumerable<PdfPagePlan> PartPages(PartLayout part, string? trackName) => part.Pages.Select(page =>
        new PdfPagePlan(part.PageWidth, page.Height, part.PointsPerDip, part.PixelsPerDip, part.Probe.Appearance.PaperColor, d =>
        {
            var probe = part.Probe;
            d.PushTranslate(0, -page.Top);
            probe.DrawPage(d, int.MaxValue, withPlayhead: false, visibleRows: (page.Top, page.Top + page.Height));
            d.Pop();
            if (trackName is not null && page.Top <= 0)
                ScoreText.Draw(d, trackName, probe.GridLeft, ScorePdfPagination.PartNameTop, ScorePdfPagination.NameFontSize, probe.Appearance.InkColor, 600);
        }));

    /// <summary>
    /// A private score view of <paramref name="trackIndex"/> laid out for fixed white pages, with no cursor; the song is only read. A size other
    /// than 100 lays the page out wider or narrower in DIPs, so the same A4 width holds more or fewer bars and everything scales together.
    /// </summary>
    private static ScorePreviewView NewView(SongDocument document, AppSettings settings, int trackIndex, NotationMode show, bool drawsHeader, int size)
    {
        var view = new ScorePreviewView();
        _ = new ScoreSettingsBinding(view, settings);
        view.Editor.ShowDocument(document);
        var probe = view.Probe;
        probe.Light = true;                         // light paper, as the printed page is
        // The printed page is white, and so is every patch the score lays behind a fret number: the user's on-screen paper shade is not printed.
        probe.Appearance.LightPaperColor = TabForge.Platform.Theme.Palette.Get("ScorePrintPaper", light: probe.Light);
        probe.Appearance.CenterSystems = false;     // fixed pages, not the continuous reflow
        probe.HorizontalScroll = false;
        probe.Cursor = null;                        // no cursor on the page
        probe.DrawsHeader = drawsHeader;
        probe.Notation = show;
        if (size != ScorePdfExportPresenter.DefaultSize) probe.PageWidthOverride = ScoreGeometryProbe.PageWidth * ScorePdfExportPresenter.DefaultSize / size;
        probe.ShowTrack(trackIndex);
        return view;
    }

    /// <summary>Raster pixels per DIP at <paramref name="size"/>: the page images keep one density on paper whatever the size.</summary>
    private static double RasterDensity(int size) =>
        size == ScorePdfExportPresenter.DefaultSize ? ScorePdfPagination.PixelsPerDip : ScorePdfPagination.PixelsPerDip * size / ScorePdfExportPresenter.DefaultSize;

    /// <summary>The track to print: <paramref name="trackIndex"/> when it is a notation track, else the song's first notation track.</summary>
    private static int PrintTrackIndex(SongProject project, int trackIndex)
    {
        if (trackIndex >= 0 && trackIndex < project.Tracks.Count && !project.Tracks[trackIndex].IsAudio) return trackIndex;
        var first = project.FirstNotationTrack ?? throw new InvalidOperationException("A PDF score needs a track with notation.");
        return project.Tracks.IndexOf(first);
    }

    /// <summary><paramref name="trackIndex"/>, which must be a notation track of the song.</summary>
    private static int NotationTrack(SongProject project, int trackIndex) =>
        trackIndex >= 0 && trackIndex < project.Tracks.Count && !project.Tracks[trackIndex].IsAudio ? trackIndex
            : throw new InvalidOperationException("Only tracks with notation can be printed.");

    /// <summary>Fills a PDF in memory (yielding as <paramref name="fill"/> does) and then writes it atomically: a failure leaves an existing file untouched.</summary>
    private static async Task<int> WriteBufferedAsync(SongProject song, bool attachSong, string path, Func<ScorePdfWriter, Task> fill)
    {
        using var buffer = new MemoryStream();
        var writer = new ScorePdfWriter(buffer, song.Title);
        // Taken before the pages yield to the UI: an edit made while they are drawn never reaches the attached song.
        var attachment = attachSong ? SongAttachment(song) : null;
        await fill(writer);
        if (attachment is { } attached) writer.AttachSong(attached.Bytes, attached.Name);
        writer.Finish();
        FilePathPolicy.WriteAtomically(path, buffer.WriteTo);
        return writer.PageCount;
    }

    /// <summary>
    /// The song's music to attach as a .tforge file (a stripped copy, <see cref="SharedSong"/>: no plug-ins, audio or file paths; the open song is
    /// not changed), so File > Import > PDF brings back its notes, tracks, names and sounds (the pages are pictures; plug-ins, audio clips, mixer
    /// and paths stay out). A song over the project size limit is left out: the PDF itself still matters more than the attachment (null).
    /// </summary>
    private static (byte[] Bytes, string Name)? SongAttachment(SongProject song)
    {
        try { return (ProjectService.PersistBytes(SharedSong.Copy(song)), SafeFileNames.SafeFileName(song.Title, "Song") + ".tforge"); }
        catch (InvalidDataException ex)
        {
            TabForge.Services.Log.Trace.Error(TabForge.Services.Log.Trace.Ui, "PDF export: song attachment left out: " + ex.Message);
            return null;
        }
    }

    /// <summary>Draws one page (clipped to it) and adds it to the PDF.</summary>
    private static void AddPage(ScorePdfWriter writer, PdfPagePlan page)
    {
        var rgb = PageRgb(page, out var widthPixels, out var heightPixels);
        writer.AddPage(widthPixels, heightPixels, page.Width * page.PointsPerDip, page.Height * page.PointsPerDip, rgb);
    }

    /// <summary>The page image as the PDF embeds it: RGB rows over white, <paramref name="widthPixels"/> by <paramref name="heightPixels"/>.</summary>
    internal static byte[] PageRgb(PdfPagePlan page, out int widthPixels, out int heightPixels)
    {
        widthPixels = (int)Math.Ceiling(page.Width * page.PixelsPerDip);
        heightPixels = (int)Math.Ceiling(page.Height * page.PixelsPerDip);
        using var canvas = Render(widthPixels, heightPixels, d =>
        {
            d.PushScale(page.PixelsPerDip, page.PixelsPerDip);
            d.PushClip(0, 0, page.Width, page.Height);
            page.Draw(d);
            d.Pop();
            d.Pop();
        });
        using var readback = new WriteableBitmap(canvas.PixelSize, canvas.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var locked = readback.Lock();
        canvas.CopyPixels(locked);
        return BgraToRgb(locked, widthPixels, heightPixels);
    }

    /// <summary>An off-screen bitmap <paramref name="widthPixels"/> by <paramref name="heightPixels"/> with <paramref name="draw"/> drawn on it.</summary>
    private static RenderTargetBitmap Render(int widthPixels, int heightPixels, Action<IDrawContext> draw)
    {
        var canvas = new RenderTargetBitmap(new PixelSize(widthPixels, heightPixels), new Vector(ScorePdfPagination.DipsPerInch, ScorePdfPagination.DipsPerInch));
        using var context = canvas.CreateDrawingContext();
        draw(new AvaloniaDrawContext().Use(context));
        return canvas;
    }

    /// <summary>The pixels as RGB rows, top to bottom. The pixels are premultiplied, so each channel plus the uncovered share is its value over white.</summary>
    private static byte[] BgraToRgb(ILockedFramebuffer locked, int width, int height)
    {
        var row = new byte[width * 4];
        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(locked.Address + y * locked.RowBytes, row, 0, row.Length);
            for (var x = 0; x < width; x++)
            {
                var uncovered = 255 - row[x * 4 + 3];
                var target = (y * width + x) * 3;
                rgb[target] = (byte)(row[x * 4 + 2] + uncovered);
                rgb[target + 1] = (byte)(row[x * 4 + 1] + uncovered);
                rgb[target + 2] = (byte)(row[x * 4] + uncovered);
            }
        }
        return rgb;
    }
}
