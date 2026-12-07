using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Avalonia.Views;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Services.Import;
using TabForge.Services.Midi;
using TabForge.Services.Settings;
using Xunit;
using static TabForge.Avalonia.Tests.TestUi;

namespace TabForge.Avalonia.Tests;

// Owns: the tab options of a MIDI import: the "Strings and frets" and "Tuning" rows of the Import MIDI question (their words and defaults, the box
//   disabled while MIDI tracks are chosen), remembering them with the mode, their Settings rows, File > Import > MIDI, and the options reaching the import context.
// Does not own: the mode question itself (MidiImportChoiceTests) or what the fingering engine and the tuning detection do (MidiFingeringTests and friends).
// Tests: MidiImportOptionsTests (this file).
public sealed class MidiImportOptionsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tf-midi-options-{Guid.NewGuid():N}");

    public MidiImportOptionsTests() => Directory.CreateDirectory(_folder);
    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    /// <summary>A one-track MIDI file: a guitar (program 29) playing four quarter notes.</summary>
    private string GuitarFile(string name = "guitar.mid")
    {
        var body = new List<byte> { 0, 0xC0, 29 };
        foreach (var pitch in new byte[] { 52, 55, 57, 59 }) body.AddRange(new byte[] { 0, 0x90, pitch, 90, 0x83, 0x60, 0x80, pitch, 0 });
        body.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
        var bytes = new List<byte>();
        bytes.AddRange("MThd"u8.ToArray());
        bytes.AddRange(new byte[] { 0, 0, 0, 6, 0, 0, 0, 1, 1, 0xE0 });
        bytes.AddRange("MTrk"u8.ToArray());
        bytes.AddRange(new byte[] { 0, 0, (byte)(body.Count >> 8), (byte)body.Count });
        bytes.AddRange(body);
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes.ToArray());
        return path;
    }

    private sealed class Dialogs : IFileDialogs
    {
        public string[]? Open;
        public FileDialogOptions? Asked;
        public string[]? OpenFiles(FileDialogOptions options, object? owner) { Asked = options; return Open; }
        public string? SaveFile(FileDialogOptions options, object? owner) => null;
        public string? OpenFile(FileDialogOptions options, object? owner) => null;
        public string? PickFolder(FileDialogOptions options, object? owner) => null;
        public string[]? PickFolders(FileDialogOptions options, object? owner) => null;
    }

    private sealed class Rig
    {
        public readonly TabSettings Tabs = new() { OpenInCurrentTab = false };
        public readonly Dialogs Picker = new();
        public readonly List<MidiImportPreview> Asked = new();
        public readonly ConcurrentQueue<ImportContext> Contexts = new();
        public MidiImportAnswer? Answer;
        public int Saved;
        public readonly MainWindowFile File;

        public Rig()
        {
            var songs = new MainWindowTabs(MainWindowTabs.NewSong(), _ => Task.FromResult(PromptButton.Cancel), _ => Task.FromResult(false), settings: new AppSettings { Tabs = Tabs });
            File = new MainWindowFile(Picker, null, songs, _ => { }, () => Tabs, () => Saved++, (_, preview) => { Asked.Add(preview); return Task.FromResult(Answer); });
            File.Scores.ContextMade = Contexts.Enqueue;
        }

        /// <summary>The MIDI options of the one import context made since the last call.</summary>
        public (MidiImportMode, MidiFingering, MidiTuning) Imported()
        {
            Assert.True(Contexts.TryDequeue(out var context));
            Assert.Empty(Contexts);
            return (context!.MidiMode, context.MidiFingering, context.MidiTuning);
        }
    }

    [Fact]
    public void TheWordsAndTheDefaultsAreThoseOfTheApprovedQuestion()
    {
        Assert.Equal("Strings and frets", MidiImportPromptPresenter.StringsCaption);
        Assert.Equal("Playable fingering", MidiImportPromptPresenter.PlayableText);
        Assert.Equal("Picks positions over the whole phrase, as a player would.", MidiImportPromptPresenter.PlayableHint);
        Assert.Equal("Lowest fret", MidiImportPromptPresenter.LowestText);
        Assert.Equal("Each note on its lowest fret (as before).", MidiImportPromptPresenter.LowestHint);
        Assert.Equal("Tuning", MidiImportPromptPresenter.TuningCaption);
        Assert.Equal("Detect from the notes", MidiImportPromptPresenter.DetectText);
        Assert.Equal("Drop and down tunings, 7 and 8 strings, 5-string bass.", MidiImportPromptPresenter.DetectHint);
        Assert.Equal("Standard tuning", MidiImportPromptPresenter.StandardText);

        Assert.Equal(MidiFingering.Engine, MidiImportPromptPresenter.DefaultFingering);
        Assert.Equal(MidiTuning.Detect, MidiImportPromptPresenter.DefaultTuning);
        var answer = new MidiImportAnswer(MidiImportMode.Tab, Remember: false);
        Assert.Equal(new MidiImportOptions(MidiImportMode.Tab, MidiFingering.Engine, MidiTuning.Detect), answer.Options);
        Assert.Equal(answer.Options, MidiImportOptions.Default);
        Assert.True(MidiImportPromptPresenter.OptionsEnabled(MidiImportMode.Tab));
        Assert.False(MidiImportPromptPresenter.OptionsEnabled(MidiImportMode.Midi));

        var tabs = new TabSettings();
        Assert.Equal(MidiFingering.Engine, MidiImportModes.Fingering(tabs.MidiImportFingering));
        Assert.Equal(MidiTuning.Detect, MidiImportModes.Tuning(tabs.MidiImportTuning));
        foreach (var fingering in Enum.GetValues<MidiFingering>()) Assert.Equal(fingering, MidiImportModes.Fingering(MidiImportModes.Store(fingering)));
        foreach (var tuning in Enum.GetValues<MidiTuning>()) Assert.Equal(tuning, MidiImportModes.Tuning(MidiImportModes.Store(tuning)));
        Assert.Equal(MidiFingering.Engine, MidiImportModes.Fingering("something else"));   // anything unknown falls back to the defaults
        Assert.Equal(MidiTuning.Detect, MidiImportModes.Tuning(null));
    }

    [AvaloniaFact]
    public void TheOptionsBoxSitsUnderTheTabCardWithTheDefaultsAndIsDisabledForMidiTracks()
    {
        var window = new MidiImportPromptWindow(Path.Combine(_folder, "song.mid"), new MidiImportPreview(2, true));
        window.Show();
        var tab = DialogTestKit.Named<RadioCard>(window, "TabCard");
        var midi = DialogTestKit.Named<RadioCard>(window, "MidiCard");
        var box = DialogTestKit.Named<Border>(window, "MidiOptionsBox");
        Assert.Contains(box, tab.GetVisualDescendants().OfType<Border>());
        Assert.Equal("Strings and frets", DialogTestKit.Named<TextBlock>(window, "StringsCaption").Text);
        Assert.Equal("Tuning", DialogTestKit.Named<TextBlock>(window, "TuningCaption").Text);
        Assert.Equal(MidiImportPromptPresenter.PlayableHint, DialogTestKit.Named<TextBlock>(window, "PlayableHint").Text);
        Assert.Equal(MidiImportPromptPresenter.LowestHint, DialogTestKit.Named<TextBlock>(window, "LowestHint").Text);
        Assert.Equal(MidiImportPromptPresenter.DetectHint, DialogTestKit.Named<TextBlock>(window, "DetectHint").Text);
        var playable = DialogTestKit.Named<RadioButton>(window, "PlayableRadio");
        var lowest = DialogTestKit.Named<RadioButton>(window, "LowestRadio");
        var detect = DialogTestKit.Named<RadioButton>(window, "DetectRadio");
        var standard = DialogTestKit.Named<RadioButton>(window, "StandardRadio");
        Assert.True(playable.IsChecked);
        Assert.False(lowest.IsChecked);
        Assert.True(detect.IsChecked);
        Assert.False(standard.IsChecked);
        Assert.True(box.IsEnabled);
        Assert.True(box.Bounds.Width > 0 && box.Bounds.Height > 0);

        midi.Select();
        Assert.False(box.IsEnabled);
        Assert.False(playable.IsEffectivelyEnabled);
        tab.Select();
        Assert.True(box.IsEnabled);

        lowest.IsChecked = true;
        standard.IsChecked = true;
        Assert.False(playable.IsChecked);   // each row is its own choice
        Assert.False(detect.IsChecked);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(new MidiImportAnswer(MidiImportMode.Tab, false, MidiFingering.LowestFret, MidiTuning.Standard), window.Answer);

        var piano = new MidiImportPromptWindow("piano.mid", new MidiImportPreview(1, false), MidiFingering.LowestFret, MidiTuning.Standard);
        piano.Show();
        Assert.False(DialogTestKit.Named<Border>(piano, "MidiOptionsBox").IsEnabled);   // MIDI tracks picked first: the box starts disabled
        Assert.True(DialogTestKit.Named<RadioButton>(piano, "LowestRadio").IsChecked);   // the stored choices are picked at first
        Assert.True(DialogTestKit.Named<RadioButton>(piano, "StandardRadio").IsChecked);
        piano.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(new MidiImportAnswer(MidiImportMode.Midi, false, MidiFingering.LowestFret, MidiTuning.Standard), piano.Answer);
    }

    [AvaloniaFact]
    public async Task TheAnsweredOptionsReachTheImportContext()
    {
        var rig = new Rig { Answer = new MidiImportAnswer(MidiImportMode.Tab, false, MidiFingering.LowestFret, MidiTuning.Standard) };
        await rig.File.OpenPath(GuitarFile());   // the import itself needs the worker program; the context it is given is what is checked here
        Assert.Equal((MidiImportMode.Tab, MidiFingering.LowestFret, MidiTuning.Standard), rig.Imported());

        rig.Answer = new MidiImportAnswer(MidiImportMode.Tab, false);
        await rig.File.OpenPath(GuitarFile());
        Assert.Equal((MidiImportMode.Tab, MidiFingering.Engine, MidiTuning.Detect), rig.Imported());

        rig.Answer = new MidiImportAnswer(MidiImportMode.Midi, false);
        await rig.File.OpenPath(GuitarFile());
        Assert.Equal((MidiImportMode.Midi, MidiFingering.Engine, MidiTuning.Detect), rig.Imported());

        var context = ScoreOpenFlow.ContextFor("a.mid", new MidiImportOptions(MidiImportMode.Tab, MidiFingering.LowestFret, MidiTuning.Detect), CancellationToken.None);
        Assert.Equal((MidiImportMode.Tab, MidiFingering.LowestFret, MidiTuning.Detect), (context.MidiMode, context.MidiFingering, context.MidiTuning));
    }

    [AvaloniaFact]
    public async Task RememberStoresTheFingeringAndTuningAndALaterOpenUsesThem()
    {
        var rig = new Rig { Answer = new MidiImportAnswer(MidiImportMode.Tab, Remember: true, MidiFingering.LowestFret, MidiTuning.Standard) };
        await rig.File.OpenPath(GuitarFile());
        rig.Imported();
        Assert.Equal(MidiImportModes.Tab, rig.Tabs.MidiImportMode);
        Assert.Equal(MidiImportModes.LowestFret, rig.Tabs.MidiImportFingering);
        Assert.Equal(MidiImportModes.StandardTuning, rig.Tabs.MidiImportTuning);
        Assert.Equal(1, rig.Saved);

        await rig.File.OpenPath(GuitarFile());   // remembered: no question, the stored options
        Assert.Single(rig.Asked);
        Assert.Equal((MidiImportMode.Tab, MidiFingering.LowestFret, MidiTuning.Standard), rig.Imported());

        var once = new Rig { Answer = new MidiImportAnswer(MidiImportMode.Tab, Remember: false, MidiFingering.LowestFret, MidiTuning.Standard) };
        await once.File.OpenPath(GuitarFile());
        Assert.Equal(MidiImportModes.Ask, once.Tabs.MidiImportMode);
        Assert.Equal(MidiImportModes.PlayableFingering, once.Tabs.MidiImportFingering);
        Assert.Equal(MidiImportModes.DetectTuning, once.Tabs.MidiImportTuning);
        Assert.Equal(0, once.Saved);
    }

    [Fact]
    public void TheSettingsRowsSitNextToMidiImportAndResetReturnsTheDefaults()
    {
        var settings = new AppSettings();
        var rows = SettingsCatalog.Build(settings).ToList();
        var mode = rows.FindIndex(r => r.Key == "tabs.midiimport");
        var fingering = rows.Single(r => r.Key == "tabs.midifingering");
        var tuning = rows.Single(r => r.Key == "tabs.midituning");
        Assert.Equal(new[] { "tabs.midifingering", "tabs.midituning" }, rows.Skip(mode + 1).Take(2).Select(r => r.Key));
        Assert.All(new[] { fingering, tuning }, r => Assert.Equal(SettingsCatalog.Tabs, r.Category));
        Assert.Equal(new[] { "Playable fingering", "Lowest fret" }, fingering.Choices);
        Assert.Equal(new[] { "Detect from the notes", "Standard tuning" }, tuning.Choices);
        Assert.Equal("Playable fingering", fingering.Get());
        Assert.Equal("Detect from the notes", tuning.Get());

        fingering.Set("Lowest fret");
        tuning.Set("Standard tuning");
        Assert.Equal(MidiFingering.LowestFret, MidiImportModes.Fingering(settings.Tabs.MidiImportFingering));
        Assert.Equal(MidiTuning.Standard, MidiImportModes.Tuning(settings.Tabs.MidiImportTuning));
        var defaults = SettingsCatalog.Build(new AppSettings()).ToDictionary(r => r.Key);   // what Reset all settings restores
        fingering.Set(defaults["tabs.midifingering"].Get());
        tuning.Set(defaults["tabs.midituning"].Get());
        Assert.Equal(MidiImportModes.PlayableFingering, settings.Tabs.MidiImportFingering);
        Assert.Equal(MidiImportModes.DetectTuning, settings.Tabs.MidiImportTuning);
    }

    [AvaloniaFact]
    public async Task FileImportMidiPicksMidiFilesAndAsksTheSameQuestion()
    {
        var import = Assert.Single(MainMenuTable.Groups.Where(g => g.Menu == "_File").SelectMany(g => g.Rows), r => r.Header == "Import");
        Assert.Equal(new[] { "File.ImportPdf", "File.ImportMidi" }, import.Children!.Select(r => r.CommandId));
        Assert.Equal("_MIDI…", import.Children![1].Header);
        Assert.Contains("File.ImportMidi", MainWindowFile.Commands);

        var rig = new Rig { Answer = new MidiImportAnswer(MidiImportMode.Tab, false, MidiFingering.LowestFret, MidiTuning.Detect) };
        rig.Picker.Open = new[] { GuitarFile() };
        await rig.File.ImportMidi();
        Assert.Equal("MIDI (*.mid;*.midi)|*.mid;*.midi", rig.Picker.Asked!.Filter);
        Assert.True(rig.Picker.Asked.Multiselect);
        Assert.Single(rig.Asked);
        Assert.Equal((MidiImportMode.Tab, MidiFingering.LowestFret, MidiTuning.Detect), rig.Imported());

        var cancelled = new Rig();
        await cancelled.File.ImportMidi();   // no file picked: nothing asked, nothing imported
        Assert.Empty(cancelled.Asked);
        Assert.Empty(cancelled.Contexts);
    }
}
