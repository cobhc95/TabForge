using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using TabForge.Audio.Contracts;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Documents;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Menus;
using TabForge.Services.Midi;
using TabForge.Services.Settings;
using TabForge.Services.Export;
using TabForge.Services.Files;
using TabForge.Services.Import;
using TabForge.Services.Project;

namespace TabForge.Avalonia;

// Owns: File > Open / Open in new tab (the open dialog, then DocumentController.Open for .tforge and Guitar Pro files, each result a new tab), File > Import > PDF (the same open with a PDF-only dialog),
//   File > Export MIDI, File > Export ASCII tab and File > Export MusicXML (the save dialog, then the Core exporter of that format), File > New from template (the template picker, then UserTemplates.Create as an
//   untitled tab) and File > Save as template (the name prompt, then UserTemplates.Save) of the Avalonia window; a failure is reported and opens nothing.
// Does not own: reading the files (DocumentController, GuitarProImporter, ProjectService), writing MIDI (MidiExportService), the template list and
//   files (UserTemplates), the dialogs (IFileDialogs, TemplatePickerWindow, TextPromptWindow), the tabs (MainWindowTabs), saving (MainWindowSaving).
//   There is no recent-files list in the settings to open from.
// Tests: TabForge.Avalonia.Tests.MainWindowDocumentsTests, TabForge.Avalonia.Tests.MainWindowMenuTests.EveryMenuTableCommandIsHandledOrDisabled.
/// <summary>The window's open, export and template commands. UI thread only.</summary>
public sealed class MainWindowFile
{
    private const string DefaultTemplateName = "My template";
    private const string SaveTemplateTitle = "Save as template";
    private const string SaveTemplateLabel = "Template name";

    /// <summary>The ids of the commands this class handles (File > New from template, File > Save as template, File > Import > PDF, File > Export ASCII tab and File > Export MusicXML).</summary>
    public static readonly IReadOnlyList<string> Commands = new[] { CommandIds.File.NewFromTemplate, "File.SaveAsTemplate", "File.ImportPdf", "File.ExportAscii", "File.ExportMusicXml" };

    private readonly ScoreOpenFlow _scores = new(new DocumentController());
    private readonly IFileDialogs _dialogs;
    private readonly object? _owner;
    private readonly MainWindowTabs _tabs;
    private readonly Action<string> _report;
    private readonly Func<TabSettings?>? _tabSettings;
    private readonly Action? _saveSettings;
    private readonly Func<string, MidiImportPreview, Task<MidiImportAnswer?>>? _askMidi;
    private bool _opening;

    /// <param name="dialogs">Asks which files to open and where to export.</param>
    /// <param name="owner">The window the dialogs belong to.</param>
    /// <param name="report">Shows the outcome or the failure to the person.</param>
    /// <param name="tabSettings">The Tabs settings (the remembered MIDI import mode); null: always ask.</param>
    /// <param name="saveSettings">Stores the settings after "Remember my choice".</param>
    /// <param name="askMidi">Shows the Import MIDI question; null = the app's window over the owner.</param>
    public MainWindowFile(IFileDialogs dialogs, object? owner, MainWindowTabs tabs, Action<string> report,
        Func<TabSettings?>? tabSettings = null, Action? saveSettings = null, Func<string, MidiImportPreview, Task<MidiImportAnswer?>>? askMidi = null)
    {
        _tabSettings = tabSettings;
        _saveSettings = saveSettings;
        _askMidi = askMidi;
        _dialogs = dialogs;
        _owner = owner;
        _tabs = tabs;
        _report = report;
    }

    /// <summary>True while anything plays, starts, records or exports (the window sets it); the collection after an open waits for none.</summary>
    internal Func<bool> Busy { get; set; } = static () => false;

    /// <summary>Asks for score files and opens each in order: in a new tab, or in place of the shown tab when the open-in-current-tab setting is on
    /// and <paramref name="inNewTab"/> is not set.</summary>
    public Task Open(bool inNewTab = false) => PickAndOpen(new FileDialogOptions
    {
        Key = TabForge.Services.Settings.DialogKeys.ProjectOpen, Title = "Open TabForge or .gp file",
        Filter = "Supported scores|*.tforge;*.gp3;*.gp4;*.gp5;*.gpx;*.gp;*.tg;*.musicxml;*.mxl;*.xml;*.mid;*.midi" +
            "|TabForge project (*.tforge)|*.tforge|GP files (*.gp3;*.gp4;*.gp5;*.gpx;*.gp)|*.gp3;*.gp4;*.gp5;*.gpx;*.gp" +
            "|TuxGuitar files (*.tg)|*.tg|MusicXML (*.musicxml;*.mxl;*.xml)|*.musicxml;*.mxl;*.xml|MIDI (*.mid;*.midi)|*.mid;*.midi",
        Multiselect = true,
    }, () => !inNewTab && _tabs.OpenReplacesActive);

