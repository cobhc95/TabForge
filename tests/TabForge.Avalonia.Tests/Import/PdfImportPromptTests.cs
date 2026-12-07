using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presenters;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Import PDF prompt's rules (defaults, numbering across files, replacing open-song tracks, the Import count, notation-only staves off),
//   the merge of the chosen tracks (a new song, the open song as one undo step, bar padding and the notice), the facts line the worker sends, and
//   the window built from the presenter.
// Does not own: reading PDFs (PdfImportTests, PdfRasterImportTests).
// Tests: this file.
public sealed class PdfImportPromptTests
{
    internal static TrackModel Track(string name, TrackKind kind, int bars, int[]? tuning = null, int program = 29)
    {
        var track = new TrackModel
        {
            Name = name, Kind = kind, MidiProgram = program, MidiChannel = kind == TrackKind.Drums ? 9 : 0,
            StringTunings = (tuning ?? (kind == TrackKind.Bass ? new[] { 43, 38, 33, 28 } : new[] { 64, 59, 55, 50, 45, 40 })).ToList(),
            Measures = Enumerable.Range(1, bars).Select(i => new MeasureModel { Number = i }).ToList(),
        };
        track.Measures[0].Cells[0].Notes.Add(new TabNote { StringIndex = 0, Fret = 3, MidiValue = track.StringTunings[0] + 3 });
        return track;
    }

    internal static PdfImportSource Source(string path, PdfReadKind kind, int bars, int tempo, params TrackModel[] tracks) =>
        new(path, new SongProject { Title = System.IO.Path.GetFileNameWithoutExtension(path), Tempo = tempo, Tracks = tracks.ToList() },
            new PdfImportFacts(kind, 3, kind == PdfReadKind.Pictures ? 2 : 0, 0), $"PDF import: {tracks.Length} tracks, {bars} bars; nothing needs review.");

    /// <summary>A picture-read band score (guitar in Drop C, bass, drums) and a TabForge PDF with its song inside (one guitar).</summary>
    internal static List<PdfImportSource> TwoFiles() => new()
    {
        Source(@"C:\pdfs\band.pdf", PdfReadKind.Pictures, 4, 140,
            Track("Track 1", TrackKind.Guitar, 4, new[] { 62, 57, 53, 48, 43, 36 }), Track("Track 2", TrackKind.Bass, 4), Track("Track 3", TrackKind.Drums, 4)),
        Source(@"C:\pdfs\lead.pdf", PdfReadKind.AttachedSong, 6, 90, Track("Lead", TrackKind.Guitar, 6, program: 30)),
    };

    [Fact]
    public void RowsStartCheckedWithTheirOwnSoundAndTheirStringsTuningAndBars()
    {
        var presenter = new PdfImportPromptPresenter(TwoFiles());
        Assert.Equal("2 PDFs read · 4 tracks found · choose where each one goes", presenter.Subtitle);
        Assert.All(presenter.Rows, r => Assert.True(r.Checked));
        string Sound(int row) => PdfImportPromptPresenter.Instruments[presenter.Rows[row].Instrument].Label;
        Assert.Equal("Clean guitar", Sound(0));            // read from pictures: nothing says what it sounds like
        Assert.Equal("Bass (finger)", Sound(1));
        Assert.Equal(PdfImportPromptPresenter.DrumsLabel, Sound(2));
        Assert.Equal("Distortion guitar", Sound(3));       // the song inside keeps its own
        Assert.Equal("6 strings · Drop C · 4 bars", presenter.Rows[0].Detail);
        Assert.StartsWith("4 strings · ", presenter.Rows[1].Detail);
        Assert.EndsWith(" · 4 bars", presenter.Rows[1].Detail);
        Assert.Equal("drum kit · 4 bars", presenter.Rows[2].Detail);
        Assert.EndsWith(" · 6 bars · exact", presenter.Rows[3].Detail);
        Assert.Equal(new[] { ("3 pages", false), (PdfImportPromptPresenter.PicturesChip, false), ("2 bars to check", true) },
            PdfImportPromptPresenter.Chips(presenter.Sources[0]));
        Assert.Contains((PdfImportPromptPresenter.AttachedChip, false), PdfImportPromptPresenter.Chips(presenter.Sources[1]));
        Assert.Equal("Import 4 tracks", presenter.ImportText);
        Assert.False(presenter.IsAllowed(presenter.Rows[0], presenter.Rows[2].Instrument));   // no drum kit for a guitar
        Assert.False(presenter.IsAllowed(presenter.Rows[2], presenter.Rows[0].Instrument));   // no guitar for the drums
        Assert.False(presenter.IsAllowed(presenter.Rows[0], 0));                              // a heading
    }

