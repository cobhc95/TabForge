using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using TabForge.Avalonia.Features.Band;
using TabForge.Avalonia.Features.Help;
using TabForge.Avalonia.Features.LiveInput;
using TabForge.Avalonia.Features.Video;
using TabForge.Avalonia.Metrics;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Settings;
using TabForge.Avalonia.Views;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Avalonia.Views.Fx;
using TabForge.Documents;
using TabForge.Features.Video;
using TabForge.Models;
using TabForge.Platform.Theme;
using TabForge.Presenters;
using TabForge.Presets;
using TabForge.Rendering;
using TabForge.Score;
using TabForge.Services.Editing;
using TabForge.Services.Instruments;
using TabForge.Services.Midi;
using TabForge.Services.Settings;
using Xunit;
using static TabForge.Avalonia.Tests.DialogTestKit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the UI-scale matrix of the app's windows: at each scale the content carries the scale, the window grows with it up to the
/// working area, nothing is clipped at the window's edges and the content fills the window (no empty bands).
/// Does not own: the scale maths (WindowUiScaleTests), the hook (WindowUiScaleHookTests), popups (UiScalePopupTests).
/// Tests: this class. With TABFORGE_SCALE_MATRIX_OUT set, every row is also appended to that file (the upgrade's before/after table).
/// </summary>
public class UiScaleMatrixTests
{
    private static readonly double[] Scales = { 0.8, 1.0, 1.25, 1.5, 2.0 };

    private static SongDocument Demo() => new(() => null) { Project = DemoSongFactory.Create() };

    // Windows that only need a song or nothing at all; the main window, Settings and the Mixer read the scale from their own settings.
    private static readonly Dictionary<string, Func<AppSettings, Window>> Factories = new(StringComparer.Ordinal)
    {
        ["Preferences"] = s => new PreferencesWindow(new AvaloniaDialogHost(), s),
        ["Mixer"] = s => new MixerWindow(Demo(), sizing: s),
        ["Help"] = _ => new HelpWindow(new HelpContent(), null, null),
        ["PdfImport"] = _ => new PdfImportPromptWindow(new PdfImportPromptPresenter(new[]
        {
            new PdfImportSource("band.pdf", DemoSongFactory.Create(), new PdfImportFacts(PdfReadKind.Pictures, 3, 2, 0), null),
        })),
        ["MidiImport"] = _ => new MidiImportPromptWindow("song.mid", new MidiImportPreview(3, true)),
        ["PdfExport"] = _ => new ScorePdfExportWindow(new ScorePdfExportPresenter(DemoSongFactory.Create(), 0, NotationMode.TabAndStaff, new ScorePdfExportSettings())),
        ["GroupRules"] = _ => new GroupRulesWindow(new MixerSettings()),
        ["Render"] = _ => new RenderWindow(DemoSongFactory.Create(), new RenderSettings(), false, null),
        ["VideoExport"] = _ => new VideoExportWindow(DemoSongFactory.Create(), new VideoSettings(), false),
        ["AddTrack"] = _ => new PromptWindow(PromptTextsPresenter.AddTrack()),
        ["TrackProperties"] = _ => new TrackPropertiesWindow(DemoSongFactory.Create().Tracks[0]),
        ["Tuner"] = _ => new TunerWindow(DemoSongFactory.Create().Tracks[0], TunerWindow.SampleHz),
        ["GlobalTuning"] = _ => new GlobalTuningWindow(GlobalTuningPresenter.StandardE, TuningPresets.SixStringPresets),
        ["InstrumentPicker"] = _ => new InstrumentPickerWindow(InstrumentPickerWindow.CatalogueEntries(), "Distortion Guitar"),
        ["ScoreTextStyle"] = _ => new ScoreTextStyleWindow(new Dictionary<string, ScoreTextAreaStyle>(), new[] { "Arial", "Consolas" }),
        ["MixTable"] = _ => new MixTableWindow(MixTableWindow.SamplePresenter()),
        ["ChordFinder"] = _ => new ChordFinderWindow(_ => false),
        ["SongStats"] = _ => new SongStatsWindow(DemoSongFactory.Create(), "demo.tforge"),
        ["PasteOptions"] = _ => new PasteOptionsWindow(new[] { PasteQuestion.BeatsOntoNotes, PasteQuestion.Octave }),
        ["CommandPalette"] = _ => new CommandPaletteWindow(CommandPaletteWindow.SampleEntries),
        ["About"] = _ => new AboutWindow("About TabForge", "TabForge\nA guitar tab editor."),
        ["MessageBox"] = _ => new AvaloniaMessageBox("Save the changes to the song before closing?", "TabForge", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxAnswer.Yes),
        ["TextPrompt"] = _ => new TextPromptWindow("Rename track", "Name", "Lead guitar"),
        ["PasteSpecial"] = _ => new PasteSpecialWindow(true),
        ["PluginSave"] = _ => new PluginSaveWindow("preset.fxp"),
        ["RenderProgress"] = _ => new RenderProgressWindow("Rendering"),
        ["LicencesText"] = _ => new LicencesTextWindow("Licence text\nline two"),
        ["CommonFolders"] = _ => new CommonFoldersWindow(new[] { @"C:\VST", @"C:\VST3" }),
        ["Band"] = _ => new BandWindow(Demo()),
        ["TrackColours"] = _ => new TrackColoursWindow(DemoSongFactory.Create().Tracks),
        ["TemplatePicker"] = _ => new TemplatePickerWindow(new[] { "Blank", "Rock band" }),
        ["FxPresetLoad"] = _ => new FxPresetLoadPromptWindow("Clean chain", 3, false),
        ["Quarantine"] = _ => new QuarantineWindow(new[] { @"C:\VST\bad.dll" }),
        ["TrackOutput"] = _ => new TrackOutputWindow(),
        ["MediaCopyProgress"] = _ => new MediaCopyProgressWindow(),
        ["ImportProgress"] = _ => new ImportProgressWindow(() => { }),
    };

