using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Services.Import;
using TabForge.Services.Midi;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the owner's Import PDF decisions of 2026-12-07: a PDF's TabForge song is used and said so, with "Read the printed pages instead"
//   (item 2); a replacing track takes over the replaced track's id and the song's bar marks (item 4); a new song's title, tempo and master
//   bars come from the file of the track placed first (item 5); notation is fingered with the MIDI import settings and every note sounds its
//   pitch where a fret can (item 7).
// Does not own: the prompt's other rules (PdfImportPromptTests) or reading notation (PdfNotationOnlyImportTests).
// Tests: this file.
public sealed class PdfImportDecisionTests
{
    /// <summary>A TabForge PDF export imports the song it carries; asked for its printed pages (the worker flag), it reads the pages instead.</summary>
    [AvaloniaFact]
    public async Task APdfsSongInsideIsUsedUnlessThePrintedPagesAreAsked()
    {
        var song = PdfNotationOnlyImportTests.Short(4);
        song.Markers.Clear();   // the demo's sections lie past the four bars kept, and the song inside must be a valid one
        var path = Path.Combine(Path.GetTempPath(), $"tf-pdfdec-{Guid.NewGuid():N}.pdf");
        try
        {
            await ScorePdfExport.WritePartsAsync(new SongDocument(() => null) { Project = song, IsNew = true }, new AppSettings(),
                new ScorePdfExportChoice(new[] { 0 }, ScorePdfOutput.Parts, NotationMode.TabAndStaff), path);
            var attached = new ImportContext { Pictures = new SkiaPictureDecoder() };
            PdfScoreImport.Read(File.ReadAllBytes(path), path, attached);
            Assert.Equal(PdfReadKind.AttachedSong, attached.PdfFacts?.Kind);
            var pages = new ImportContext { Pictures = new SkiaPictureDecoder(), PdfPagesOnly = true };
            var read = PdfScoreImport.Read(File.ReadAllBytes(path), path, pages).Project;
            Assert.Equal(PdfReadKind.Pictures, pages.PdfFacts?.Kind);
            Assert.NotEmpty(read.Tracks);
            Assert.True(ScoreOpenFlow.ContextFor(path, MidiImportOptions.Default, CancellationToken.None, pdfPages: true).PdfPagesOnly);
        }
        finally { File.Delete(path); }
    }