    [Fact]
    public void ANotationOnlyStaffIsOffAndLandsNowhere()
    {
        var source = Source(@"C:\pdfs\vocal.pdf", PdfReadKind.Vector, 4, 120, Track("Track 1", TrackKind.Guitar, 4)) with
        {
            Facts = new PdfImportFacts(PdfReadKind.Vector, 1, 0, 1),
        };
        var presenter = new PdfImportPromptPresenter(new[] { source });
        var staff = Assert.Single(presenter.Rows, r => r.NotationOnly);
        Assert.False(staff.Checked);
        Assert.Equal(PdfImportPromptPresenter.NotationDetail, staff.Detail);
        presenter.SetChecked(staff, true);
        Assert.False(staff.Checked);
        Assert.Empty(presenter.LandingOptions(staff));
        Assert.Equal("Import 1 track", presenter.ImportText);
        Assert.Equal("1 PDF read · 1 track found · choose where each one goes", presenter.Subtitle);
    }

    [Fact]
    public void NewTracksAreNumberedAcrossTheFilesAndMoveWhenAPlaceIsChosen()
    {
        var presenter = new PdfImportPromptPresenter(TwoFiles());
        Assert.Equal(new[] { "Track 1 (new)", "Track 2 (new)", "Track 3 (new)", "Track 4 (new)" }, presenter.LandingOptions(presenter.Rows[3]).Select(o => o.Text));
        Assert.Equal(new PdfImportLanding(true, 3), presenter.Landing(presenter.Rows[3]));
        presenter.SetLanding(presenter.Rows[3], new PdfImportLanding(true, 0));   // the lead first
        Assert.Equal(new[] { "Lead", "Track 1", "Track 2", "Track 3" }, presenter.Plan().Picks.Select(p => p.Name));
        presenter.SetChecked(presenter.Rows[1], false);
        Assert.Equal("Import 3 tracks", presenter.ImportText);
        Assert.Null(presenter.Landing(presenter.Rows[1]));
        Assert.Equal(3, presenter.LandingOptions(presenter.Rows[0]).Count);
        presenter.SetChecked(presenter.Rows[1], true);   // back in its file order, after the guitar
        Assert.Equal(new[] { "Lead", "Track 1", "Track 2", "Track 3" }, presenter.Plan().Picks.Select(p => p.Name));
    }

    [Fact]
    public void IntoTheOpenSongATrackCanReplaceOneAndOnlyOneRowReplacesEachTrack()
    {
        var presenter = new PdfImportPromptPresenter(TwoFiles(), "My song", new[] { "Rhythm", "Bass" });
        Assert.True(presenter.CanImportIntoOpenSong);
        Assert.False(presenter.IntoOpenSong);
        presenter.SetInto(true);
        var options = presenter.LandingOptions(presenter.Rows[0]).Select(o => o.Text).ToList();
        Assert.Equal(new[] { "Track 3 (new)", "Track 4 (new)", "Track 5 (new)", "Track 6 (new)", "Replace: Rhythm", "Replace: Bass" }, options);
        presenter.SetLanding(presenter.Rows[1], new PdfImportLanding(false, 1));
        Assert.Equal(new PdfImportLanding(false, 1), presenter.Landing(presenter.Rows[1]));
        presenter.SetLanding(presenter.Rows[3], new PdfImportLanding(false, 1));   // the bass's place taken: the bass row lands new again
        Assert.Equal(new PdfImportLanding(false, 1), presenter.Landing(presenter.Rows[3]));
        Assert.True(presenter.Landing(presenter.Rows[1])!.Value.New);
        var plan = presenter.Plan();
        Assert.Equal(new[] { true, true, true, false }, plan.Picks.Select(p => p.Landing.New));
        presenter.SetInto(false);
        Assert.All(presenter.Rows, r => Assert.Null(r.Replaces));
        Assert.Equal("Import 4 tracks", presenter.ImportText);
        Assert.False(new PdfImportPromptPresenter(TwoFiles()).CanImportIntoOpenSong);
    }

