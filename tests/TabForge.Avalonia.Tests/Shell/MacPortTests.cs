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

// Owns: the macOS port checks that run on Windows: Cmd as the primary key, the ⌘ key labels, the app menu rows, songs from Finder and the window
//   they open in, the package's Info.plist (the exported .tforge type), the VST3 helper it bundles (switched off in the app), and the logs folder.
// Does not own: the Windows key mapping's callers (MainWindowKeyboard, ShortcutsPage) or the title bar (ChromeModeTests).
// Tests: PrimaryModifier, HotkeyCatalog.Display, MacAppEvents, Vst3Plugin.ShimAllowed, AppFolderLayout, AvaloniaCrashLog, tools/package-mac.sh, package-macos.yml.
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
        var arrays = Regex.Matches(PackageScript, @"<key>CFBundleTypeExtensions</key>\s*<array>(.*?)</array>", RegexOptions.Singleline);
        Assert.True(arrays.Count > 0, "package-mac.sh has no CFBundleTypeExtensions array");
        var plist = arrays.SelectMany(a => Regex.Matches(a.Groups[1].Value, @"<string>([^<]+)</string>")).Select(m => "." + m.Groups[1].Value).Order();
        Assert.Equal(FileAssociations.Extensions.Order(), plist);
    }

    [Fact]
    public void InfoPlistExportsTheTforgeTypeAndOwnsIt()
    {
        var exported = Regex.Match(PackageScript, @"<key>UTExportedTypeDeclarations</key>\s*<array>(.*?)</array>\s*</dict>\s*</plist>", RegexOptions.Singleline);
        Assert.True(exported.Success, "package-mac.sh exports no document type (UTExportedTypeDeclarations)");
        Assert.Contains("<key>UTTypeIdentifier</key><string>com.tabforge.tforge</string>", exported.Groups[1].Value);
        Assert.Contains("<key>public.filename-extension</key><array><string>tforge</string></array>", exported.Groups[1].Value);
        Assert.Contains("<string>public.data</string>", exported.Groups[1].Value);
        var tforge = Regex.Match(PackageScript, @"<dict>\s*<key>CFBundleTypeName</key><string>TabForge project</string>(.*?)</dict>", RegexOptions.Singleline);
        Assert.True(tforge.Success, "no TabForge project document type");
        Assert.Contains("<key>LSHandlerRank</key><string>Owner</string>", tforge.Groups[1].Value);
        Assert.Contains("<key>LSItemContentTypes</key><array><string>com.tabforge.tforge</string></array>", tforge.Groups[1].Value);
    }

    [Fact]
    public void PackageBuildsAndBundlesTheVst3HelperAndTheWorkflowChecksIt()
    {
        var script = PackageScript;
        Assert.Contains("cmake -S \"$SRC/native/tfvst3/posix\" -B \"$WORK/tfvst3-build\" -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_ARCHITECTURES=arm64", script);
        Assert.Contains("lipo \"$TFVST3_LIB\" -verify_arch arm64", script);
        Assert.Contains("cp \"$TFVST3_LIB\" \"$APP/Contents/MacOS/\"", script);
        Assert.Contains("TABFORGE_REQUIRE_TFVST3", script);   // best effort while VST3 is off on macOS; the trial can make a failed build fatal
        Assert.True(script.IndexOf("cp \"$TFVST3_LIB\"", System.StringComparison.Ordinal) < script.IndexOf("adhoc_sign() {", System.StringComparison.Ordinal), "the helper is copied before signing");
        var workflow = File.ReadAllText(Path.Combine(ArchitectureScan.RepoRoot(), "Source", ".github", "workflows", "package-macos.yml"));
        Assert.Contains("test -s dist/mac/TabForge.app/Contents/MacOS/libtfvst3.dylib || echo \"::warning::", workflow);   // missing helper only warns (VST3 off)
        Assert.Contains("UTExportedTypeDeclarations.0.UTTypeIdentifier", workflow);
    }

    [Fact]
    public void Vst3StaysOffOnAMacUntilTheTrialSwitchIsOn()
    {
        Assert.False(TabForge.AudioEngine.Plugins.Vst3Plugin.ShimAllowed(mac: true, trial: null));
        Assert.False(TabForge.AudioEngine.Plugins.Vst3Plugin.ShimAllowed(mac: true, trial: "0"));
        Assert.True(TabForge.AudioEngine.Plugins.Vst3Plugin.ShimAllowed(mac: true, trial: "1"));
        Assert.True(TabForge.AudioEngine.Plugins.Vst3Plugin.ShimAllowed(mac: false, trial: null));
        var off = Assert.IsType<System.PlatformNotSupportedException>(TabForge.AudioEngine.Plugins.Vst3Plugin.Unavailable(mac: true, trial: null));
        Assert.Equal(TabForge.AudioEngine.Plugins.Vst3Plugin.MacOffText, off.Message);
        Assert.IsType<System.DllNotFoundException>(TabForge.AudioEngine.Plugins.Vst3Plugin.Unavailable(mac: false, trial: null));   // Windows and Linux: as before
    }

    [Fact]
    public void FinderSongsFollowTheOpenInANewWindowSetting()
    {
        Assert.True(MacAppEvents.OpensInNewWindow("A new window"));
        Assert.False(MacAppEvents.OpensInNewWindow("A new tab"));
        Assert.False(MacAppEvents.OpensInNewWindow(null));
    }

    [AvaloniaFact]
    public void AFinderSongForANewWindowGetsAWindowOfItsOwn()
    {
        var source = new MainWindow();
        source.Show();
        var own = MacAppEvents.OpenInOwnWindow(source, Path.Combine(Path.GetTempPath(), "tf-finder-" + System.Guid.NewGuid().ToString("N") + ".gtp"));
        try
        {
            Assert.NotSame(source, own);
            Assert.True(own.IsVisible);
            Assert.Same(source.Windows, own.Windows);
            Assert.Same(source.Settings, own.Settings);
            Assert.Equal(2, source.Windows.Windows.Count);
            Assert.Single(source.Songs.Songs);
        }
        finally
        {
            own.Close();
            source.Close();
        }
    }

    [Fact]
    public void MacLogsGoToLibraryLogsAndWindowsLogsStayPut()
    {
        var mac = new AppFolderLayout(HostOs.MacOS, "/Users/u", "", "", "/tmp", _ => null);
        Assert.Equal(Path.Combine("/Users/u", "Library", "Logs", "TabForge"), mac.Logs);
        Assert.Equal(Path.Combine("/Users/u", "Library", "Application Support", "TabForge"), mac.Settings);   // settings stay in Application Support
        var linux = new AppFolderLayout(HostOs.Linux, "/home/u", "", "", "/tmp", _ => null);
        Assert.Equal(Path.Combine(linux.Data, "Diagnostics"), linux.Logs);
        // This machine (Windows here) keeps its logs in Diagnostics beside the local data, as before. UserPaths.Diagnostics itself points at the
        // test run's own folder (TABFORGE_DIAGNOSTICS_DIR, TestDiagnosticsFolderTests), so the system folder is checked here.
        if (!System.OperatingSystem.IsMacOS()) Assert.Equal(Path.Combine(AppFolders.Current.Data, "Diagnostics"), AppFolders.Current.Logs);
        Assert.Equal(TabForge.Services.Files.UserPaths.Roaming, AvaloniaCrashLog.FolderOn(HostOs.Windows));
        Assert.Equal(TabForge.Services.Files.UserPaths.Diagnostics, AvaloniaCrashLog.FolderOn(HostOs.MacOS));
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
