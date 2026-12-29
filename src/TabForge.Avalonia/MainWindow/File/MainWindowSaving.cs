using TabForge.Avalonia.Views;
using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TabForge.Audio;
using TabForge.Audio.Contracts;
using TabForge.Documents;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Services.Export;

namespace TabForge.Avalonia;

// Owns: File > Save, Save As (its list also offers .gp5 / .gp4 / .gp3 copies for older programs), Export compatible .gp file and Export .gp5 / .gp4 /
//   .gp3 file of the Avalonia window: the path (the song's own .tforge / .gp, else the save dialog) and the write through
//   DocumentSaveFlow; a failure is reported and leaves the song unsaved. The .gp export asks the lossy-export preflight question first (when
//   GpExportPreflight finds losses) and hands the answer to DocumentSaveFlow.ExportGuitarProAsync; the song itself is never changed by an export.
// Does not own: the media copy offered before a write (MediaSaveStep), the file format and the save sequence (DocumentSaveFlow, DocumentController),
//   the plug-in states (SongPluginStates), the dialog (IFileDialogs), the tabs (MainWindowTabs).
// Tests: TabForge.Avalonia.Tests.MainWindowSaveTests.
/// <summary>The window's save commands. UI thread only.</summary>
public sealed class MainWindowSaving
{
    internal Action<string>? ScoreSaved { get; set; }
    /// <summary>The menu command ids this class handles (registered in MainWindow).</summary>
    public static readonly IReadOnlyList<string> Commands = new[] { "File.ExportGuitarPro", "File.ExportGp5", "File.ExportGp4", "File.ExportGp3" };

    /// <summary>Completes when no save or export is running: closing a window or tab waits on it.</summary>
    public Task WhenIdle() => _flow.WhenIdle();

    private readonly DocumentSaveFlow _flow = new(new DocumentController());
    private readonly IFileDialogs _dialogs;
    private readonly object? _owner;
    private readonly Action<string> _report;
    private readonly SongPluginStates _pluginStates;
    private readonly Func<string> _defaultSaveFormat;
    private readonly Func<SavePrompt, Task<PromptButton>> _ask;
    private readonly Func<DegradedSaveGate> _degraded;
    private readonly MediaSaveStep? _media;
    private readonly Func<GpPreflightReport, string, string, Task<bool>>? _askLegacy;

    /// <param name="dialogs">Asks where to save.</param>
    /// <param name="owner">The window the dialog belongs to.</param>
    /// <param name="report">Shows the outcome or the failure to the person.</param>
    /// <param name="pluginStates">Reads the song's plug-in states from the engine before a write, so the file holds the settings the plug-ins have now.</param>
    /// <param name="defaultSaveFormat">The Default save format setting: "tforge", or anything else for .gp (the Save As dialog starts on it).</param>
    /// <param name="ask">Shows a question with buttons (the degraded-mode overwrite question) and returns the button the person pressed.</param>
    /// <param name="degraded">The degraded mode of the process (read at each save: it is set by an unexpected error at any time).</param>
    /// <param name="media">The step run before each write that offers to copy audio from outside the song folder into it; null (tests) does nothing.</param>
    /// <param name="askLegacy">Shows what a .gp3 / .gp4 / .gp5 / .tg copy leaves out (report, file name, extension) and answers whether to save it; null (tests) saves without asking.</param>
    public MainWindowSaving(IFileDialogs dialogs, object? owner, Action<string> report, SongPluginStates pluginStates, Func<string> defaultSaveFormat,
        Func<SavePrompt, Task<PromptButton>> ask, Func<DegradedSaveGate> degraded, MediaSaveStep? media = null,
        Func<GpPreflightReport, string, string, Task<bool>>? askLegacy = null)
    {
        _media = media;
        _askLegacy = askLegacy;
        _dialogs = dialogs;
        _owner = owner;
        _report = report;
        _pluginStates = pluginStates;
        _defaultSaveFormat = defaultSaveFormat;
        _ask = ask;
        _degraded = degraded;
    }

