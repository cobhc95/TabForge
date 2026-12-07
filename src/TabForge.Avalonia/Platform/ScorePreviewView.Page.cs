using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TabForge.Models;
using TabForge.Score;

namespace TabForge.Avalonia.Platform;

// Owns: the score page's kept picture: recorded once and drawn again by every render that changes nothing on the page (a scroll or a follow glide
//     step moves the view, and Avalonia re-renders a moved visual), so those frames reuse the picture and its GPU tiles instead of recording again.
// Does not own: the drawing (ScoreGeometryProbe), the picture's lifetime and tiles (RetainedPicture, PictureTileCache).
// Thread: UI thread.
// Tests: ScorePageReuseTests.
public sealed partial class ScorePreviewView
{
    private RetainedPicture.Handle? _page;   // the last recorded page; released on a new record, on detach and while an audio track shows
    private PageKey _pageKey;
    private bool _pageStale = true;

    /// <summary>Repaints the view and records its page again: every repaint asked for through this type may change the page.</summary>
    public new void InvalidateVisual()
    {
        _pageStale = true;
        base.InvalidateVisual();
    }

    /// <summary>How many renders recorded the page, and how many drew the kept one again.</summary>
    internal int PageRecordCount { get; private set; }
    internal int PageReuseCount { get; private set; }

    /// <summary>The page's tile bin and idle drop, so a test can run the idle drop.</summary>
    internal RetiredTextures PageTiles => _retiredTextures;

    /// <summary>The kept page picture, for a test that compares it with a fresh record.</summary>
    internal SkiaSharp.SKPicture? PagePicture => _page?.Picture;

    /// <summary>Records the page as it stands over the kept page's rows, without keeping it (a test compares it with the kept one).</summary>
    internal RetainedPicture.Handle? RecordPageAgain() => RecordPage(RetainedPicture.OptionsOf(this), _drawnRows);

    private void RenderPage(DrawingContext context)
    {
        var options = RetainedPicture.OptionsOf(this);
        var rows = RowsToDraw(out var keptRowsCover);
        if (!RetainedPicture.IsAvailable) { RetainedPicture.DrawDirect(context, new Rect(Bounds.Size), options, page => DrawPageInto(page, rows)); return; }
        var key = PageKeyNow(options);
        if (_pageStale || _page is null || !keptRowsCover || key != _pageKey)
        {
            _pageStale = false;
            DropPage();
            _page = RecordPage(options, rows);
            (_pageKey, _drawnRows) = (key, rows);
            PageRecordCount++;
            // A page redrawn while playing (an edit, a zoom, a theme): its lit systems follow on the next pass, since invalidating inside the render pass throws.
            if (_probe.Play.Active) global::Avalonia.Threading.Dispatcher.UIThread.Post(_litLayer.InvalidateVisual, global::Avalonia.Threading.DispatcherPriority.Render);
        }
        else PageReuseCount++;
        _page?.AddTo(context);
    }

    private RetainedPicture.Handle? RecordPage(RetainedPicture.DrawOptions options, (double Top, double Bottom)? rows) =>
        RetainedPicture.Record(new Rect(Bounds.Size), options, _retiredTextures, page => DrawPageInto(page, rows));

    private void DrawPageInto(DrawingContext page, (double Top, double Bottom)? rows)
    {
        using (page.PushTransform(Matrix.CreateScale(Zoom, Zoom)))
            _probe.DrawPage(_draw.Use(page), AllBars, withPlayhead: false, visibleRows: rows, withLitNotes: false);
    }

    private void DropPage()
    {
        _page?.Dispose();
        _page = null;
    }

    /// <summary>The idle tile drop (RetiredTextures): the kept page lets go of its tiles, and the repaint draws it again, which frees them.</summary>
    private void DropPageTiles()
    {
        _page?.DropTiles();
        base.InvalidateVisual();
    }

    // Everything the page's pixels depend on besides the rows. Calls through this type mark the page stale anyway; the key also catches a repaint
    // through a base-typed reference (a palette publish, the text mode set on load) and any state changed without a repaint of this view.
    private PageKey PageKeyNow(RetainedPicture.DrawOptions options)
    {
        var look = _probe.Appearance;
        var play = _probe.Play;
        // The beat tint and duration glow are drawn into the page at the playing beat; they move every frame, so they key the page only while drawn.
        var playedBeat = (look.HighlightPlayedBeat || look.DurationTint) && look.DurationGlowOpacity > 0 ? (play.Measure, play.Cell, play.Fraction) : default;
        return new PageKey(Bounds.Size, Zoom, options,
            AvaloniaPalette.PublishVersion, ScoreText.Style, look.LookHash(), _probe.Light,
            _probe.Project, _probe.Project?.ContentRevision ?? 0, _probe.Track, _probe.Layout.GetLayout(), _probe.Notation, _probe.HorizontalScroll,
            _probe.DrawsHeader, (_probe.PagePadding, _probe.LabelGutter),
            _probe.Cursor, _probe.SelectionRange(), (_probe.HoverMeasure, _probe.HoverCell), _probe.LoopTint, _probe.MirrorBars, play.Active, playedBeat);
    }

    private readonly record struct PageKey(Size Size, double Zoom,
        RetainedPicture.DrawOptions Options, int Palette, object TextStyle, int Look, bool Light,
        SongProject? Project, int Revision, TrackModel? Track, ScorePageLayout Layout, NotationMode Notation, bool Horizontal, bool Header,
        (double, double) Margins, (int, int, int)? Cursor, (int, int, int, int) Selection, (int, int) Hover, (int, int, int, int)? LoopTint,
        IReadOnlyList<(int First, int Last)>? MirrorBars, bool Playing, (int, int, double) PlayedBeat);
}
