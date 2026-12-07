using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Avalonia.Views.Docking;
using TabForge.Docking;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presets;
using TabForge.Services.Tracks;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the arrangement's layout timing: a height change of the pane puts the armed sub-row layer and the Add track strip in place in the same layout
/// pass, and an added track raises the pane's cap before the window fits the pane, so one turn of the UI thread settles both.
/// Does not own: the fit maths (DockSizeRules), the fit controller (MainWindowTrackListFit), the row geometry (TimelineView).
/// Tests: ArrangementLayoutTimingTests (this file).
/// </summary>
public class ArrangementLayoutTimingTests
{
    /// <summary>Pixels the pane may differ from the fit (the splitter rounds to whole pixels).</summary>
    private const double ContentSlack = 2;

    private static SongDocument Song(int tracks, bool armFirst)
    {
        var project = DemoSongFactory.Create();
        while (project.Tracks.Count < tracks) project.Tracks.Add(NewTrackFactory.CreateTrack(project, TrackKind.Audio));
        project.Tracks[0].RecordArm = armFirst;
        return new SongDocument(() => null) { Project = project };
    }

    [AvaloniaFact]
    public void AShrunkPaneKeepsTheAddTrackStripInsideAndTheArmedRowsFollow()
    {
        var song = Song(10, armFirst: true);
        var view = new ArrangementView(song.Project, song);
        var pane = new Border { Height = 300, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Child = view };
        var window = new Window { Width = 1200, Height = 900, Content = pane };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        pane.Height = 240;
        window.UpdateLayout();
        // The armed layer and the row scroll bar follow from LayoutUpdated (the app's layout manager re-runs layout before the frame is drawn),
        // never from inside the pane's layout: writing them there looped the real app's startup. One follow-up pass settles everything;
        // the track meter column, which nothing re-measured, kept the strip out of the pane for good before it listened to the timeline's Height.
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var timeline = view.Timeline;
        var rows = timeline.TrackRowsBottom - timeline.TrackRowsTop;
        var stripTop = view.AddTrackBar.TranslatePoint(new Point(0, 0), pane)!.Value.Y;
        var state = $"strip {stripTop}+{view.AddTrackBar.Bounds.Height} in pane {pane.Bounds.Height}, timeline {timeline.Bounds.Height}, rows {rows}";
        Assert.True(stripTop >= 0 && stripTop + view.AddTrackBar.Bounds.Height <= pane.Bounds.Height + 0.5, state);
        Assert.Equal(rows, view.ArmedRows.Height, 3);
        Assert.Equal(rows, view.ArmedRows.Bounds.Height, 3);
        window.Close();
    }

    [AvaloniaFact]
    public void AnAddedTrackRaisesTheCapAndTheFitInOneTurn()
    {
        var main = new MainWindow(first: Song(5, armFirst: false)) { Width = 2000, Height = 1100 };
        main.Show();
        for (var pass = 0; pass < 3; pass++) { Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
        var arrangement = main.GetVisualDescendants().OfType<ArrangementView>().Single();
        var dock = main.GetVisualDescendants().OfType<DockWorkspaceView>().First();
        var before = arrangement.NaturalHeight;

        var project = arrangement.Document.Project;
        project.Tracks.Add(NewTrackFactory.CreateTrack(project, TrackKind.Audio));
        project.MarkTimelineChanged();
        Dispatcher.UIThread.RunJobs();

        Assert.True(arrangement.NaturalHeight > before);
        Assert.Equal(arrangement.NaturalHeight, arrangement.MaxHeight, 3);
        var collapsed = arrangement.TopBandHeight + TimelineView.RulerHeight + TimelineView.SectionHeight + arrangement.Timeline.BaseRowHeight + 2;
        var fit = DockSizeRules.TrackListHeight(arrangement.NaturalHeight, dock.Bounds.Height, 360, collapsed, 1);
        Assert.True(System.Math.Abs(arrangement.Bounds.Height - fit) <= ContentSlack, $"pane {arrangement.Bounds.Height}, fit {fit}");
        main.Close();
    }
}