    [Fact]
    public void ANewSongHoldsTheChosenTracksInOrderFilledToTheLongest()
    {
        var presenter = new PdfImportPromptPresenter(TwoFiles());
        presenter.SetChecked(presenter.Rows[2], false);
        presenter.SetInstrument(presenter.Rows[0], PdfImportPromptPresenter.Instruments.ToList().FindIndex(i => i.Label == "Steel acoustic"));
        presenter.Rows[0].Name = "Rhythm";
        var notes = new List<string>();
        var plan = presenter.Plan();
        var song = PdfImportMerge.NewSong(plan, notes);
        Assert.Equal(new[] { "Rhythm", "Track 2", "Lead" }, song.Tracks.Select(t => t.Name));
        Assert.Equal(140, song.Tempo);                                 // from the first file
        Assert.All(song.Tracks, t => Assert.Equal(6, t.Measures.Count));
        Assert.Equal(25, song.Tracks[0].MidiProgram);
        Assert.Equal(3, song.Tracks.Select(t => t.MidiChannel).Distinct().Count());
        Assert.Contains(notes, n => n.Contains("band.pdf: 4", System.StringComparison.Ordinal) && n.Contains("lead.pdf: 6", System.StringComparison.Ordinal));
        var notice = PdfImportMerge.Notice(plan, notes)!;
        Assert.StartsWith("band.pdf: PDF import:", notice);
        Assert.Contains("lead.pdf: PDF import:", notice);
    }

    [Fact]
    public void AFileWithEveryRowUncheckedIsNotInTheImportNotice()
    {
        var presenter = new PdfImportPromptPresenter(TwoFiles());
        presenter.SetChecked(presenter.Rows[3], false);   // lead.pdf's only track
        var notice = PdfImportMerge.Notice(presenter.Plan(), new List<string>())!;
        Assert.StartsWith("band.pdf: PDF import:", notice);
        Assert.DoesNotContain("lead.pdf", notice);
    }

