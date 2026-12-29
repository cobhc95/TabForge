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
using TabForge.Features.DrumsToTab;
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

// Owns: File > Open / Open in new tab (the open dialog, then DocumentController.Open for .tforge and Guitar Pro files, each result a new tab), File >
//   Import > PDF or picture, File > Import > Audio to drum tab
//   (several files read one by one in the import worker under the import progress window, their notation read with the MIDI import's fingering and
//   tuning settings, then the Import PDF prompt, where a PDF's TabForge song can be swapped for its printed pages, then a new song or the open song),
//   File > Import > MIDI and a MIDI file opened any way (the Import MIDI question with its fingering and tuning, or the remembered choice, then the worker import),
//   File > Export MIDI, File > Export ASCII tab and File > Export MusicXML (the save dialog, then the Core exporter of that format), File > New from
//   template (the template picker, then UserTemplates.Create as an
//   untitled tab) and File > Save as template (the name prompt, then UserTemplates.Save) of the Avalonia window; a failure is reported and opens nothing.
// Does not own: reading the files (DocumentController, GuitarProImporter, ProjectService), writing MIDI (MidiExportService), the template list and
//   files (UserTemplates), the dialogs (IFileDialogs, TemplatePickerWindow, TextPromptWindow, ImportProgressWindow), the tabs (MainWindowTabs), saving (MainWindowSaving).
//   There is no recent-files list in the settings to open from.
// Tests: TabForge.Avalonia.Tests.MainWindowDocumentsTests, TabForge.Avalonia.Tests.MainWindowMenuTests.EveryMenuTableCommandIsHandledOrDisabled,
//   TabForge.Avalonia.Tests.MidiImportOptionsTests, TabForge.Avalonia.Tests.ImportProgressWindowTests.
/// <summary>The window's open, export and template commands. UI thread only.</summary>
public sealed class MainWindowFile
{
    private const string DefaultTemplateName = "My template";
    private const string SaveTemplateTitle = "Save as template";
    private const string SaveTemplateLabel = "Template name";

    /// <summary>The ids of the commands this class handles (File > New from template, File > Save as template, File > Import > PDF and MIDI, File > Export ASCII tab and
    /// File > Export MusicXML).</summary>
    public static readonly IReadOnlyList<string> Commands =
        new[] { CommandIds.File.NewFromTemplate, "File.SaveAsTemplate", "File.ImportPdf", "File.ImportMidi", "File.ImportDrums", "File.ExportAscii", "File.ExportMusicXml" };

    private readonly ScoreOpenFlow _scores = new(new DocumentController());

    /// <summary>The open flow (tests watch the import contexts it makes).</summary>
    internal ScoreOpenFlow Scores => _scores;
    private readonly IFileDialogs _dialogs;
    private readonly object? _owner;
    private readonly MainWindowTabs _tabs;
    private readonly Action<string> _report;
    private readonly Func<TabSettings?>? _tabSettings;
    private readonly Action? _saveSettings;
    private readonly Func<string, MidiImportPreview, Task<MidiImportAnswer?>>? _askMidi;
    private readonly Func<PdfImportPromptPresenter, Func<System.Threading.CancellationToken, Task<IReadOnlyList<PdfImportSource>>>, Task<PdfImportPlan?>>? _askPdf;
    private bool _opening;
    internal RecentScores Recent { get; init; } = new();
    internal Task<bool> OpenRecent(string path) => OpenPath(path, _tabs.OpenReplacesActive);

    /// <param name="dialogs">Asks which files to open and where to export.</param>
    /// <param name="owner">The window the dialogs belong to.</param>
    /// <param name="report">Shows the outcome or the failure to the person.</param>
    /// <param name="tabSettings">The Tabs settings (the remembered MIDI import mode); null: always ask.</param>
    /// <param name="saveSettings">Stores the settings after "Remember my choice".</param>
    /// <param name="askMidi">Shows the Import MIDI question; null = the app's window over the owner.</param>
    /// <param name="askPdf">Shows the Import PDF prompt (the presenter and the Add PDFs… reader); null = the app's window over the owner.</param>
    public MainWindowFile(IFileDialogs dialogs, object? owner, MainWindowTabs tabs, Action<string> report,
        Func<TabSettings?>? tabSettings = null, Action? saveSettings = null, Func<string, MidiImportPreview, Task<MidiImportAnswer?>>? askMidi = null,
        Func<PdfImportPromptPresenter, Func<System.Threading.CancellationToken, Task<IReadOnlyList<PdfImportSource>>>, Task<PdfImportPlan?>>? askPdf = null)
    {
        ReadPdf = (path, cancel) => _scores.OpenAsync(path, PdfOptions(), cancel);
        ReadPdfPages = (path, cancel) => _scores.OpenAsync(path, PdfOptions(), cancel, pdfPages: true);
        _askPdf = askPdf;
        _tabSettings = tabSettings;
        _saveSettings = saveSettings;
        _askMidi = askMidi;
        _dialogs = dialogs;
        _owner = owner;
        _tabs = tabs;
        _report = report;
    }

