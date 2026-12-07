using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Presets.FullDemoSong;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the test that a left click on the score stays a click when the score scrolls under a pointer that does not move (a page turn while
/// playing): it selects no range of bars; and that a real drag of the hand still selects several bars.
/// Does not own: the editor's selection rules (ScorePreviewEditorTests) or the right-button drag (ScoreRightDragSelectTests).
/// Tests: ScorePreviewInput.Press, Move, Release.
/// </summary>
public sealed class ScoreClickWhileScrollingTests
{
    private static (Window Window, ScorePreviewView Score, ScrollViewer Viewer) Open()
    {
        var score = new ScorePreviewView();
        score.Show(new SongDocument(() => null) { Project = FullDemoSongFactory.Create() });
        var viewer = new ScrollViewer { Content = score, VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var window = new Window { Width = 1300, Height = 500, Content = viewer };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, score, viewer);
    }

    private static bool SelectsSeveralBars(ScorePreviewView score) =>
        score.Editor.HasSelection && score.Editor.SelectionRange() is var range && range.m2 != range.m1;

    [AvaloniaFact]
    public void TheScoreScrollingUnderAStillPointerKeepsAClickAClick()
    {
        var (window, score, viewer) = Open();
        Assert.True(viewer.Extent.Height > viewer.Viewport.Height + 300, "the demo score scrolls");
        var at = new Point(400, 420);   // near the bottom of the view, where a page turn happens
        window.MouseDown(at, MouseButton.Left);
        viewer.Offset = new Vector(0, viewer.Offset.Y + 300);   // the follow turns the page while the button is held
        Dispatcher.UIThread.RunJobs();
        window.MouseMove(at, RawInputModifiers.LeftMouseButton);   // the pointer itself did not move
        window.MouseUp(at, MouseButton.Left);
        Assert.False(SelectsSeveralBars(score));
        window.Close();
    }

    [AvaloniaFact]
    public void AHandDragAcrossBarsStillSelectsThem()
    {
        var (window, score, _) = Open();
        var from = new Point(200, 120);
        var to = new Point(1100, 120);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point(600, 120), RawInputModifiers.LeftMouseButton);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left);
        Assert.True(SelectsSeveralBars(score));
        window.Close();
    }
}
