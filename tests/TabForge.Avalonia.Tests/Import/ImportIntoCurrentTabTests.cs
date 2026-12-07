using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: File > Import (PDF or picture, MIDI) loading into the current tab under the same rule as File > Open: with "Open projects in the
//   current tab" on (the default) the import takes the shown tab, after the unsaved-changes question; with it off it opens a new tab.
// Does not own: reading the files (PdfImportTests, MidiImportOptionsTests), the progress window (ImportProgressWindowTests), File > Open's own
//   tab rules (MainWindowDocumentsTests).
// Tests: MainWindowFile.ImportPdf and ImportMidi.
public sealed class ImportIntoCurrentTabTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tf-import-tab-{Guid.NewGuid():N}");

    public ImportIntoCurrentTabTests() => Directory.CreateDirectory(_folder);

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private sealed class Dialogs : IFileDialogs
    {
        public string[]? Open { get; set; }
        public Task<string[]?> OpenFilesAsync(FileDialogOptions options, object? owner) => Task.FromResult(Open);
        public string? SaveFile(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string? OpenFile(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string[]? OpenFiles(FileDialogOptions options, object? owner) => Open;
        public string? PickFolder(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string[]? PickFolders(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
    }

    /// <param name="keepShown">The answer to the unsaved-changes question: true keeps the shown song (Cancel).</param>
    private static MainWindowTabs Tabs(bool inCurrentTab, bool keepShown = false) =>
        new(MainWindowTabs.NewSong(), _ => Task.FromResult(keepShown ? PromptButton.Cancel : PromptButton.No), _ => Task.FromResult(false),
            settings: new AppSettings { Tabs = new TabSettings { OpenInCurrentTab = inCurrentTab } });

    private static SongProject Read(string title)
    {
        var track = new TrackModel { Name = "Guitar", Measures = new List<MeasureModel> { new() { Number = 1 } } };
        return new SongProject { Title = title, Tracks = new List<TrackModel> { track } };
    }

    // The Import PDF prompt's answer: every read track becomes a new song (the "A new song" choice).
    private static Task<PdfImportPlan?> NewSong(PdfImportPromptPresenter presenter)
    {
        var source = presenter.Sources[0];
        var picks = source.Project.Tracks.Select((t, i) => new PdfImportPick(source, t, t.Name, new PdfImportInstrument("Guitar", 29, false, false),
            new PdfImportLanding(true, i))).ToList();
        return Task.FromResult<PdfImportPlan?>(new PdfImportPlan(false, picks, presenter.Sources));
    }

    private static MainWindowFile Pdf(MainWindowTabs tabs, string path) =>
        new(new Dialogs { Open = new[] { path } }, null, tabs, _ => { }, askPdf: (presenter, _) => NewSong(presenter))
        {
            ReadPdf = (file, _) => Task.FromResult(new OpenedScore(Read("Read sheet"), null, false)),
        };

    [AvaloniaFact]
    public async Task APdfImportedAsANewSongTakesTheShownTabLikeOpen()
    {
        var tabs = Tabs(inCurrentTab: true);
        var shown = tabs.Active;
        await Pdf(tabs, Path.Combine(_folder, "sheet.pdf")).ImportPdf();
        Assert.Single(tabs.Songs);
        Assert.NotSame(shown, tabs.Active);
        Assert.Equal("Guitar", Assert.Single(tabs.Active.Project.Tracks).Name);
    }

    [AvaloniaFact]
    public async Task WithOpenInCurrentTabOffAPdfImportOpensANewTab()
    {
        var tabs = Tabs(inCurrentTab: false);
        var shown = tabs.Active;
        await Pdf(tabs, Path.Combine(_folder, "sheet.pdf")).ImportPdf();
        Assert.Equal(2, tabs.Songs.Count);
        Assert.Same(shown, tabs.Songs[0]);
    }

    [AvaloniaFact]
    public async Task KeepingTheShownSongAtTheUnsavedQuestionImportsNothing()
    {
        var tabs = Tabs(inCurrentTab: true, keepShown: true);
        var shown = tabs.Active;
        shown.Project.Title = "Mine";
        shown.Project.IsDirty = true;
        await Pdf(tabs, Path.Combine(_folder, "sheet.pdf")).ImportPdf();
        Assert.Same(shown, Assert.Single(tabs.Songs));
        Assert.Equal("Mine", tabs.Active.Project.Title);
    }

    // The MIDI read itself needs the import worker program, which tests do not run; File > Import > MIDI's tab rule is the picker path
    // shared with File > Open, so a project file handed back by its picker shows where the import lands.
    [AvaloniaFact]
    public async Task FileImportMidiFollowsTheSameTabRuleAsOpen()
    {
        var path = Path.Combine(_folder, "riff.tforge");
        var written = MainWindowTabs.NewSong();
        written.Project.Title = "Riff";
        await new DocumentController().SaveToFileAsync(written, path);
        foreach (var inCurrentTab in new[] { true, false })
        {
            var tabs = Tabs(inCurrentTab);
            await new MainWindowFile(new Dialogs { Open = new[] { path } }, null, tabs, _ => { }).ImportMidi();
            Assert.Equal(inCurrentTab ? 1 : 2, tabs.Songs.Count);
            Assert.Equal("Riff", tabs.Active.Project.Title);
        }
    }
}