    /// <summary>Reads one PDF or picture (the import worker; tests put a slow or failing reader here).</summary>
    internal Func<string, System.Threading.CancellationToken, Task<OpenedScore>> ReadPdf { get; set; }

    /// <summary>Reads one PDF again from its printed pages, ignoring the TabForge song it carries (Import PDF's "Read the printed pages instead").</summary>
    internal Func<string, System.Threading.CancellationToken, Task<OpenedScore>> ReadPdfPages { get; set; }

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

    /// <summary>File > Import > MIDI: asks for MIDI files and opens each through the Import MIDI question, as File > Open does for a .mid file: the first
    /// takes the shown tab when the open-in-current-tab setting is on (the unsaved-changes question first), the rest open in new tabs.</summary>
    public Task ImportMidi() => PickAndOpen(new FileDialogOptions
    {
        Key = TabForge.Services.Settings.DialogKeys.ProjectOpen, Title = MidiImportPromptPresenter.PickerTitle, Filter = MidiImportPromptPresenter.FileFilter, Multiselect = true,
    }, () => _tabs.OpenReplacesActive);

    /// <summary>File > Import > PDF or picture: asks for tab PDFs or pictures (PNG, JPEG), reads each in the import worker, then shows them all in
    /// the Import PDF prompt; the chosen tracks go into the open song (one undo step) or become a new song, shown in the current tab when the open-in-current-tab
    /// setting is on (as File > Open), else in a new tab. Every file's review list arrives as the
    /// import notice under its file name.</summary>
    public async Task ImportPdf()
    {
        if (_opening) return;
        _opening = true;
        try
        {
            var sources = await PickAndReadPdfs(default);
            if (sources.Count == 0) return;
            var open = HasContent(_tabs.Active) ? _tabs.Active : null;
            var presenter = new PdfImportPromptPresenter(sources, open?.Project.Title, open?.Project.Tracks.Select(t => t.Name).ToList());
            var plan = await (_askPdf?.Invoke(presenter, PickAndReadPdfs) ?? PdfImportPromptWindow.AskAsync(_owner as Window, presenter, PickAndReadPdfs, ReadPrintedPages));
            if (plan is null || plan.Picks.Count == 0) return;
            var notes = new List<string>();
            if (plan.IntoOpenSong && open is not null) PdfImportMerge.IntoSong(open, plan, notes);
            else
            {
                var merged = PdfImportMerge.NewSong(plan, notes);
                ProjectValidator.Validate(merged);
                merged.IsDirty = false;
                var song = new SongDocument(() => null) { Project = merged, ImportSourcePath = plan.Picks[0].Source.Path };
                song.IsNew = true;
                song.Media.SetSourceDirectory(Path.GetDirectoryName(plan.Picks[0].Source.Path));
                song.MarkClean();
                if (!_tabs.OpenReplacesActive) _tabs.Open(song);
                else if (!await _tabs.ReplaceActive(song)) return;   // the person kept the shown song: nothing is imported
            }
            if (PdfImportMerge.Notice(plan, notes) is { } notice) _report("Imported: " + notice);
            IdleCollection.After(Busy);
        }
        catch (Exception ex)
        {
            // Menu/key commands do not await this task; a failure is reported here and nothing changes.
            _report.Error("Could not import: " + ex.Message);
        }
        finally { _opening = false; }
    }

