using System.IO;
using System.Linq;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Export PDF window's rules (ScorePdfExportPresenter): defaults, All / None / Only selected track, audio rows, the output default,
//   the example file names, the summary, the empty-choice message, per-track file names, short names, the size range and presets, and memory.
// Does not own: the window (ScorePdfExportWindowTests) or the drawing (ScorePdfExportOutputTests).
// Tests: ScorePdfExportPresenterTests (this file).
public class ScorePdfExportPresenterTests
{
    private static SongProject Song()
    {
        var song = new SongProject { Title = "Song" };
        song.Tracks.Add(new TrackModel { Name = "Lead guitar" });
        song.Tracks.Add(new TrackModel { Name = "Backing", Kind = TrackKind.Audio });
        song.Tracks.Add(new TrackModel { Name = "Bass", Kind = TrackKind.Bass });
        song.Tracks.Add(new TrackModel { Name = "Drums", Kind = TrackKind.Drums });
        return song;
    }

    private static ScorePdfExportPresenter Presenter(int selected = 2, ScorePdfExportSettings? remembered = null) =>
        new(Song(), selected, NotationMode.TabOnly, remembered ?? new ScorePdfExportSettings());

    [Fact]
    public void EveryNotationTrackIsCheckedAndAudioTracksAreListedButNotChoosable()
    {
        var presenter = Presenter();

        Assert.Equal(new[] { "Lead guitar", "Backing", "Bass", "Drums" }, presenter.Rows.Select(row => row.Name));
        Assert.False(presenter.Rows[1].Enabled);
        Assert.Equal(new[] { 0, 2, 3 }, presenter.CheckedTracks);
        presenter.SetChecked(1, true);
        Assert.False(presenter.IsChecked(1));
        Assert.Equal(NotationMode.TabOnly, presenter.Show);
        Assert.Equal(ScorePdfExportPresenter.DefaultSize, presenter.Size);
    }

    [Fact]
    public void AllNoneAndOnlySelectedTrackCheckTheirRows()
    {
        var presenter = Presenter(selected: 2);

        presenter.CheckNone();
        Assert.Empty(presenter.CheckedTracks);
        Assert.Equal(ScorePdfExportPresenter.NothingChosen, presenter.Problem);
        Assert.Equal("No tracks", presenter.Summary());
        presenter.CheckOnlySelected();
        Assert.Equal(new[] { 2 }, presenter.CheckedTracks);
        presenter.CheckAll();
        Assert.Equal(new[] { 0, 2, 3 }, presenter.CheckedTracks);
        Assert.Null(presenter.Problem);

        var onAudio = Presenter(selected: 1);
        onAudio.CheckOnlySelected();
        Assert.Equal(new[] { 0 }, onAudio.CheckedTracks);
    }

    [Fact]
    public void TheOutputDefaultFollowsTheCountUntilOneIsPicked()
    {
        var presenter = Presenter();
        Assert.Equal(ScorePdfOutput.BandScore, presenter.Output);
        presenter.CheckOnlySelected();
        Assert.Equal(ScorePdfOutput.Parts, presenter.Output);
        presenter.CheckAll();
        Assert.Equal(ScorePdfOutput.BandScore, presenter.Output);

        presenter.ChooseOutput(ScorePdfOutput.FilePerTrack);
        presenter.CheckOnlySelected();
        Assert.Equal(ScorePdfOutput.FilePerTrack, presenter.Output);
    }

    [Fact]
    public void TheSummaryAndTheExampleNameTheRealSongAndTracks()
    {
        var presenter = Presenter();

        Assert.Equal("3 tracks, 1 file", presenter.Summary());
        Assert.Equal("3 tracks, 1 file, about 14 pages", presenter.Summary(14));
        Assert.Equal("Song - Lead guitar.pdf, Song - Bass.pdf …", presenter.OutputDetail(ScorePdfOutput.FilePerTrack));
        presenter.ChooseOutput(ScorePdfOutput.FilePerTrack);
        Assert.Equal("3 tracks, 3 files", presenter.Summary());
        presenter.SetChecked(0, false);
        presenter.SetChecked(3, false);
        Assert.Equal("Song - Bass.pdf", presenter.OutputDetail(ScorePdfOutput.FilePerTrack));
        Assert.Equal("1 track, 1 file, about 1 page", presenter.Summary(1));
        Assert.Equal("All chosen tracks stacked on each page", presenter.OutputDetail(ScorePdfOutput.BandScore));
        Assert.Equal("Each track starts on a new page", presenter.OutputDetail(ScorePdfOutput.Parts));
    }

    [Fact]
    public void PerTrackFileNamesAreSafeAndRepeatedNamesAreNumbered()
    {
        var names = ScorePdfExportPresenter.FileNames("Song", new[] { "Guitar", "guitar", "Bass/Low", "Guitar" });

        Assert.Equal(new[] { "Song - Guitar.pdf", "Song - guitar 2.pdf", "Song - Bass_Low.pdf", "Song - Guitar 3.pdf" }, names);
        var paths = ScorePdfExportPresenter.FilePaths(Path.Combine("C:", "Out", "Mine.pdf"), new[] { "Bass" });
        Assert.Equal(Path.Combine("C:", "Out", "Mine - Bass.pdf"), paths[0]);
    }

    [Fact]
    public void ShortNamesKeepShortNamesAndAbbreviateLongOnes()
    {
        Assert.Equal("Bass", ScorePdfExportPresenter.ShortName("Bass"));
        Assert.Equal("LG", ScorePdfExportPresenter.ShortName("Lead guitar"));
        Assert.Equal("Synt.", ScorePdfExportPresenter.ShortName("Synthesizer"));
    }

    [Fact]
    public void TheSizeIsClampedToItsStepsAndThePresetsAreCompactNormalLarge()
    {
        var presenter = Presenter();

        presenter.Size = 20;
        Assert.Equal(ScorePdfExportPresenter.MinSize, presenter.Size);
        presenter.Size = 500;
        Assert.Equal(ScorePdfExportPresenter.MaxSize, presenter.Size);
        presenter.Size = 83;
        Assert.Equal(85, presenter.Size);
        Assert.Equal(new[] { ("Compact", 75), ("Normal", 100), ("Large", 130) }, ScorePdfExportPresenter.SizePresets.Select(p => (p.Name, p.Size)));
        Assert.Equal("85%", ScorePdfExportPresenter.SizeText(presenter.Size));
        Assert.Equal("8 systems a page, about 4 bars a line", ScorePdfExportPresenter.LayoutLine(8, 3.8));
        Assert.Equal("Reduced to 85 % to fit the tracks on a page", ScorePdfExportPresenter.Fitted(85));
        Assert.Equal(85, presenter.Choice().Size);
    }

    [Fact]
    public void TheChoicesAreRememberedAndReadBack()
    {
        var memory = new ScorePdfExportSettings();
        var presenter = Presenter(remembered: memory);
        presenter.ChooseOutput(ScorePdfOutput.Parts);
        presenter.Show = NotationMode.StaffOnly;
        presenter.Size = 130;
        presenter.Remember(memory);

        var again = Presenter(remembered: memory);
        Assert.Equal(ScorePdfOutput.Parts, again.Output);
        Assert.Equal(NotationMode.StaffOnly, again.Show);
        Assert.Equal(130, again.Size);
    }
}