    /// <summary>File > Import > PDF or picture: asks for tab PDFs or pictures (PNG, JPEG) and imports each into a new tab through the import worker; the review list arrives as the import notice.</summary>
    public Task ImportPdf() => PickAndOpen(new FileDialogOptions
    {
        Key = TabForge.Services.Settings.DialogKeys.ProjectOpen, Title = "Import PDF or picture", Filter = "Tab PDF or picture (*.pdf;*.png;*.jpg;*.jpeg)|*.pdf;*.png;*.jpg;*.jpeg", Multiselect = true,
    }, static () => false);

    private async Task PickAndOpen(FileDialogOptions options, Func<bool> replaceActive)
    {
        // Key repeat can arrive while the picker is still resolving its start folder.
        if (_opening) return;
        _opening = true;
        try
        {
            var chosen = await _dialogs.OpenFilesAsync(options, _owner);
            if (chosen is null) return;
            foreach (var path in chosen) await OpenPath(path, replaceActive());
        }
        catch (Exception ex)
        {
            // Menu/key commands do not await this task; picker failures must be reported here too.
            _report.Error("Could not open files: " + ex.Message);
        }
        finally { _opening = false; }
    }

    /// <summary>Opens one file in a new tab, or in place of the shown tab when <paramref name="replaceActive"/> is set; false when it could not be
    /// read (the reason is reported) or the person kept the shown song.</summary>
    public async Task<bool> OpenPath(string path, bool replaceActive = false)
    {
        if (FileTypes.IsTuxGuitarGtp(Path.GetExtension(path))) { _report.Error(GuitarProImporter.GtpNotSupportedMessage); return false; }
        try
        {
            if (FilePathBoundary.RefusalReason(path) is { } refusal)
            {
                _report.Error($"Could not open {Path.GetFileName(path)}: {refusal}.");
                return false;
            }
            var midiMode = MidiImportMode.Tab;
            if (FileTypes.IsMidi(Path.GetExtension(path)))
            {
                if (await ChooseMidiMode(path) is not { } chosen) return false;   // cancelled: nothing is imported or changed
                midiMode = chosen;
            }
            var opened = await _scores.OpenAsync(path, midiMode);
            var song = new SongDocument(() => null) { Project = opened.Project, Path = opened.SessionPath, ImportSourcePath = opened.SessionPath is null ? opened.SourcePath : null };
            song.IsNew = opened.SessionPath is null;
            if (opened.SourcePath is not null) song.Media.SetSourceDirectory(Path.GetDirectoryName(opened.SourcePath));   // an imported song's relative media resolves beside the imported file
            song.MarkClean();
            if (replaceActive) { if (!await _tabs.ReplaceActive(song)) return false; }
            else _tabs.Open(song);
            // The tab that appears is the confirmation; only a notice (a damaged file, merged duplicates) is worth a status line, and never the song's name.
            if (opened.Notice is { Length: > 0 } notice) _report((opened.ImportedFromGuitarPro ? "Imported: " : "Opened: ") + notice);
            // An open leaves far more garbage than song: once it has settled and nothing plays, one full collection hands the memory back.
            IdleCollection.After(Busy);
            return true;
        }
        catch (Exception ex)
        {
            // Reported, not swallowed: a bad file, a limit or a path rule leaves the open tabs as they were.
            _report.Error($"Could not open {Path.GetFileName(path)}: {ex.Message}");
            return false;
        }
    }

    /// <summary>The mode a MIDI file is imported with: the remembered one, else the answer to the question (stored when "Remember my choice" is ticked); null when cancelled.</summary>
    private async Task<MidiImportMode?> ChooseMidiMode(string path)
    {
        var tabs = _tabSettings?.Invoke();
        if (MidiImportModes.Remembered(tabs?.MidiImportMode) is { } remembered) return remembered;
        var preview = await Task.Run(() => MidiImportPreview.Inspect(path));   // a damaged file throws here and is reported like any failed open
        var answer = await (_askMidi?.Invoke(path, preview) ?? MidiImportPromptWindow.AskAsync(_owner as Window, path, preview));
        if (answer is not { } picked) return null;
        if (picked.Remember && tabs is not null) { tabs.MidiImportMode = MidiImportModes.Store(picked.Mode); _saveSettings?.Invoke(); }
        return picked.Mode;
    }