    /// <summary>
    /// Saves to the song's own file, or asks where when it has none it can write; true when the song was written and is clean. After an unexpected
    /// error an existing file is replaced only after the person chooses to overwrite it (the other choices: save as a new file, or cancel).
    /// </summary>
    public Task<bool> Save(SongDocument document) => _flow.RunClaimedAsync(hold => SaveHeld(document, hold), _report);

    // The claim is taken before the first question (the degraded-mode overwrite question and the file dialog included).
    private async Task<bool> SaveHeld(SongDocument document, DocumentController.SaveHold hold)
    {
        if (!DocumentSaveFlow.CanSaveInPlace(document.Path))
        {
            // A file in a format Save cannot write whole (an older or imported one): with nothing changed there is nothing to do, and Save asks nothing.
            if (document.LabelPath is { Length: > 0 } opened && File.Exists(opened) && !document.HasUnsavedChanges)
            {
                _report("No changes to save");
                return true;
            }
            // A changed .gp3 / .gp4 / .gp5 / .tg goes back to its own file when that format holds everything in the song; otherwise the person picks a format.
            if (CopyExtension(document.LabelPath) is { } own && await SaveLegacyInPlace(document, document.LabelPath!, own, hold) is { } saved) return saved;
            return await SaveAsHeld(document, hold);
        }
        var path = document.Path!;
        if (_degraded().MustConfirmOverwrite(path) && File.Exists(path))
        {
            switch (SavePromptPresenter.DegradedChoice(await _ask(SavePromptPresenter.DegradedOverwrite(Path.GetFileName(path)))))
            {
                case DegradedSaveChoice.DoNotSave: return false;
                case DegradedSaveChoice.SaveAsNewFile: return await SaveAsHeld(document, hold);
            }
        }
        return await SaveTo(document, path, hold);
    }