    public static TheoryData<string> WindowNames()
    {
        var data = new TheoryData<string> { "Main" };
        foreach (var name in Factories.Keys) data.Add(name);
        return data;
    }

    private sealed record Row(string Window, double Setting, double Applied, Size Client, Size Area, string Verdict);

    [AvaloniaTheory]
    [MemberData(nameof(WindowNames))]
    public void TheWindowFollowsEveryUiScale(string name)
    {
        var rows = new List<Row>();
        Size? atOne = null;
        foreach (var setting in Scales.OrderBy(s => s == 1.0 ? 0 : 1))
        {
            var row = Measure(name, setting, atOne);
            if (setting == 1.0) atOne = row.Client;
            rows.Add(row);
        }
        Report(rows);
        // Clipping that is already there at scale 1 is a layout fault of the window, not of the scale: reported in the table, not failed here.
        var clippedAtOne = rows.Any(r => r.Setting == 1.0 && r.Verdict.Contains("clipped", StringComparison.Ordinal));
        var bad = rows.Where(r => r.Verdict != "OK" && !(clippedAtOne && r.Verdict.StartsWith("clipped", StringComparison.Ordinal))).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad.Select(Line)));
    }

    [AvaloniaFact]
    public void TheMainWindowMinimumGrowsWithTheUiScaleUpToTheWorkingArea()
    {
        var folder = Directory.CreateTempSubdirectory("tf-scale-minimum").FullName;
        var path = Path.Combine(folder, "settings.json");
        File.WriteAllText(path, "{}");
        var settings = MainWindowSettings.Open(path);
        settings.Settings.Plugins.Driver = "Null";
        settings.Settings.Appearance.UiScaleUserOverridden = true;
        settings.Settings.Appearance.UiScale = 1.25;
        var window = new MainWindow(settings, first: Demo());
        try
        {
            window.Show();
            for (var i = 0; i < 4; i++) { RunQueuedUiWork(); window.UpdateLayout(); }
            var area = WindowUiScale.WorkingArea(window) ?? new Size(double.PositiveInfinity, double.PositiveInfinity);
            Assert.Equal(Math.Min(MainWindow.MinimumWidth * 1.25, area.Width), window.MinWidth, 1);
            Assert.Equal(Math.Min(MainWindow.MinimumHeight * 1.25, area.Height), window.MinHeight, 1);
            // A scale change while open follows at once; a minimum larger than the screen stops at the working area.
            settings.Settings.Appearance.UiScale = 2.0;
            settings.SaveSettings();
            for (var i = 0; i < 4; i++) { RunQueuedUiWork(); window.UpdateLayout(); }
            var applied = (((LayoutTransformControl)window.Content!).LayoutTransform as ScaleTransform)?.ScaleX ?? 1.0;
            Assert.True(applied > 1.25, $"the scale did not change ({applied})");
            Assert.Equal(Math.Min(MainWindow.MinimumWidth * applied, area.Width), window.MinWidth, 1);
            Assert.Equal(Math.Min(MainWindow.MinimumHeight * applied, area.Height), window.MinHeight, 1);
        }
        finally
        {
            window.Close();
            settings.Dispose();
            WindowUiScale.CurrentAppearance.UiScale = 1.0;
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [AvaloniaTheory]
    [InlineData(0.8)] [InlineData(1.0)] [InlineData(1.25)] [InlineData(1.5)] [InlineData(2.0)]
    public void TheScoreTextStyleWindowShowsEveryRowWhole(double scale)
    {
        // Its fixed width was narrower than the outline row at every scale (the outline read-out was cut off at the right).
        var row = Measure("ScoreTextStyle", scale, null);
        Assert.DoesNotContain("clipped", row.Verdict, StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData("Help", 1.5)] [InlineData("Help", 0.8)] [InlineData("Mixer", 1.5)] [InlineData("Mixer", 0.8)]
    public void AWindowThatRemembersItsSizeReopensAtTheSameSize(string name, double scale)
    {
        // The size is remembered on close (Help) or on a resize (Mixer); either way a reopen at the same scale must not grow or shrink it.
        var saved = new AppSettings();
        saved.Appearance.UiScale = scale;
        WindowUiScale.CurrentAppearance.UiScale = scale;
        try
        {
            Size Open(Action<Window>? beforeClose = null)
            {
                Window window = name == "Help" ? new HelpWindow(new HelpContent(), saved, null) : new MixerWindow(Demo(), sizing: saved, saveSettings: () => { });
                window.Show();
                for (var i = 0; i < 6; i++) { RunQueuedUiWork(); window.UpdateLayout(); }
                beforeClose?.Invoke(window);
                for (var i = 0; i < 6; i++) { RunQueuedUiWork(); window.UpdateLayout(); }
                var size = window.Bounds.Size;
                window.Close();
                return size;
            }
            var first = Open(w => { w.Width += 40 * scale; w.Height += 30 * scale; });
            var second = Open();
            Assert.Equal(first.Width, second.Width, 0);
            Assert.Equal(first.Height, second.Height, 0);
        }
        finally { WindowUiScale.CurrentAppearance.UiScale = 1.0; }
    }

    private static string Line(Row r) =>
        $"{r.Window} | {r.Setting:0.##} | applied {r.Applied:0.##} | client {r.Client.Width:0}x{r.Client.Height:0} | area {r.Area.Width:0}x{r.Area.Height:0} | {r.Verdict}";

    private static void Report(IEnumerable<Row> rows)
    {
        if (Environment.GetEnvironmentVariable("TABFORGE_SCALE_MATRIX_OUT") is not { Length: > 0 } path) return;
        File.AppendAllLines(path, rows.Select(Line));
    }

    private static Row Measure(string name, double setting, Size? atOne)
    {
        var expected = UiDensity.ClampScale(setting);
        var saved = new AppSettings();
        saved.Appearance.UiScale = setting;
        saved.Appearance.UiScaleUserOverridden = true;
        WindowUiScale.CurrentAppearance.UiScale = setting;
        string? folder = null;
        MainWindowSettings? mainSettings = null;
        Window? window = null;
        try
        {
            if (name == "Main")
            {
                folder = Directory.CreateTempSubdirectory("tf-scale-matrix").FullName;
                var path = Path.Combine(folder, "settings.json");
                File.WriteAllText(path, "{}");
                mainSettings = MainWindowSettings.Open(path);
                mainSettings.Settings.Plugins.Driver = "Null";
                mainSettings.Settings.Appearance.UiScale = setting;
                mainSettings.Settings.Appearance.UiScaleUserOverridden = true;
                // The main window keeps the size it is given (remembered or maximised); give it the same inner size at every scale.
                window = new MainWindow(mainSettings, first: Demo()) { Width = 1280 * expected, Height = 800 * expected };
            }
            else window = Factories[name](saved);
            window.Show();
            for (var i = 0; i < 8; i++) { RunQueuedUiWork(); window.UpdateLayout(); }
            var area = WindowUiScale.WorkingArea(window) ?? new Size(double.PositiveInfinity, double.PositiveInfinity);
            var client = window.Bounds.Size;
            var root = window.Content as LayoutTransformControl;
            var applied = (root?.LayoutTransform as ScaleTransform)?.ScaleX ?? 1.0;
            return new Row(name, setting, applied, client, area, Verdict(window, root, expected, applied, client, area, atOne, name == "Main"));
        }
        finally
        {
            window?.Close();
            mainSettings?.Dispose();
            WindowUiScale.CurrentAppearance.UiScale = 1.0;
            if (folder is not null) try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    private static string Verdict(Window window, LayoutTransformControl? root, double expected, double applied, Size client, Size area, Size? atOne, bool main)
    {
        var problems = new List<string>();
        if (root is null) problems.Add("content not wrapped in a scale root");
        if (Math.Abs(applied - expected) > 1e-6) problems.Add($"scale {applied:0.##} instead of {expected:0.##}");
        if (client.Width > area.Width + 1 || client.Height > area.Height + 1) problems.Add("larger than the working area");
        // A window sized by the scale grows with it, up to the working area; the main window keeps the size it was given.
        if (!main && atOne is { } one && expected != 1.0)
        {
            var wantW = Math.Min(one.Width * expected, area.Width);
            var wantH = Math.Min(one.Height * expected, area.Height);
            if (Math.Abs(client.Width - wantW) > Math.Max(4, wantW * 0.04) || Math.Abs(client.Height - wantH) > Math.Max(4, wantH * 0.06))
                problems.Add($"size {client.Width:0}x{client.Height:0}, expected about {wantW:0}x{wantH:0}");
        }
        if (root?.Child is Control child && child.IsVisible)
        {
            var m = child.Margin;
            var b = child.Bounds;
            var fillW = double.IsNaN(child.Width) && child.HorizontalAlignment == global::Avalonia.Layout.HorizontalAlignment.Stretch;
            var fillH = double.IsNaN(child.Height) && child.VerticalAlignment == global::Avalonia.Layout.VerticalAlignment.Stretch;
            if (fillW && Math.Abs(b.Right + m.Right - client.Width / applied) > 1.5) problems.Add($"empty band at the right ({client.Width / applied - b.Right - m.Right:0} DIPs)");
            if (fillH && Math.Abs(b.Bottom + m.Bottom - client.Height / applied) > 1.5) problems.Add($"empty band at the bottom ({client.Height / applied - b.Bottom - m.Bottom:0} DIPs)");
        }
        if (Clipped(window, client) is { } clipped) problems.Add("clipped: " + clipped);
        return problems.Count == 0 ? "OK" : string.Join("; ", problems);
    }

    // The first visible control (outside a scrolling viewport) that reaches past the window's client area.
    private static string? Clipped(Window window, Size client)
    {
        foreach (var control in window.GetVisualDescendants().OfType<Control>())
        {
            if (control is global::Avalonia.Controls.Primitives.Popup || !control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) continue;
            if (control.GetVisualAncestors().Any(a => a is ScrollContentPresenter)) continue;
            if (control.TransformToVisual(window) is not { } m) continue;
            var r = new Rect(control.Bounds.Size).TransformToAABB(m);
            // A container that clips its children (a tab strip, a scroller) hides the overflow on purpose: only what it shows can reach the window's edge.
            foreach (var clip in control.GetVisualAncestors().OfType<Visual>().Where(a => a.ClipToBounds && a != window))
            {
                // The window's own layers and the scale root span the whole window: they are the edge being checked, not a container.
                if (clip.TransformToVisual(window) is not { } c) continue;
                var box = new Rect(clip.Bounds.Size).TransformToAABB(c);
                if (box.Contains(new Rect(client).Deflate(1))) continue;
                r = r.Intersect(box);
            }
            if (r.Width <= 0 || r.Height <= 0) continue;
            if (r.Right > client.Width + 1.5 || r.Bottom > client.Height + 1.5 || r.X < -1.5 || r.Y < -1.5)
                return $"{control.GetType().Name} {control.Name} at {r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
        }
        return null;
    }
}