    /// <summary>File > Import > Audio to drum tab: the Audio to drum tab window (drop or browse a recording, the analysis, the preview, how it lands);
    /// its import goes into the shown song as one undo step.</summary>
    public async Task ImportDrums()
    {
        if (_opening) return;
        _opening = true;
        try
        {
            var song = _tabs.Active;
            var result = await DrumsToTabWindow.AskAsync(_owner as Window, async () =>
                (await _dialogs.OpenFilesAsync(new FileDialogOptions
                {
                    Key = TabForge.Services.Settings.DialogKeys.AudioImport, Title = DrumsToTabWindow.TitleText,
                    Filter = "Audio files|" + string.Join(";", DrumTranscriber.Extensions.Select(e => "*" + e)),
                }, _owner))?.FirstOrDefault(),
                (file, cancel) => Task.Run(() =>
                {
                    if (FilePathBoundary.RefusalReason(file) is { } refusal) throw new IOException(refusal);
                    return DrumTranscriber.Read(file, cancel);
                }, cancel),
                (recording, fullSong, method, progress, cancel) => Task.Run(() => DrumTranscriber.Analyse(recording, fullSong, progress, cancel, method), cancel),
                song.Project);
            if (result is null) return;
            if (!DrumImport.Apply(song, result.Found, result.Options)) return;
            var f = result.Found;
            _report($"Imported drums: {f.Notes.Count:N0} hits in {f.Bars} bars, {Math.Round(f.Bpm)} BPM, {f.BeatsPerBar}/4");
        }
        catch (Exception ex) { _report.Error("Could not import drums: " + ex.Message); }
        finally { _opening = false; }
    }

    private static FileDialogOptions PdfDialog() => new()
    {
        Key = TabForge.Services.Settings.DialogKeys.ProjectOpen, Title = "Import PDF or picture", Filter = PdfImportPromptPresenter.FileFilter, Multiselect = true,
    };

    /// <summary>Asks for PDFs or pictures and reads each in the import worker, one after another, under the import progress window (file n of m,
    /// elapsed time, Cancel); a file that cannot be read is reported and left out. Empty when nothing was chosen, read, or Cancel was pressed
    /// (or <paramref name="stop"/>: the Import PDF prompt closing while its Add PDFs… reads).</summary>
    private async Task<IReadOnlyList<PdfImportSource>> PickAndReadPdfs(System.Threading.CancellationToken stop)
    {
        var chosen = await _dialogs.OpenFilesAsync(PdfDialog(), _owner);
        return chosen is null || chosen.Length == 0 ? Array.Empty<PdfImportSource>() : await ReadPdfs(chosen, ReadPdf, stop);
    }

    /// <summary>Reads <paramref name="path"/> again from its printed pages under the import progress window; null when it could not be read
    /// (reported) or was cancelled.</summary>
    private async Task<PdfImportSource?> ReadPrintedPages(string path, System.Threading.CancellationToken stop) =>
        (await ReadPdfs(new[] { path }, ReadPdfPages, stop)).FirstOrDefault();

    /// <summary>The fingering and tuning of a PDF's tracks read from notation: the stored MIDI import settings, as File > Import > MIDI uses them.</summary>
    private MidiImportOptions PdfOptions() => _tabSettings?.Invoke() is { } tabs
        ? new MidiImportOptions(MidiImportMode.Tab, MidiImportModes.Fingering(tabs.MidiImportFingering), MidiImportModes.Tuning(tabs.MidiImportTuning))
        : MidiImportOptions.Default;

    /// <summary>Reads each file with <paramref name="reader"/>, one after another, under the import progress window (see <see cref="PickAndReadPdfs"/>).</summary>
    private async Task<IReadOnlyList<PdfImportSource>> ReadPdfs(string[] chosen, Func<string, System.Threading.CancellationToken, Task<OpenedScore>> reader,
        System.Threading.CancellationToken stop)
    {
        var read = new List<PdfImportSource>();
        using var cancel = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(stop);
        var progress = new ImportProgressWindow(cancel.Cancel);
        progress.ShowOver(ProgressOwner());
        try
        {
            for (var i = 0; i < chosen.Length; i++)
            {
                var name = Path.GetFileName(chosen[i]);
                progress.Reading(name, i + 1, chosen.Length);
                try
                {
                    if (FilePathBoundary.RefusalReason(chosen[i]) is { } refusal) { _report.Error($"Could not open {name}: {refusal}."); continue; }
                    var opened = await reader(chosen[i], cancel.Token);
                    cancel.Token.ThrowIfCancellationRequested();
                    read.Add(new PdfImportSource(chosen[i], opened.Project, opened.Pdf, opened.Notice));
                }
                catch (OperationCanceledException) { _report("Import cancelled"); return Array.Empty<PdfImportSource>(); }
                catch (Exception ex) { _report.Error($"Could not open {name}: {ex.Message}"); }
            }
        }
        finally { await progress.Finish(); }
        return read;
    }

    /// <summary>The progress window's owner: the Import PDF prompt while its Add PDFs… reads (it is modal over the main window), else the main window.</summary>
    private Window? ProgressOwner()
    {
        var main = _owner as Window;
        return main?.OwnedWindows.OfType<PdfImportPromptWindow>().LastOrDefault(w => w.IsVisible) ?? main;
    }