    // Writes the song to its own older-format file only when that loses nothing. True: written (the song is clean unless it was edited meanwhile);
    // false: the write failed or the person declined to overwrite; null: the format cannot hold the song, so the caller asks for a format.
    private async Task<bool?> SaveLegacyInPlace(SongDocument document, string path, string extension, DocumentController.SaveHold hold)
    {
        if (_degraded().MustConfirmOverwrite(path) && File.Exists(path))
        {
            switch (SavePromptPresenter.DegradedChoice(await _ask(SavePromptPresenter.DegradedOverwrite(Path.GetFileName(path)))))
            {
                case DegradedSaveChoice.DoNotSave: return false;
                case DegradedSaveChoice.SaveAsNewFile: return null;
            }
        }
        try
        {
            var version = document.Project.EditVersion;
            var outcome = await ExportCopy(document, path, extension, _ => Task.FromResult(false), hold);
            if (!outcome.Wrote) return null;   // something would be lost: nothing was written
            if (document.Project.EditVersion == version) document.MarkClean();
            _degraded().ConfirmOverwrite(path);
            _report($"Saved {Path.GetFileName(path)}");
            return true;
        }
        catch (Exception ex)
        {
            // Reported, not swallowed: the file is staged beside the target and swapped in only when complete, so a failure leaves it as it was.
            _report.Error("Save failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Asks for a new file (.gp or .tforge; the Default save format decides which one the dialog starts on) and saves there; false when the person
    /// cancelled or writing failed.
    /// </summary>
    public Task<bool> SaveAs(SongDocument document) => _flow.RunClaimedAsync(hold => SaveAsHeld(document, hold), _report);

    // The claim is taken before the file dialog, so a close or an exit-save waits for the whole sequence, the dialog included.
    private async Task<bool> SaveAsHeld(SongDocument document, DocumentController.SaveHold hold)
    {
        const string gpFilter = ".gp file (*.gp) - keeps every TabForge feature|*.gp";
        const string tforgeFilter = "TabForge project (*.tforge)|*.tforge";
        const string tuxFilter = "TuxGuitar file (*.tg)|*.tg";
        var gpDefault = !string.Equals(_defaultSaveFormat(), "tforge", StringComparison.OrdinalIgnoreCase);
        var legacyFilters = string.Join("|", LegacyGpFormats.All.Select(LegacyGpFormats.DialogFilter));   // copies for older programs, last in the list
        var path = await _dialogs.SaveFileAsync(new FileDialogOptions
        {
            Key = TabForge.Services.Settings.DialogKeys.ProjectSave, Title = "Save song", Filter = (gpDefault ? $"{gpFilter}|{tforgeFilter}|{tuxFilter}"
                : $"{tforgeFilter}|{gpFilter}|{tuxFilter}") + "|" + legacyFilters,
            DefaultExt = gpDefault ? ".gp" : ".tforge", AddExtension = true,
            FileName = SafeFileNames.SafeFileName(Path.GetFileNameWithoutExtension(document.LabelPath) is { Length: > 0 } name ? name : document.Project.Title, "Untitled"),
        }, _owner);
        if (path is null) return false;
        // An older-format or .tg file is a copy: the song stays on its own file and unsaved, so this save is not a save of the song (false).
        return CopyExtension(path) is { } copy ? await ExportLegacyCopyOnly(document, path, copy, hold) : await SaveTo(document, path, hold);
    }

    private async Task<bool> ExportLegacyCopyOnly(SongDocument document, string path, string extension, DocumentController.SaveHold hold)
    {
        await ExportLegacyHeld(document, path, extension, hold);
        return false;
    }

    /// <summary>The extension of a type the song is only copied to (.gp3, .gp4, .gp5, .tg); null for one Save writes whole.</summary>
    private static string? CopyExtension(string? path) =>
        LegacyGpFormats.TryFromPath(path, out var legacy) ? LegacyGpFormats.Extension(legacy)
        : TabForge.Services.Files.FileTypes.IsTuxGuitar(Path.GetExtension(path ?? "")) ? TabForge.Features.TuxGuitar.TuxGuitarImporter.Extension : null;

    private Task<SaveOutcome> ExportCopy(SongDocument document, string path, string extension, Func<GpPreflightReport, Task<bool>> confirm, DocumentController.SaveHold hold) =>
        LegacyGpFormats.TryFromPath(extension, out var legacy)
            ? _flow.ExportLegacyAsync(document, path, legacy, confirm, hold)
            : _flow.ExportTuxGuitarAsync(document, path, confirm, hold);

    /// <summary>
    /// File > Export > .gp5 / .gp4 / .gp3: asks for a path, shows what the format leaves out (only when something is), and writes a copy for older programs.
    /// True when a file was written; the song itself is never changed.
    /// </summary>
    public Task<bool> ExportLegacyCopy(SongDocument document, LegacyGpFormat format) =>
        _flow.RunClaimedAsync(hold => ExportLegacyCommand(document, format, hold), _report);

    private async Task<bool> ExportLegacyCommand(SongDocument document, LegacyGpFormat format, DocumentController.SaveHold hold)
    {
        var path = await _dialogs.SaveFileAsync(new FileDialogOptions
        {
            Key = TabForge.Services.Settings.DialogKeys.ExportGpLegacy, Title = $"Export {LegacyGpFormats.Label(format)}", Filter = LegacyGpFormats.DialogFilter(format),
                DefaultExt = LegacyGpFormats.Extension(format), AddExtension = true,
            FileName = SafeFileNames.SafeFileName(Path.GetFileNameWithoutExtension(document.LabelPath) is { Length: > 0 } name ? name : document.Project.Title, "Untitled"),
        }, _owner);
        return path is null ? false : await ExportLegacyHeld(document, path, LegacyGpFormats.Extension(format), hold);
    }

    private async Task<bool> ExportLegacyHeld(SongDocument document, string path, string extension, DocumentController.SaveHold hold)
    {
        try
        {
            var name = Path.GetFileName(path);
            var outcome = await ExportCopy(document, path, extension, report => _askLegacy is null ? Task.FromResult(true) : _askLegacy(report, name, extension), hold);
            if (outcome.Message.Length > 0) _report.Render(outcome.Message);
            return outcome.Wrote;
        }
        catch (Exception ex)
        {
            // Reported, not swallowed: the file is staged beside the target and swapped in only when complete, so a failure leaves an earlier file as it was.
            _report.Render($"{extension} export failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Asks for a .gp path, asks <paramref name="askPreflight"/> (report, file name) when the song holds what a clean .gp cannot, and exports.
    /// True when a file was written; a cancel or a failure writes nothing and is reported.
    /// </summary>
    public Task<bool> ExportGuitarPro(SongDocument document, Func<GpPreflightReport, string, Task<GpExportChoice>> askPreflight) =>
        _flow.RunClaimedAsync(hold => ExportGuitarProHeld(document, askPreflight, hold), _report);

    private async Task<bool> ExportGuitarProHeld(SongDocument document, Func<GpPreflightReport, string, Task<GpExportChoice>> askPreflight, DocumentController.SaveHold hold)
    {
        var path = await _dialogs.SaveFileAsync(new FileDialogOptions
        {
            Key = TabForge.Services.Settings.DialogKeys.ExportGp, Title = "Export compatible .gp file", Filter = ".gp file (*.gp)|*.gp", DefaultExt = ".gp", AddExtension = true,
            FileName = SafeFileNames.SafeFileName(Path.GetFileNameWithoutExtension(document.LabelPath) is { Length: > 0 } name ? name : document.Project.Title, "Untitled"),
        }, _owner);
        if (path is null) return false;
        try
        {
            var outcome = await _flow.ExportGuitarProAsync(document, path, report => askPreflight(report, Path.GetFileName(path)), _pluginStates.Collect, hold);
            if (outcome.Message.Length > 0) _report.Render(outcome.Message);
            return outcome.Wrote;
        }
        catch (Exception ex)
        {
            // Reported, not swallowed: DocumentController writes the pair atomically, so a failure leaves the old files as they were.
            _report.Render(".gp export failed: " + ex.Message);
            return false;
        }
    }

    private async Task<bool> SaveTo(SongDocument document, string path, DocumentController.SaveHold hold)
    {
        try
        {
            // Audio outside the song folder: offered a copy first (a closed question cancels the save); the paths are written relative by the save itself.
            // The song may move into its own folder here: the write then goes to the new path.
            if (_media is not null)
            {
                if (await _media.BeforeSave(document, path) is not { } writePath) return false;
                path = writePath;
            }
            var outcome = await _flow.SaveAsync(document, path, new TforgeOnlyAnswers(), _pluginStates.Collect, hold);
            if (outcome.Message.Length > 0) { if (!outcome.Saved && !outcome.Cancelled) _report.Error(outcome.Message); else _report(outcome.Message); }
            if (outcome.Saved) _media?.AfterSave(document);
            // A file the person chose to write while degraded is not asked about again; a failed write confirms nothing.
            if (outcome.Saved)
            {
                _degraded().ConfirmOverwrite(path);
                ScoreSaved?.Invoke(path);
            }
            return outcome.Saved;
        }
        catch (Exception ex)
        {
            // Reported, not swallowed: DocumentSaveFlow leaves the old file as it was and the song unsaved.
            _report.Error("Save failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// The questions a plain save asks. A .gp save keeps the whole project embedded (nothing is lost, so no question is needed); the other
    /// questions cancel, so nothing is written.
    /// </summary>
    private sealed class TforgeOnlyAnswers : ISaveInteractions
    {
        public AudioDataSaveChoice? AskAudioDataChoice(string fileName) => AudioDataSaveChoice.GpWithEmbeddedProject;
        public GpExportChoice AskGpPreflight(GpPreflightReport report, GpExportKind kind, string fileName) => GpExportChoice.Cancel;
        public ReplaceFileChoice AskReplaceFullCopy(string fileName) => ReplaceFileChoice.Cancel;
    }
}
