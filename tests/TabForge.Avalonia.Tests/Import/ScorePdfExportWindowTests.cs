using System.Linq;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Export PDF window: its track rows, the live summary, the empty-choice message that keeps it open, and page 1 redrawn after a size change.
// Does not own: the rules (ScorePdfExportPresenterTests) or the export (ScorePdfExportOutputTests).
// Tests: ScorePdfExportWindowTests (this file).
public class ScorePdfExportWindowTests
{
    private static SongProject ThreeTracks()
    {
        var song = SongDocument.BlankProject();
        song.Title = "Song";
        var first = song.Tracks[0];
        foreach (var name in new[] { "Bass", "Keys" })
            song.Tracks.Add(new TrackModel { Name = name, StringTunings = first.StringTunings.ToList(), Measures = first.Measures.Select(m => m.Clone()).ToList() });
        return song;
    }

    [AvaloniaFact]
    public void ThreeTracksShowCheckedAndTogglingUpdatesTheSummary()
    {
        var window = new ScorePdfExportWindow(new ScorePdfExportPresenter(ThreeTracks(), 0, NotationMode.TabAndStaff, new ScorePdfExportSettings()));
        window.Show();

        Assert.Equal(3, window.TrackBoxes.Count);
        Assert.All(window.TrackBoxes, box => Assert.True(box.IsChecked));
        Assert.Equal("3 tracks, 1 file", window.Summary.Text);
        window.TrackBoxes[1].IsChecked = false;
        Assert.Equal("2 tracks, 1 file", window.Summary.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void ExportWithNothingCheckedShowsTheMessageAndStaysOpen()
    {
        var window = new ScorePdfExportWindow(new ScorePdfExportPresenter(ThreeTracks(), 0, NotationMode.TabAndStaff, new ScorePdfExportSettings()));
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        foreach (var box in window.TrackBoxes) box.IsChecked = false;

        window.Export();

        Assert.False(closed);
        Assert.True(window.Message.IsVisible);
        Assert.Equal(ScorePdfExportPresenter.NothingChosen, window.Message.Text);
        window.TrackBoxes[0].IsChecked = true;
        Assert.False(window.Message.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void PageOneIsDrawnAgainAfterASizeChange()
    {
        var song = ThreeTracks();
        var document = new SongDocument(() => null) { Project = song, IsNew = true };
        var presenter = new ScorePdfExportPresenter(song, 0, NotationMode.TabAndStaff, new ScorePdfExportSettings());
        var asked = 0;
        var window = new ScorePdfExportWindow(presenter, options => { asked++; return ScorePdfExport.Preview(document, new AppSettings(), options, 0.3); });
        window.Show();
        window.RedrawPreview();
        var first = window.PreviewImage;
        Assert.NotNull(first);
        Assert.Contains("page", window.Summary.Text);

        window.SizeSlider.Value = 75;
        window.RedrawPreview();

        Assert.Equal(75, presenter.Size);
        Assert.True(asked >= 2);
        Assert.NotNull(window.PreviewImage);
        Assert.NotSame(first, window.PreviewImage);
        window.Close();
    }
}
