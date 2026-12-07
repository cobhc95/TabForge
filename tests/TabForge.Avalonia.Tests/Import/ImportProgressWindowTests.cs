using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Presenters;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: File > Import > PDF or picture's progress window: open before the read ends, file n of m, Cancel / Esc / the close box stopping the read,
//   closed after success and after an error, over the Import PDF prompt for Add PDFs…, and the elapsed-time text.
// Does not own: reading PDFs (PdfImportTests) or the prompt's rows (PdfImportPromptTests).
// Tests: this file.
public sealed class ImportProgressWindowTests
{
    private sealed class Dialogs : IFileDialogs
    {
        public Queue<string[]?> Picks { get; } = new();
        public Task<string[]?> OpenFilesAsync(FileDialogOptions options, object? owner) => Task.FromResult(Picks.Count > 0 ? Picks.Dequeue() : null);
        public string? SaveFile(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string? OpenFile(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string[]? OpenFiles(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string? PickFolder(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
        public string[]? PickFolders(FileDialogOptions options, object? owner) => throw new InvalidOperationException();
    }

    /// <summary>A reader that holds every read until the test ends it; a cancelled token ends it as cancelled, as the worker does.</summary>
    private sealed class SlowReader
    {
        public List<(string Path, CancellationToken Token, TaskCompletionSource<OpenedScore> Done)> Reads { get; } = new();

        public Task<OpenedScore> Read(string path, CancellationToken token)
        {
            var done = new TaskCompletionSource<OpenedScore>();
            token.Register(() => done.TrySetCanceled(token));
            Reads.Add((path, token, done));
            return done.Task;
        }
    }

    private static string Pdf(string name) => Path.Combine(Path.GetTempPath(), "tf-import-progress", name);

    private static OpenedScore Score(string title)
    {
        var track = new TrackModel { Name = "Guitar", Measures = new List<MeasureModel> { new() { Number = 1 } } };
        return new OpenedScore(new SongProject { Title = title, Tracks = new List<TrackModel> { track } }, null, false);
    }

    private sealed class Rig
    {
        public Window Main { get; } = new();
        public Dialogs Dialogs { get; } = new();
        public SlowReader Reader { get; } = new();
        public List<string> Reports { get; } = new();
        public List<PdfImportPromptPresenter> Asked { get; } = new();
        public MainWindowFile File { get; }

        /// <param name="realPrompt">The app's Import PDF prompt over the main window; otherwise a stand-in that answers Cancel.</param>
        public Rig(bool realPrompt = false)
        {
            Main.Show();
            var tabs = new MainWindowTabs(MainWindowTabs.NewSong(), _ => Task.FromResult(PromptButton.Cancel), _ => Task.FromResult(false));
            File = new MainWindowFile(Dialogs, Main, tabs, Reports.Add, askPdf: realPrompt ? null : (presenter, _) => { Asked.Add(presenter); return Task.FromResult<PdfImportPlan?>(null); })
            {
                ReadPdf = Reader.Read,
            };
        }

        public ImportProgressWindow? Progress(Window? over = null) =>
            (over ?? Main).OwnedWindows.OfType<ImportProgressWindow>().SingleOrDefault(w => w.IsVisible);
    }

    [AvaloniaFact]
    public async Task TheWindowOpensBeforeTheReadEndsShowsFileNOfMAndClosesAfterSuccess()
    {
        var rig = new Rig();
        rig.Dialogs.Picks.Enqueue(new[] { Pdf("one.pdf"), Pdf("two.png") });
        var import = rig.File.ImportPdf();
        Dispatcher.UIThread.RunJobs();

        var window = rig.Progress();
        Assert.NotNull(window);
        Assert.Equal(ImportProgressWindow.TitleText, window!.Title);
        Assert.Equal("Reading one.pdf", window.Heading);
        Assert.Equal("File 1 of 2", window.Count);
        Assert.Equal("Reading for 0 s", window.Elapsed);
        Assert.True(window.GetLogicalDescendants().OfType<ProgressBar>().Single().IsIndeterminate);
        Assert.False(import.IsCompleted);

        rig.Reader.Reads[0].Done.SetResult(Score("one"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Reading two.png", window.Heading);
        Assert.Equal("File 2 of 2", window.Count);

        rig.Reader.Reads[1].Done.SetResult(Score("two"));
        await import;
        Assert.False(window.IsVisible);
        Assert.Null(rig.Progress());
        Assert.Equal(2, Assert.Single(rig.Asked).Sources.Count);
        Assert.Empty(rig.Reports);
        rig.Main.Close();
    }

    [AvaloniaFact]
    public async Task CancelEscAndTheCloseBoxStopTheReadAndCloseTheWindow()
    {
        foreach (var how in new[] { "cancel", "esc", "close" })
        {
            var rig = new Rig();
            rig.Dialogs.Picks.Enqueue(new[] { Pdf("big.pdf"), Pdf("next.pdf") });
            var import = rig.File.ImportPdf();
            Dispatcher.UIThread.RunJobs();
            var window = rig.Progress()!;
            var token = rig.Reader.Reads[0].Token;
            if (how == "cancel")
            {
                var button = window.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "ImportCancelButton");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if (how == "esc") window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            else window.Close();
            await import;

            Assert.True(token.IsCancellationRequested, how);
            Assert.False(window.IsVisible, how);
            Assert.Single(rig.Reader.Reads);   // the second file is never read
            Assert.Equal("Import cancelled", Assert.Single(rig.Reports));
            Assert.Empty(rig.Asked);
            rig.Main.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFileThatCannotBeReadIsReportedAndTheWindowCloses()
    {
        var rig = new Rig();
        rig.Dialogs.Picks.Enqueue(new[] { Pdf("broken.pdf") });
        var import = rig.File.ImportPdf();
        Dispatcher.UIThread.RunJobs();
        var window = rig.Progress()!;
        rig.Reader.Reads[0].Done.SetException(new IOException("not a PDF"));
        await import;

        Assert.False(window.IsVisible);
        Assert.Contains("Could not open broken.pdf: not a PDF", Assert.Single(rig.Reports));
        Assert.Empty(rig.Asked);
        rig.Main.Close();
    }

    [AvaloniaFact]
    public async Task AddPdfsFromThePromptShowsTheWindowOverThePrompt()
    {
        var rig = new Rig(realPrompt: true);
        rig.Dialogs.Picks.Enqueue(new[] { Pdf("first.pdf") });
        rig.Dialogs.Picks.Enqueue(new[] { Pdf("added.pdf") });
        var import = rig.File.ImportPdf();
        Dispatcher.UIThread.RunJobs();
        rig.Reader.Reads[0].Done.SetResult(Score("first"));
        Dispatcher.UIThread.RunJobs();
        var prompt = Assert.Single(rig.Main.OwnedWindows.OfType<PdfImportPromptWindow>(), w => w.IsVisible);

        var adding = prompt.AddFiles();
        Dispatcher.UIThread.RunJobs();
        var window = rig.Progress(over: prompt);
        Assert.NotNull(window);
        Assert.Equal("Reading added.pdf", window!.Heading);
        Assert.Equal("File 1 of 1", window.Count);
        Assert.False(prompt.ImportButton.IsEnabled);

        rig.Reader.Reads[1].Done.SetResult(Score("added"));
        await adding;
        Assert.False(window.IsVisible);
        Assert.Equal(2, prompt.RowControls.Count);
        prompt.Close();
        await import;
        rig.Main.Close();
    }

    [Fact]
    public void TheElapsedLineCountsSecondsThenMinutes()
    {
        Assert.Equal("Reading for 0 s", ImportProgressWindow.ElapsedText(TimeSpan.FromMilliseconds(900)));
        Assert.Equal("Reading for 59 s", ImportProgressWindow.ElapsedText(TimeSpan.FromSeconds(59.5)));
        Assert.Equal("Reading for 2 min 5 s", ImportProgressWindow.ElapsedText(TimeSpan.FromSeconds(125)));
    }
}
