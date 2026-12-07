using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using TabForge.Audio.Contracts.Platform;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Avalonia.Views;
using TabForge.Platform.Theme;
using TabForge.Services.Hotkeys;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Mac wording checks that run on Windows: Cmd and Finder in fixed hints, tooltips, status lines and Preferences; the Windows-only rows a Mac
//   leaves out; the font choice's Mac label; and that Windows and Linux keep every text exactly as written.
// Does not own: the key labels of bindable shortcuts (MacPortTests), the Mac default keys (MacShortcutDefaultsTests).
// Tests: PlatformWords, FixedKeys, HotkeyTip.ApplyWording, StatusBarView.ShowStatus, SettingsCatalog (Build, Subtitle, SettingsCatalog.Mac), FontProvider.
public sealed class MacWordingTests
{
    private static readonly string[] MacHidden =
    {
        "general.associate", "vst.asio.configure", "vst.asio.out", "vst.asio.outlast", "vst.asio.inputs", "vst.asio.infirst", "vst.asio.oneinput",
        "vst.followvolume", "vst.winmidilatency",
    };

    [Theory]
    [InlineData("Ctrl+click to reset", "Cmd+click to reset")]
    [InlineData("Zoom in (Ctrl+wheel)", "Zoom in (Cmd+wheel)")]
    [InlineData("Ctrl + mouse wheel over a lane changes it too.", "Cmd + mouse wheel over a lane changes it too.")]
    [InlineData("Ctrl or Shift+click: select several", "Cmd or Shift+click: select several")]
    [InlineData("a song you double-click in Explorer opens", "a song you double-click in Finder opens")]
    [InlineData("Adds TabForge to Explorer's Open with", "Adds TabForge to Finder's Open with")]
    [InlineData("LeftCtrl stays a key name", "LeftCtrl stays a key name")]
    public void MacSaysCmdAndFinder(string text, string mac) => Assert.Equal(mac, PlatformWords.For(text, HostOs.MacOS));

    [Theory]
    [InlineData(HostOs.Windows)]
    [InlineData(HostOs.Linux)]
    public void WindowsAndLinuxKeepTheTextAsWritten(HostOs os)
    {
        foreach (var text in new[] { "Ctrl+click to reset", "Open songs from Explorer in", "Zoom in (Ctrl+wheel)", "" })
            Assert.Same(text, PlatformWords.For(text, os));
    }

    [Fact]
    public void FixedHintsAreUnchangedOnWindowsAndSayCmdOnMac()
    {
        Assert.Equal("Ctrl+wheel", FixedKeys.CtrlWheel);
        Assert.Equal("Ctrl+click", FixedKeys.CtrlClick);
        Assert.Equal("Ctrl+F", FixedKeys.Find);
        Assert.Equal("Cmd+wheel", PlatformWords.For("Ctrl+wheel", HostOs.MacOS));
        Assert.Equal("Cmd+F", PlatformWords.For("Ctrl+F", HostOs.MacOS));
    }

    [AvaloniaFact]
    public void ATooltipOpeningOnAMacSaysCmdAndElsewhereIsLeftAlone()
    {
        var button = new Button();
        ToolTip.SetTip(button, "Track pan (mouse wheel: 1 step, Ctrl+wheel: 8)");
        HotkeyTip.ApplyWording(button, HostOs.Windows);
        Assert.Equal("Track pan (mouse wheel: 1 step, Ctrl+wheel: 8)", ToolTip.GetTip(button));
        HotkeyTip.ApplyWording(button, HostOs.MacOS);
        Assert.Equal("Track pan (mouse wheel: 1 step, Cmd+wheel: 8)", ToolTip.GetTip(button));
    }

