using TabForge.Avalonia.Features.LiveInput;
using TabForge.Avalonia.Features.Video;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Capture;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Rendering;
using TabForge.Score;
using TabForge.Features.Video;
using TabForge.Services.Editing;
using TabForge.Services.Instruments;
using TabForge.Services.Settings;
using TabForge.Services.Midi;
using TabForge.Services.Project;

namespace TabForge.Avalonia.Capture;

// Owns: the tool windows a script can open by name, each with the demo song or default settings and its default size (DIPs).
// Does not own: opening, placing and closing them (ToolSteps), windows that need a real plug-in (see CaptureSteps notes in tools/capture).
// Tests: TabForge.Avalonia.Tests.CaptureSessionTests.
internal sealed class ToolWindowCatalog(CaptureSession session)
{
    private readonly Dictionary<string, Func<CaptureStep, Window>> _windows = new(StringComparer.Ordinal)
    {
        ["Mixer"] = (_ => new MixerWindow(session.Document)),
        ["GroupRules"] = (_ => new GroupRulesWindow(new MixerSettings())),
        ["Render"] = (_ => new RenderWindow(session.Document.Project, new RenderSettings(), false, null)),
        ["VideoExport"] = (_ => new VideoExportWindow(session.Document.Project, new VideoSettings(), false)),
        ["AddTrack"] = (_ => new PromptWindow(PromptTextsPresenter.AddTrack())),
        ["TrackProperties"] = (s => new TrackPropertiesWindow(session.Document.Project.Tracks[s.Option("track", 0)])),
        ["Tuner"] = (s => new TunerWindow(session.Document.Project.Tracks[s.Option("track", 0)], TunerWindow.SampleHz)),
        ["GlobalTuning"] = (_ => new GlobalTuningWindow(GlobalTuningPresenter.StandardE, TuningPresets.SixStringPresets)),
        ["InstrumentPicker"] = (s => new InstrumentPickerWindow(InstrumentPickerWindow.CatalogueEntries(), s.Option("current", "Distortion Guitar")!)),
        ["ScoreTextStyle"] = (_ => new ScoreTextStyleWindow(new Dictionary<string, ScoreTextAreaStyle>(), new[] { "Arial", "Consolas" })),
        ["MixTable"] = (_ => new MixTableWindow(MixTableWindow.SamplePresenter())),
        ["ChordFinder"] = (_ => new ChordFinderWindow(_ => false)),
        ["SongStats"] = (_ => new SongStatsWindow(session.Document.Project, "demo.tforge")),
        ["PasteOptions"] = (_ => new PasteOptionsWindow(new[] { PasteQuestion.BeatsOntoNotes, PasteQuestion.Octave })),
        ["Preferences"] = (s => Preferences(s)),
        ["CommandPalette"] = (s => CommandPalette(s)),
        ["PdfImport"] = (_ => new PdfImportPromptWindow(PdfImportSample(session.Document.Project))),
        ["MidiImport"] = (_ => new MidiImportPromptWindow("Ashen Meridian.mid", new MidiImportPreview(session.Document.Project.Tracks.Count, true))),
        ["PdfExport"] = (_ => new ScorePdfExportWindow(new ScorePdfExportPresenter(session.Document.Project, 0, NotationMode.TabAndStaff, new ScorePdfExportSettings()),
            options => ScorePdfExport.Preview(session.Document, new AppSettings(), options,
                DialogMetrics.PdfPreviewWidth * DialogMetrics.PdfPreviewDensity / ScorePdfPagination.PageWidthPoints))),
    };

    /// <summary>The names a script can open.</summary>
    public IEnumerable<string> Names => _windows.Keys;

    /// <summary>Builds the named window at its default size (the step's "size" option overrides it); not shown.</summary>
    public Window Build(string name, CaptureStep step)
    {
        if (!_windows.TryGetValue(name, out var entry)) throw new InvalidOperationException($"No tool window named \"{name}\". Known: {string.Join(", ", Names)}.");
        var window = entry(step);
        var (across, down) = CaptureMetrics.ToolSize(name);
        var size = step.NumbersOption("size");
        // The sizes are the shot's inner DIPs; a ui-scale step grows the window by the scale, as the app's window hook does.
        var scale = TabForge.Platform.Theme.UiDensity.ClampScale(Metrics.WindowUiScale.CurrentAppearance.UiScale);
        window.Width = (size?[0] ?? across) * scale;
        window.Height = (size?[1] ?? down) * scale;
        return window;
    }

    private static PreferencesWindow Preferences(CaptureStep step)
    {
        var window = new PreferencesWindow(new AvaloniaDialogHost(), new AppSettings());
        window.ShowPage(step.Option("page", SettingsCatalog.Appearance)!);
        if (step.Option("search") is { } query) window.Search(query);
        return window;
    }

    // Three files as the Import PDF window shows them: the demo song's guitars as a Guitar Pro PDF, its bass and drums read from page pictures
    // (with bars to check), and the whole song from a TabForge PDF that carries it.
    private static PdfImportPromptPresenter PdfImportSample(SongProject demo)
    {
        SongProject Part(Func<TrackModel, bool> keep)
        {
            var copy = ProjectService.RestorePersistedBytes(ProjectService.PersistBytes(demo));
            copy.Tracks = copy.Tracks.Where(keep).ToList();
            return copy;
        }
        var title = demo.Title;
        return new PdfImportPromptPresenter(new[]
        {
            new PdfImportSource($"{title} - guitars.pdf", Part(t => t.Kind == TrackKind.Guitar), new PdfImportFacts(PdfReadKind.Vector, 6, 0, 0), null),
            new PdfImportSource($"{title} - rhythm section scan.pdf", Part(t => t.Kind is TrackKind.Bass or TrackKind.Drums), new PdfImportFacts(PdfReadKind.Pictures, 4, 3, 0), null),
        });
    }

    private static CommandPaletteWindow CommandPalette(CaptureStep step)
    {
        var window = new CommandPaletteWindow(CommandPaletteWindow.SampleEntries);
        if (step.Option("text") is { } text)
            window.GetLogicalDescendants().OfType<TextBox>().Single(t => global::Avalonia.Automation.AutomationProperties.GetName(t) == "Search commands").Text = text;
        return window;
    }
}
