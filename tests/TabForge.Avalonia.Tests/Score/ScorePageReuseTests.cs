using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Presets.FullDemoSong;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the score page's kept picture: a render that changes nothing on the page (a scroll inside the drawn rows, a repaint through a base-typed
//   reference, the idle tile drop) draws the kept picture, which equals a fresh record, and every change the page shows records it again.
// Does not own: the drawing (ScoreGeometryProbe), the tiles (PictureTileIdleTests).
// Tests: TabForge.Avalonia.Platform.ScorePreviewView (ScorePreviewView.Page.cs), TabForge.Avalonia.Platform.RetainedPicture.
public class ScorePageReuseTests
{
    private static (ScorePreviewView Score, ScrollViewer Viewer, Window Window) Show()
    {
        var score = new ScorePreviewView();
        var viewer = new ScrollViewer { Content = score, Width = 900, Height = 400 };
        var window = new Window { Content = viewer, Width = 900, Height = 400 };
        window.Show();
        score.Show(new SongDocument(() => null) { Project = FullDemoSongFactory.Create() });
        Frame(window);
        Frame(window);
        return (score, viewer, window);
    }

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        using (window.CaptureRenderedFrame()) { }
    }

    /// <summary>A repaint through a base-typed reference, as a palette publish or the text mode set on load makes it: only the page's key can tell a change.</summary>
    private static void RepaintAsBase(ScorePreviewView score) => ((Visual)score).InvalidateVisual();

    [AvaloniaFact]
    public void AScrollInsideTheDrawnRowsDrawsTheKeptPageWhichEqualsAFreshRecord()
    {
        var (score, viewer, window) = Show();
        var records = score.PageRecordCount;
        var reuses = score.PageReuseCount;

        for (var step = 0; step < 3; step++)
        {
            viewer.Offset = new Vector(viewer.Offset.X, viewer.Offset.Y + 10);
            Frame(window);
        }

        Assert.Equal(records, score.PageRecordCount);
        Assert.Equal(reuses + 3, score.PageReuseCount);   // a scroll alone renders the view again (its bounds moved), and the page is kept
        using var fresh = score.RecordPageAgain();
        using var kept = score.PagePicture!.Serialize();
        using var again = fresh!.Picture.Serialize();
        Assert.Equal(kept.ToArray(), again.ToArray());
        window.Close();
    }

    [AvaloniaFact]
    public void EveryChangeThePageShowsRecordsItOnceAndNothingElseDoes()
    {
        var (score, viewer, window) = Show();
        var probe = score.Probe;
        try
        {
            AssertOneRecord(score, window, "nothing changed", () => RepaintAsBase(score), expected: 0);
            AssertOneRecord(score, window, "an edit", () => { probe.Project!.IsDirty = true; RepaintAsBase(score); });
            AssertOneRecord(score, window, "a cursor move", () => { probe.Cursor = (2, 0, 1); RepaintAsBase(score); });
            AssertOneRecord(score, window, "a selection", () => score.SelectBars(1, 2));
            AssertOneRecord(score, window, "a hover", () => { probe.Selection.HoverMeasure = 1; probe.Selection.HoverCell = 0; RepaintAsBase(score); });
            AssertOneRecord(score, window, "a loop tint", () => { probe.LoopTint = (0, 0, 1, 0); RepaintAsBase(score); });
            AssertOneRecord(score, window, "mirrored bars", () => { probe.MirrorBars = new[] { (3, 3) }; RepaintAsBase(score); });
            AssertOneRecord(score, window, "a look setting", () => { probe.Appearance.SelectionColor = new UiColor(255, 1, 2, 3); RepaintAsBase(score); });
            AssertOneRecord(score, window, "the text mode", () => { RenderOptions.SetTextRenderingMode(score, TextRenderingMode.Antialias); RepaintAsBase(score); });
            AssertOneRecord(score, window, "a palette publish", () =>
            {
                var appearance = new AppearanceSettings { ThemeMode = "Dark" };
                ThemeColours.ApplyPreset(appearance, false);
                appearance.Accent = "#C0102A";
                AvaloniaPalette.Publish(appearance);
                RepaintAsBase(score);
            });
            AssertOneRecord(score, window, "the paper", () => score.LightPaper = !score.LightPaper);
            AssertOneRecord(score, window, "a theme switch",
                () => window.RequestedThemeVariant = score.ActualThemeVariant == ThemeVariant.Light ? ThemeVariant.Dark : ThemeVariant.Light);
            AssertOneRecord(score, window, "a zoom", () => score.SetZoom(score.Zoom * 1.25), atLeast: true);
            AssertOneRecord(score, window, "a scroll past the drawn rows", () => viewer.Offset = new Vector(viewer.Offset.X, viewer.Offset.Y + viewer.Viewport.Height * 2.5),
                atLeast: true);
        }
        finally
        {
            AvaloniaPalette.Publish(new AppearanceSettings());
            window.Close();
        }
    }

    private static void AssertOneRecord(ScorePreviewView score, Window window, string change, Action act, int expected = 1, bool atLeast = false)
    {
        var before = score.PageRecordCount;
        act();
        Frame(window);
        Frame(window);
        var made = score.PageRecordCount - before;
        Assert.True(atLeast ? made >= expected : made == expected, $"{change}: {made} page records");
        var settled = score.PageRecordCount;
        RepaintAsBase(score);
        Frame(window);
        Assert.True(settled == score.PageRecordCount, $"{change}: a repaint after it recorded the page again");
    }

    [AvaloniaFact]
    public void TheIdleTileDropRepaintsWithTheKeptPage()
    {
        var (score, _, window) = Show();
        var records = score.PageRecordCount;
        var reuses = score.PageReuseCount;

        score.PageTiles.Created();   // headless rendering makes no tiles: one counted as held, so the idle tick drops
        score.PageTiles.Idle();
        Frame(window);

        Assert.Equal(records, score.PageRecordCount);
        Assert.Equal(reuses + 1, score.PageReuseCount);
        window.Close();
    }

    [AvaloniaFact]
    public void ADetachedScoreLetsItsPageGo()
    {
        var (score, viewer, window) = Show();
        Assert.NotNull(score.PagePicture);

        viewer.Content = null;
        Frame(window);

        Assert.Null(score.PagePicture);
        window.Close();
    }
}