    [AvaloniaFact]
    public void TheStatusLineSaysCmdOnAMacAndIsUnchangedOnWindows()
    {
        var bar = new StatusBarView();
        TextBlock Status() => bar.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "StatusText");
        bar.ShowStatus("Ctrl+click a bar to add it", "Ctrl+click", HostOs.Windows);
        Assert.Equal("Ctrl+click a bar to add it", Status().Text);
        bar.ShowStatus("Ctrl+click a bar to add it", "Ctrl+click", HostOs.MacOS);
        Assert.Equal("Cmd+click a bar to add it", Status().Text);
        Assert.Equal("Cmd+click", ToolTip.GetTip(Status()));
    }

    [Fact]
    public void AMacLeavesOutTheWindowsOnlyRowsAndWindowsAndLinuxKeepThem()
    {
        var mac = SettingsCatalog.Build(new AppSettings(), HostOs.MacOS).Select(r => r.Key).ToHashSet();
        Assert.All(MacHidden, key => Assert.DoesNotContain(key, mac));
        Assert.Contains("general.openfromexplorer", mac);   // kept: songs from Finder follow it (owner decision 12)
        foreach (var os in new[] { HostOs.Windows, HostOs.Linux })
        {
            var keys = SettingsCatalog.Build(new AppSettings(), os).Select(r => r.Key).ToHashSet();
            Assert.All(MacHidden, key => Assert.Contains(key, keys));
        }
    }

    [Fact]
    public void WindowsAndLinuxRowsAreTheRowsAsDeclared()
    {
        var current = SettingsCatalog.Build(new AppSettings());
        foreach (var os in new[] { HostOs.Windows, HostOs.Linux })
        {
            var rows = SettingsCatalog.Build(new AppSettings(), os);
            Assert.Equal(current.Select(r => (r.Key, r.Title, r.Description, r.SearchText)), rows.Select(r => (r.Key, r.Title, r.Description, r.SearchText)));
            Assert.All(rows, r => Assert.Same(r.Description, SettingsCatalog.Worded(r.Key, r.Description, os)));
        }
        var byKey = current.ToDictionary(r => r.Key);
        Assert.Equal("Open songs from Explorer in", byKey["general.openfromexplorer"].Title);
        Assert.Equal(new[] { "Windows (Segoe UI / Consolas)", "TabForge bundled (Inter / JetBrains Mono)" }, byKey["appearance.fontsource"].Choices);
        Assert.Equal("(Windows default)", SettingsCatalog.DefaultAudioDevice);
        Assert.Equal("Opening and saving, autosave and recovery, Windows file association, linked audio folders", SettingsCatalog.Subtitle(SettingsCatalog.Files));
        Assert.Equal("Input device, ASIO inputs and the recording offset", SettingsCatalog.Subtitle(SettingsCatalog.Recording, HostOs.Linux));
    }

    [Fact]
    public void MacRowsSayFinderAndCmdAndNameTheSystemFonts()
    {
        var settings = new AppSettings();
        var rows = SettingsCatalog.Build(settings, HostOs.MacOS).ToDictionary(r => r.Key);
        Assert.Equal("Open songs from Finder in", rows["general.openfromexplorer"].Title);
        Assert.Contains("double-click in Finder", rows["general.openfromexplorer"].Description);
        Assert.All(rows.Values, r => Assert.DoesNotMatch(@"\bCtrl\b|\bExplorer\b", r.Title + " " + r.Description));
        Assert.All(rows.Values, r => Assert.DoesNotMatch(@"WASAPI|ASIO|Windows", r.Title));

        var font = rows["appearance.fontsource"];
        Assert.Equal(new[] { "System fonts", "TabForge bundled (Inter / JetBrains Mono)" }, font.Choices);
        settings.Appearance!.FontSource = FontProvider.WindowsSource;
        Assert.Equal("System fonts", font.Get());
        font.Set(font.Choices[1]);
        Assert.Equal(FontProvider.BundledSource, settings.Appearance.FontSource);
        font.Set("System fonts");
        Assert.Equal(FontProvider.WindowsSource, settings.Appearance.FontSource);
        Assert.DoesNotContain("Windows uses Segoe UI", font.Description);

        Assert.Equal("(System default)", SettingsCatalog.DefaultDeviceLabel(HostOs.MacOS));
        Assert.DoesNotContain("Windows", SettingsCatalog.Subtitle(SettingsCatalog.Files, HostOs.MacOS));
        Assert.DoesNotContain("ASIO", SettingsCatalog.Subtitle(SettingsCatalog.Recording, HostOs.MacOS));
    }

    [Fact]
    public void EveryMacSentenceStillMatchesItsWindowsRow()
    {
        // A reworded Windows description must not silently lose its Mac wording.
        foreach (var row in SettingsCatalog.Build(new AppSettings(), HostOs.Windows))
            if (SettingsCatalog.MacSentence(row.Key) is var (windows, _))
                Assert.True(row.Description.Contains(windows, System.StringComparison.Ordinal), $"{row.Key}: \"{windows}\" is no longer in its description");
    }
}
