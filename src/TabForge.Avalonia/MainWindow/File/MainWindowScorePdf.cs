using TabForge.Avalonia.Views;
using System;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using Avalonia.Controls;
using Avalonia.Threading;
using TabForge.Audio.Contracts;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Score;

namespace TabForge.Avalonia;

// Owns: File > Export PDF: opens the Export PDF window (tracks, output, Show, size), remembers its choices, asks for a .pdf file, writes the
//   band score, the parts or one file per track (asking once before files of the same name are replaced), reports progress between tracks or
//   pages and then the outcome, or the failure, on the status line.
// Does not own: the menu row (Core MainMenuTable, "File.ExportPdf"), the window (ScorePdfExportWindow), the choices' rules and texts
//   (ScorePdfExportPresenter), the score drawing and the PDF bytes (ScorePdfExport, ScorePdfWriter), the file dialog (IFileDialogs) and the song tabs.
// Tests: TabForge.Avalonia.Tests.ScorePdfExportTests, ScorePdfExportWindowTests.
public static class MainWindowScorePdf
{
    /// <summary>The command id of File > Export PDF.</summary>
    public const string CommandId = "File.ExportPdf";

    /// <param name="score">The score view whose track and notation the window starts from.</param>
    /// <param name="tabs">The song tabs; the active tab is the song written.</param>
    /// <param name="dialogs">Asks where the PDF is written.</param>
    /// <param name="owner">The window the dialogs belong to.</param>
    /// <param name="settings">The shared settings whose Score rows the page takes and which remember the choices; null keeps the defaults.</param>
    /// <param name="report">Shows the progress, the outcome or the failure on the status line.</param>
    public static void Register(MainWindowCommands commands, ScorePreviewView score, MainWindowTabs tabs, IFileDialogs dialogs, Window owner,
        MainWindowSettings? settings, Action<string> report) =>
        commands.Add(CommandId, () => _ = Export(score, tabs, dialogs, owner, settings, report));

    private static async Task Export(ScorePreviewView score, MainWindowTabs tabs, IFileDialogs dialogs, Window owner, MainWindowSettings? settings, Action<string> report)
    {
        var document = tabs.Active;
        var project = document.Project;
        var appSettings = settings?.Settings ?? SettingsDefaults.Fallback();
        var presenter = new ScorePdfExportPresenter(project, score.Probe.TrackIndex, score.Notation, appSettings.ScorePdf);
        var thumbnail = DialogMetrics.PdfPreviewWidth * DialogMetrics.PdfPreviewDensity / ScorePdfPagination.PageWidthPoints;
        var choice = await DialogLauncher.Ask<ScorePdfExportWindow, ScorePdfExportChoice>(owner,
            () => new ScorePdfExportWindow(presenter, options => ScorePdfExport.Preview(document, appSettings, options, thumbnail)));
        if (choice is null) return;
        presenter.Remember(appSettings.ScorePdf);
        settings?.SaveSettingsQuietly();
        var path = await dialogs.SaveFileAsync(new FileDialogOptions
        {
            Key = TabForge.Services.Settings.DialogKeys.ExportPdf, Title = "Export PDF", Filter = "PDF (*.pdf)|*.pdf", DefaultExt = ".pdf", AddExtension = true,
            FileName = SafeFileNames.SafeFileName(project.Title, "Untitled"),
        }, owner);
        if (path is null) return;
        var names = choice.Tracks.Select(index => project.Tracks[index].Name).ToList();
        try
        {
            switch (choice.Output)
            {
                case ScorePdfOutput.FilePerTrack:
                    var paths = ScorePdfExportPresenter.FilePaths(path, names);
                    var existing = await Task.Run(() => paths.Where(File.Exists).Select(p => Path.GetFileName(p)).ToList());
                    if (existing.Count > 0 && !PromptTextsPresenter.IsConfirmed((await PromptWindow.AskAsync(owner, ScorePdfExportPresenter.ReplaceFiles(existing))).Answer)) return;
                    await ScorePdfExport.WriteFilePerTrackAsync(document, appSettings, choice, paths, i => Progress(report, $"Exporting PDF: {names[i]} ({i + 1} of {names.Count})"));
                    report.Render(ScorePdfExportPresenter.Exported(paths.Count, Path.GetDirectoryName(path) ?? ""));
                    break;
                case ScorePdfOutput.BandScore:
                    var (bandPages, fitted) = await ScorePdfExport.WriteBandScoreAsync(document, appSettings, choice, path,
                        (page, count) => Progress(report, $"Exporting PDF: page {page + 1} of {count}"));
                    report.Render(Written(path, bandPages) + (fitted is { } percent ? ". " + ScorePdfExportPresenter.Fitted(percent) : ""));
                    break;
                default:
                    var pages = await ScorePdfExport.WritePartsAsync(document, appSettings, choice, path,
                        i => Progress(report, $"Exporting PDF: {names[i]} ({i + 1} of {names.Count})"));
                    report.Render(Written(path, pages));
                    break;
            }
        }
        catch (Exception ex)
        {
            report.Render("PDF export failed: " + ex.Message);
        }
    }

    private static string Written(string path, int pages) => $"Exported PDF {Path.GetFileName(path)} ({pages} page{(pages == 1 ? "" : "s")})";

    /// <summary>Shows a progress line and lets the window repaint it before the next track or page is drawn.</summary>
    private static async Task Progress(Action<string> report, string text)
    {
        report.Render(text);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
}
