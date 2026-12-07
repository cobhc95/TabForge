using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using TabForge.Audio.Contracts.Platform;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Shell;
using TabForge.Services.Files;
using TabForge.Services.Hotkeys;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the macOS port checks that run on Windows: Cmd as the primary key, the ⌘ key labels, the app menu rows, and the package's Info.plist and disk image.
// Does not own: the Windows key mapping's callers (MainWindowKeyboard, ShortcutsPage) or the title bar (ChromeModeTests).
// Tests: PrimaryModifier, HotkeyCatalog.Display, MacAppEvents, tools/package-mac.sh.
public sealed class MacPortTests
{
    private static string PackageScript => File.ReadAllText(Path.Combine(ArchitectureScan.RepoRoot(), "Source", "tools", "package-mac.sh"));

    [Fact]
    public void CmdIsTheCatalogueCtrlOnMacAndTheControlKeyItsWinSlot()
    {
        Assert.Equal(HotkeyModifiers.Control, PrimaryModifier.ToCatalog(KeyModifiers.Meta, mac: true));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, PrimaryModifier.ToCatalog(KeyModifiers.Meta | KeyModifiers.Shift, mac: true));
        Assert.Equal(HotkeyModifiers.Windows, PrimaryModifier.ToCatalog(KeyModifiers.Control, mac: true));
        Assert.Equal(KeyModifiers.Meta | KeyModifiers.Alt, PrimaryModifier.FromCatalog(HotkeyModifiers.Control | HotkeyModifiers.Alt, mac: true));
        Assert.Equal(KeyModifiers.Control, PrimaryModifier.FromCatalog(HotkeyModifiers.Windows, mac: true));
    }

    [Fact]
    public void WindowsKeepsCtrlAndTheWindowsKey()
    {
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, PrimaryModifier.ToCatalog(KeyModifiers.Control | KeyModifiers.Shift, mac: false));
        Assert.Equal(HotkeyModifiers.Windows, PrimaryModifier.ToCatalog(KeyModifiers.Meta, mac: false));
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Meta, PrimaryModifier.FromCatalog(HotkeyModifiers.Control | HotkeyModifiers.Windows, mac: false));
    }

    [Theory]
    [InlineData("Ctrl+S", "⌘S")]
    [InlineData("Ctrl+Shift+S", "⇧⌘S")]
    [InlineData("Ctrl+OemComma", "⌘,")]
    [InlineData("Ctrl+Alt+Q", "⌥⌘Q")]
    [InlineData("Win+Alt+Shift+Ctrl+F5", "⌃⌥⇧⌘F5")]
    [InlineData("Space", "Space")]
    public void MacKeyLabelsUseTheMenuSymbols(string gesture, string expected) => Assert.Equal(expected, HotkeyCatalog.Display(gesture, HostOs.MacOS));

    [Fact]
    public void WindowsKeyLabelsAreUnchanged()
    {
        Assert.Equal("Ctrl+Shift+S", HotkeyCatalog.Display("Ctrl+Shift+S", HostOs.Windows));
        Assert.Equal("Ctrl+,", HotkeyCatalog.Display("Ctrl+OemComma", HostOs.Windows));
    }

    [AvaloniaFact]
    public void AppMenuNamesTabForgeAndOpensPreferencesWithCmdComma()
    {
        var rows = MacAppEvents.BuildAppMenu(_ => { }).Items.OfType<NativeMenuItem>().Where(r => r is not NativeMenuItemSeparator).ToList();
        Assert.Equal(new[] { "About TabForge", "Preferences…" }, rows.Select(r => r.Header));
        Assert.Null(rows[0].Gesture);
        Assert.Equal(new KeyGesture(Key.OemComma, KeyModifiers.Meta), rows[1].Gesture);
    }

    [Fact]
    public void InfoPlistClaimsTheSameTypesAsTheWindowsAssociations()
    {
        var array = Regex.Match(PackageScript, @"<key>CFBundleTypeExtensions</key>\s*<array>(.*?)</array>", RegexOptions.Singleline);
        Assert.True(array.Success, "package-mac.sh has no CFBundleTypeExtensions array");
        var plist = Regex.Matches(array.Groups[1].Value, @"<string>([^<]+)</string>").Select(m => "." + m.Groups[1].Value).Order();
        Assert.Equal(FileAssociations.Extensions.Order(), plist);
    }

    [Fact]
    public void InfoPlistAndDiskImageHaveTheStandardMacPieces()
    {
        var script = PackageScript;
        Assert.Contains("<key>CFBundleInfoDictionaryVersion</key><string>6.0</string>", script);
        Assert.Contains("<key>NSMicrophoneUsageDescription</key>", script);
        Assert.Contains("ln -s /Applications \"$DMGROOT/Applications\"", script);
        Assert.Contains("-srcfolder \"$DMGROOT\"", script);
    }
}