    /// <summary>The card of a PDF whose song was used says so and offers its printed pages; read, they take the file's place in the prompt.</summary>
    [AvaloniaFact]
    public async Task ReadThePrintedPagesInsteadPutsThePagesInTheSongsPlace()
    {
        var files = PdfImportPromptTests.TwoFiles();
        Assert.False(PdfImportPromptPresenter.UsedAttachedSong(files[0]));
        Assert.True(PdfImportPromptPresenter.UsedAttachedSong(files[1]));
        var pages = PdfImportPromptTests.Source(@"C:\pdfs\lead.pdf", PdfReadKind.Pictures, 6, 90,
            PdfImportPromptTests.Track("Track 1", TrackKind.Guitar, 6), PdfImportPromptTests.Track("Track 2", TrackKind.Bass, 6));
        var asked = new List<string>();
        var window = new PdfImportPromptWindow(new PdfImportPromptPresenter(files), null, (path, _) => { asked.Add(path); return Task.FromResult<PdfImportSource?>(pages); });
        window.Show();
        Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == PdfImportPromptPresenter.AttachedNotice);
        var button = window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "PdfImportReadPages1");
        Assert.Equal(PdfImportPromptPresenter.ReadPagesText, button.Content);
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<Button>(), b => b.Name == "PdfImportReadPages0");
        await window.ReadPages(1);
        Assert.Equal(new[] { @"C:\pdfs\lead.pdf" }, asked);
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<Button>(), b => b.Name == "PdfImportReadPages1");
        Assert.Equal(new[] { "Track 1", "Track 2", "Track 3", "Track 1", "Track 2" }, window.RowControls.Select(r => r.Row.Name));
        window.Import();
        Assert.Equal(5, window.Plan!.Picks.Count);
        Assert.Same(pages, window.Plan.Picks[4].Source);
    }

    /// <summary>Replacing the master bar track: the new track keeps the replaced one's id (links name tracks by id) and the song's bar marks;
    /// one undo brings the old track back.</summary>
    [AvaloniaFact]
    public void ReplacingTheMasterTrackKeepsItsIdAndTheSongsBarMarks()
    {
        var open = new SongProject
        {
            Title = "Open", Tracks = new List<TrackModel> { PdfImportPromptTests.Track("Rhythm", TrackKind.Guitar, 4), PdfImportPromptTests.Track("Bass", TrackKind.Bass, 4) },
        };
        var master = open.Tracks[0];
        var (id, bassId) = (master.Id, open.Tracks[1].Id);
        var bar = master.Measures[1];
        (bar.RepeatStart, bar.IsDoubleBar, bar.SectionName, bar.TempoChange, bar.Directions) = (true, true, "Verse", 150, "Segno");
        (master.Measures[2].RepeatEnd, master.Measures[2].RepeatCount, master.Measures[2].AlternateEnding) = (true, 3, 1);
        var document = new SongDocument(() => null) { Project = open };
        var presenter = new PdfImportPromptPresenter(PdfImportPromptTests.TwoFiles(), "Open", open.Tracks.Select(t => t.Name).ToList());
        presenter.SetInto(true);
        presenter.SetLanding(presenter.Rows[0], new PdfImportLanding(false, 0));
        foreach (var row in presenter.Rows.Skip(1)) presenter.SetChecked(row, false);
        Assert.True(PdfImportMerge.IntoSong(document, presenter.Plan(), new List<string>()));

        var track = document.Project.Tracks[0];
        Assert.Equal("Track 1", track.Name);
        Assert.Equal(id, track.Id);
        Assert.Equal(bassId, document.Project.Tracks[1].Id);
        Assert.Same(track, document.Project.MasterBarTrack);
        var kept = track.Measures[1];
        Assert.Equal((true, true, "Verse", 150, "Segno"), (kept.RepeatStart, kept.IsDoubleBar, kept.SectionName, kept.TempoChange, kept.Directions));
        Assert.Equal((true, 3, 1), (track.Measures[2].RepeatEnd, track.Measures[2].RepeatCount, track.Measures[2].AlternateEnding));

        Assert.NotNull(DocumentEdits.Undo(document));
        Assert.False(document.Undo.CanUndo);
        Assert.Equal("Rhythm", document.Project.Tracks[0].Name);
        Assert.Equal(id, document.Project.Tracks[0].Id);
        Assert.True(document.Project.Tracks[0].Measures[1].RepeatStart);
    }

    /// <summary>A new song whose first track comes from the second file takes that file's title, tempo and master bars.</summary>
    [Fact]
    public void ANewSongTakesItsSongFromTheFileOfTheFirstTrack()
    {
        var files = PdfImportPromptTests.TwoFiles();
        files[1].Project.Tracks[0].Measures[0].SectionName = "Lead intro";
        var presenter = new PdfImportPromptPresenter(files);
        presenter.SetLanding(presenter.Rows[3], new PdfImportLanding(true, 0));   // lead.pdf's track first
        var plan = presenter.Plan();
        var song = PdfImportMerge.NewSong(plan, new List<string>());
        Assert.Equal("lead", song.Title);
        Assert.Equal(90, song.Tempo);
        Assert.Equal("Lead intro", song.MasterBarTrack!.Measures[0].SectionName);
        Assert.Equal(@"C:\pdfs\lead.pdf", plan.Picks[0].Source.Path);   // the source path MainWindowFile gives the song
    }

    /// <summary>A notation track out of the guitar's reach: a note above the neck is written past the last fret (sounding, still flagged), a
    /// note below the lowest string keeps its placeholder and is flagged as such.</summary>
    [Fact]
    public void NotesNoStringReachesSoundTheirPitchPastTheNeckOrStayFlagged()
    {
        var track = Guitar(94, 30, 52);
        foreach (var note in Notes(track)) (note.StringIndex, note.Fret) = PdfPitchedTrack.Place(track.StringTunings, note.MidiValue);
        var (pastNeck, below) = PdfPitchedTrack.Sound(track);
        Assert.Equal((1, 1), (pastNeck, below));
        var high = Notes(track)[0];
        Assert.Equal((0, 30), (high.StringIndex, high.Fret));
        Assert.True(track.NumberOfFrets >= 30);
        Assert.Equal(94, track.NoteMidi(high.StringIndex, high.Fret));
        Assert.Equal(52, track.NoteMidi(Notes(track)[2].StringIndex, Notes(track)[2].Fret));

        var review = new List<PdfReviewItem>();
        PdfPitchedTrack.Finger(Guitar(30, 52), 0, Bars(), new ImportContext(), review);
        Assert.Contains(review, r => r.Reason == PdfPitchedTrack.OutOfRange);
        Assert.Contains(review, r => r.Reason == PdfPitchedTrack.BelowLowestString);
    }

    /// <summary>Notation is fingered with the MIDI import settings: standard tuning and the lowest fret keep the tuning and the lowest frets;
    /// detect and the engine retune for a low D. File > Import > PDF passes the stored settings to the import.</summary>
    [AvaloniaFact]
    public async Task NotationFollowsTheMidiImportFingeringAndTuningSettings()
    {
        var standard = Guitar(38, 45, 57);
        PdfPitchedTrack.Finger(standard, 0, Bars(), new ImportContext { MidiFingering = MidiFingering.LowestFret, MidiTuning = MidiTuning.Standard }, new List<PdfReviewItem>());
        Assert.Equal(new[] { 64, 59, 55, 50, 45, 40 }, standard.StringTunings);
        Assert.Equal((4, 0), (Notes(standard)[1].StringIndex, Notes(standard)[1].Fret));
        var detected = Guitar(38, 45, 57);
        PdfPitchedTrack.Finger(detected, 0, Bars(), new ImportContext { MidiFingering = MidiFingering.Engine, MidiTuning = MidiTuning.Detect }, new List<PdfReviewItem>());
        Assert.True(detected.StringTunings.Min() <= 38, string.Join(",", detected.StringTunings));
        Assert.All(Notes(detected), n => Assert.Equal(n.MidiValue, detected.NoteMidi(n.StringIndex, n.Fret)));

        var tabs = new TabSettings { MidiImportFingering = MidiImportModes.LowestFret, MidiImportTuning = MidiImportModes.StandardTuning };
        var songs = new MainWindowTabs(MainWindowTabs.NewSong(), _ => Task.FromResult(PromptButton.Cancel), _ => Task.FromResult(false), settings: new AppSettings { Tabs = tabs });
        var file = new MainWindowFile(new NoDialogs(), null, songs, _ => { }, () => tabs);
        var contexts = new List<ImportContext>();
        file.Scores.ContextMade = contexts.Add;
        var missing = Path.Combine(Path.GetTempPath(), $"tf-pdfdec-{Guid.NewGuid():N}.pdf");
        await Assert.ThrowsAnyAsync<Exception>(() => file.ReadPdf(missing, CancellationToken.None));
        await Assert.ThrowsAnyAsync<Exception>(() => file.ReadPdfPages(missing, CancellationToken.None));
        Assert.Equal(2, contexts.Count);
        Assert.All(contexts, c => Assert.Equal((MidiFingering.LowestFret, MidiTuning.Standard), (c.MidiFingering, c.MidiTuning)));
        Assert.Equal(new[] { false, true }, contexts.Select(c => c.PdfPagesOnly));
    }

    /// <summary>A guitar track of one 4/4 bar, a quarter note of each pitch, each first placed as the import places it.</summary>
    private static TrackModel Guitar(params int[] pitches)
    {
        var track = new TrackModel { Name = "Guitar", Kind = TrackKind.Guitar, MidiProgram = 27, StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 } };
        var bar = new MeasureModel { Number = 1 };
        for (var i = 0; i < pitches.Length; i++)
        {
            var (s, f) = PdfPitchedTrack.Place(track.StringTunings, pitches[i]);
            bar.Cells[i * 4].DurationDenominator = 4;
            bar.Cells[i * 4].Notes.Add(new TabNote { StringIndex = s, Fret = f, MidiValue = pitches[i] });
        }
        track.Measures.Add(bar);
        return track;
    }

    private static List<TabNote> Notes(TrackModel track) => track.Measures.SelectMany(m => m.Cells).SelectMany(c => c.Notes).ToList();

    private static List<PdfBar> Bars() => new() { new PdfBar { Numerator = 4, Denominator = 4 } };

    private sealed class NoDialogs : IFileDialogs
    {
        public string? OpenFile(FileDialogOptions options, object? owner) => null;
        public string[]? OpenFiles(FileDialogOptions options, object? owner) => null;
        public string? SaveFile(FileDialogOptions options, object? owner) => null;
        public string? PickFolder(FileDialogOptions options, object? owner) => null;
        public string[]? PickFolders(FileDialogOptions options, object? owner) => null;
    }
}