    /// <summary>Whether a song is worth importing into: it has a note on any track, or it was saved.</summary>
    private static bool HasContent(SongDocument song) =>
        song.Path is not null || song.Project.Tracks.Any(t => t.Measures.Any(m => m.Cells.Any(c => c.Notes.Count > 0)));

    private async Task PickAndOpen(FileDialogOptions options, Func<bool> replaceActive)
    {
        // Key repeat can arrive while the picker is still resolving its start folder.
        if (_opening) return;
        _opening = true;
        try
        {
            var chosen = await _dialogs.OpenFilesAsync(options, _owner);
            if (chosen is null) return;
            // Open in current tab: the first file takes the shown tab, the rest open in new tabs (each replacing the one before kept only the last).
            for (var i = 0; i < chosen.Length; i++) await OpenPath(chosen[i], i == 0 && replaceActive());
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
            MidiImportOptions? midi = null;
            if (FileTypes.IsMidi(Path.GetExtension(path)))
            {
                if (await ChooseMidi(path) is not { } chosen) return false;   // cancelled: nothing is imported or changed
                midi = chosen;
            }
            var opened = await _scores.OpenAsync(path, midi);
            var song = new SongDocument(() => null) { Project = opened.Project, Path = opened.SessionPath, ImportSourcePath = opened.SessionPath is null ? opened.SourcePath : null };
            song.IsNew = opened.SessionPath is null;
            if (opened.SourcePath is not null) song.Media.SetSourceDirectory(Path.GetDirectoryName(opened.SourcePath));   // an imported song's relative media resolves beside the imported file
            song.MarkClean();
            if (replaceActive) { if (!await _tabs.ReplaceActive(song)) return false; }
            else _tabs.Open(song);
            Recent.Remember(path);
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

    /// <summary>The mode, fingering and tuning a MIDI file is imported with: the remembered mode with the stored fingering and tuning, else the answer
    /// to the question (all three stored when "Remember my choice" is ticked); null when cancelled.</summary>
    private async Task<MidiImportOptions?> ChooseMidi(string path)
    {
        var tabs = _tabSettings?.Invoke();
        var fingering = tabs is null ? MidiImportPromptPresenter.DefaultFingering : MidiImportModes.Fingering(tabs.MidiImportFingering);
        var tuning = tabs is null ? MidiImportPromptPresenter.DefaultTuning : MidiImportModes.Tuning(tabs.MidiImportTuning);
        if (MidiImportModes.Remembered(tabs?.MidiImportMode) is { } remembered) return new MidiImportOptions(remembered, fingering, tuning);
        var preview = await Task.Run(() => MidiImportPreview.Inspect(path));   // a damaged file throws here and is reported like any failed open
        var answer = await (_askMidi?.Invoke(path, preview) ?? MidiImportPromptWindow.AskAsync(_owner as Window, path, preview, fingering, tuning));
        if (answer is not { } picked) return null;
        if (picked.Remember && tabs is not null)
        {
            tabs.MidiImportMode = MidiImportModes.Store(picked.Mode);
            tabs.MidiImportFingering = MidiImportModes.Store(picked.Fingering);
            tabs.MidiImportTuning = MidiImportModes.Store(picked.Tuning);
            _saveSettings?.Invoke();
        }
        return picked.Options;
    }

    /// <summary>Asks for a .mid file and writes the shown song there.</summary>
    public Task ExportMidi()
    {
        var project = _tabs.Active.Project;
        return ExportTo(project, ExportDialog(TabForge.Services.Settings.DialogKeys.ExportMidi, "Export MIDI", "MIDI file (*.mid)|*.mid", ".mid", project.Title),
            "MIDI export failed", MidiExportService.Export);
    }

    /// <summary>File > Export ASCII tab: asks for a .txt file and writes the shown song's tablature there.</summary>
    public Task ExportAscii()
    {
        var project = _tabs.Active.Project;
        return ExportTo(project, ExportDialog(TabForge.Services.Settings.DialogKeys.ExportAscii, "Export ASCII tab", "Text (*.txt)|*.txt", ".txt", project.Title),
            "ASCII export failed", AsciiExportService.Export);
    }

    /// <summary>File > Export MusicXML: asks for a .musicxml file and writes the shown song there.</summary>
    public Task ExportMusicXml()
    {
        var project = _tabs.Active.Project;
        return ExportTo(project, ExportDialog(TabForge.Services.Settings.DialogKeys.ExportMusicXml, "Export MusicXML", "MusicXML (*.musicxml;*.xml)|*.musicxml;*.xml", ".musicxml", project.Title),
            "MusicXML export failed", MusicXmlExportService.Export);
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