    /// <summary>Asks for a .mid file and writes the shown song there.</summary>
    public Task ExportMidi()
    {
        var project = _tabs.Active.Project;
        return ExportTo(project, ExportDialog(TabForge.Services.Settings.DialogKeys.ExportMidi, "Export MIDI", "MIDI file (*.mid)|*.mid", ".mid", project.Title), "MIDI export failed", MidiExportService.Export);
    }

    /// <summary>File > Export ASCII tab: asks for a .txt file and writes the shown song's tablature there.</summary>
    public Task ExportAscii()
    {
        var project = _tabs.Active.Project;
        return ExportTo(project, ExportDialog(TabForge.Services.Settings.DialogKeys.ExportAscii, "Export ASCII tab", "Text (*.txt)|*.txt", ".txt", project.Title), "ASCII export failed", AsciiExportService.Export);
    }

    /// <summary>File > Export MusicXML: asks for a .musicxml file and writes the shown song there.</summary>
    public Task ExportMusicXml()
    {
        var project = _tabs.Active.Project;
        return ExportTo(project, ExportDialog(TabForge.Services.Settings.DialogKeys.ExportMusicXml, "Export MusicXML", "MusicXML (*.musicxml;*.xml)|*.musicxml;*.xml", ".musicxml", project.Title), "MusicXML export failed", MusicXmlExportService.Export);
    }

    private static FileDialogOptions ExportDialog(string key, string title, string filter, string extension, string songTitle) =>
        new() { Key = key, Title = title, Filter = filter, DefaultExt = extension, AddExtension = true, FileName = SafeFileNames.SafeFileName(songTitle, "Untitled") };

    /// <summary>
    /// Shows the save dialog; when a path is chosen, copies the song here (the copy is cheap; edits made meanwhile cannot reach it), runs the
    /// write on a worker and reports the outcome or the failure back on this thread.
    /// </summary>
    private async Task ExportTo(TabForge.Models.SongProject project, FileDialogOptions options, string failurePrefix, Action<TabForge.Models.SongProject, string> write)
    {
        var path = await _dialogs.SaveFileAsync(options, _owner);
        if (path is null) return;
        try
        {
            var copy = TabForge.Playback.SongSnapshot.Take(project, new ProjectStateEncoder(ProjectStateEncoder.PlaybackParallelEncodeBars));
            await Task.Run(() => write(copy.Song, path));
            _report.Render("Exported " + Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            _report.Render(failurePrefix + ": " + ex.Message);
        }
    }

    /// <summary>File > New from template: asks for a starting point and opens it as an untitled, unsaved tab after the shown one.</summary>
    public async Task NewFromTemplate()
    {
        var names = UserTemplates.BuiltInNames.Concat(UserTemplates.List()).ToList();
        var name = await DialogLauncher.Ask<TemplatePickerWindow, string?>(OwnerWindow(), () => new TemplatePickerWindow(names));
        if (name is null) return;
        SongDocument song;
        try
        {
            song = new SongDocument(() => null) { Project = UserTemplates.Create(name), IsNew = true };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            _report.Error($"Could not open the template \"{name}\": {ex.Message}");
            return;
        }
        _tabs.Open(song);
        _report("Created template: " + name);
    }

    /// <summary>File > Save as template: asks for a name and stores a copy of the shown song's setup in the templates folder.</summary>
    public async Task SaveAsTemplate()
    {
        var project = _tabs.Active.Project;
        var suggested = string.IsNullOrWhiteSpace(project.Title) ? DefaultTemplateName : project.Title;
        var typed = await DialogLauncher.Ask<TextPromptWindow, string?>(OwnerWindow(), () => new TextPromptWindow(SaveTemplateTitle, SaveTemplateLabel, suggested));
        if (UserTemplates.CleanName(typed) is null) return;
        try
        {
            var stored = UserTemplates.Save(typed!, project);
            _report($"Saved template \"{stored}\" (File > New from template)");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            _report.Error("Could not save the template: " + ex.Message);
        }
    }

    private Window OwnerWindow() => _owner as Window ?? throw new InvalidOperationException("The template dialogs need the window that owns them.");
}