    [AvaloniaFact]
    public void IntoTheOpenSongIsOneUndoStepFittedToTheSongsBars()
    {
        var open = new SongProject { Title = "Open", Tracks = new List<TrackModel> { Track("Rhythm", TrackKind.Guitar, 5), Track("Bass", TrackKind.Bass, 5) } };
        open.Tracks[0].Measures[2].TimeSigNum = 3;
        open.Tracks[0].Measures[2].TimeSigDenom = 4;
        var document = new SongDocument(() => null) { Project = open };
        var presenter = new PdfImportPromptPresenter(TwoFiles(), "Open", open.Tracks.Select(t => t.Name).ToList());
        presenter.SetInto(true);
        presenter.SetLanding(presenter.Rows[1], new PdfImportLanding(false, 1));   // the read bass replaces the song's
        presenter.SetChecked(presenter.Rows[2], false);
        var notes = new List<string>();
        Assert.True(PdfImportMerge.IntoSong(document, presenter.Plan(), notes));
        Assert.Equal(new[] { "Rhythm", "Track 2", "Track 1", "Lead" }, document.Project.Tracks.Select(t => t.Name));
        Assert.All(document.Project.Tracks, t => Assert.Equal(5, t.Measures.Count));
        Assert.Equal(3, document.Project.Tracks[2].Measures[2].TimeSigNum);   // the song's bar settings
        Assert.Contains(notes, n => n.Contains("filled with empty bars", System.StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Contains("cut to 5 bars", System.StringComparison.Ordinal));

        Assert.NotNull(DocumentEdits.Undo(document));
        Assert.False(document.Undo.CanUndo);
        Assert.Equal(new[] { "Rhythm", "Bass" }, document.Project.Tracks.Select(t => t.Name));
    }

    /// <summary>A notation-only picture gives tracks like any other, checked, their line saying TabForge chose the frets; the facts line
    /// carries which tracks those are.</summary>
    [Fact]
    public void ATrackReadFromNotationIsCheckedAndSaysTabForgeChoseItsFrets()
    {
        var source = new PdfImportSource(@"C:\pdfs\melody.png", new SongProject { Title = "melody", Tracks = { Track("Guitar", TrackKind.Guitar, 8) } },
            new PdfImportFacts(PdfReadKind.Pictures, 1, 0, 0) { FromNotation = new[] { 0 } }, null);
        var row = Assert.Single(new PdfImportPromptPresenter(new[] { source }).Rows);
        Assert.True(row.Checked);
        Assert.False(row.NotationOnly);
        Assert.Equal(PdfImportPromptPresenter.FromNotationDetail, row.Detail);
        Assert.Equal("notation · frets chosen by TabForge", row.Detail);
        var notices = new List<string> { source.Facts!.ToNotice() };
        Assert.Equal(source.Facts, PdfImportFacts.Take(notices));
    }

    [Fact]
    public void TheFactsLineTravelsWithTheNoticesAndIsTakenBackOut()
    {
        var notices = new List<string> { "PDF import: 1 track", new PdfImportFacts(PdfReadKind.Pictures, 12, 7, 2).ToNotice() };
        Assert.Equal(new PdfImportFacts(PdfReadKind.Pictures, 12, 7, 2), PdfImportFacts.Take(notices));
        Assert.Equal(new[] { "PDF import: 1 track" }, notices);
        Assert.Null(PdfImportFacts.Take(notices));
    }

    [AvaloniaFact]
    public void TheWindowShowsARowPerTrackAndImportsTheCheckedOnes()
    {
        var presenter = new PdfImportPromptPresenter(TwoFiles());
        var window = new PdfImportPromptWindow(presenter);
        Assert.Equal(4, window.RowControls.Count);
        Assert.Equal("Import 4 tracks", window.ImportButton.Content);
        Assert.False(window.OpenSongRadio.IsEnabled);
        window.RowControls[2].Box.IsChecked = false;
        Assert.Equal("Import 3 tracks", window.ImportButton.Content);
        Assert.Equal(PdfImportPromptPresenter.SkippedText, (window.RowControls[2].Lands.SelectedItem as ComboBoxItem)?.Content);
        Assert.Equal("Track 3 (new)", (window.RowControls[3].Lands.SelectedItem as ComboBoxItem)?.Content);
        window.Show();
        window.Import();
        Assert.Equal(3, window.Plan!.Picks.Count);
    }

    // The top bar's Cancel is behind the modal prompt: while Add PDFs… reads, Import is off (the files being read would be left out) and the prompt's
    // own Cancel stops that read and keeps the window open.
    [AvaloniaFact]
    public void WhileAddPdfsReadsImportIsOffAndCancelStopsTheRead()
    {
        var reading = new System.Threading.Tasks.TaskCompletionSource<IReadOnlyList<PdfImportSource>>();
        var stopped = false;
        var window = new PdfImportPromptWindow(new PdfImportPromptPresenter(TwoFiles()), token =>
        {
            token.Register(() => { stopped = true; reading.TrySetResult(new List<PdfImportSource>()); });
            return reading.Task;
        });
        window.Show();
        var adding = window.AddFiles();
        Assert.False(window.ImportButton.IsEnabled);
        window.Import();
        Assert.Null(window.Plan);
        var cancel = window.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, PdfImportPromptPresenter.CancelText));
        cancel.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(stopped, "Cancel stops the read");
        Assert.True(adding.IsCompleted);
        Assert.True(window.IsVisible, "the prompt stays open");
        Assert.True(window.ImportButton.IsEnabled);
        window.Import();
        Assert.Equal(4, window.Plan!.Picks.Count);
    }
}
