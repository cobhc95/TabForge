using System.Linq;
using Avalonia.Input;
using TabForge.Audio.Contracts.Platform;
using TabForge.Avalonia.Platform;
using TabForge.Services.Hotkeys;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Mac default keys checked on Windows: tab switching on Control+Tab and Shift+Cmd+] / [, Mute clip on Control+M (Cmd+Tab and Cmd+M are
//   macOS's own), a user's own keys still first, and the Windows and Linux defaults unchanged.
// Does not own: the Cmd / Control key mapping itself (MacPortTests), the key routing (MainWindowKeyboard).
// Tests: HotkeyCatalog.ForOs and HotkeyCatalog.MacDefaults.
public sealed class MacShortcutDefaultsTests
{
    private static HotkeyAction MacAction(string id) => HotkeyCatalog.ForOs(HotkeyCatalog.All, HostOs.MacOS).Single(a => a.Id == id);

    [Fact]
    public void WindowsAndLinuxKeepTheirDefaults()
    {
        Assert.Same(HotkeyCatalog.All, HotkeyCatalog.ForOs(HotkeyCatalog.All, HostOs.Windows));
        Assert.Same(HotkeyCatalog.All, HotkeyCatalog.ForOs(HotkeyCatalog.All, HostOs.Linux));
        Assert.Equal("Ctrl+Tab", HotkeyCatalog.ById("Tab.Next")!.DefaultGesture);
        Assert.Equal("Ctrl+Shift+Tab", HotkeyCatalog.ById("Tab.Previous")!.DefaultGesture);
        Assert.Equal("Ctrl+M", HotkeyCatalog.ById("Clip.Mute")!.DefaultGesture);
        Assert.Equal("", HotkeyCatalog.ById("Tab.Next")!.DefaultGesture2);
    }

    [Fact]
    public void MacSwitchesTabsWithTheControlKeyAndTheBracketKeys()
    {
        Assert.Equal("⌃Tab", HotkeyCatalog.Display(MacAction("Tab.Next").DefaultGesture, HostOs.MacOS));
        Assert.Equal("⌃⇧Tab", HotkeyCatalog.Display(MacAction("Tab.Previous").DefaultGesture, HostOs.MacOS));
        Assert.Equal("⇧⌘]", HotkeyCatalog.Display(MacAction("Tab.Next").DefaultGesture2, HostOs.MacOS));
        Assert.Equal("⇧⌘[", HotkeyCatalog.Display(MacAction("Tab.Previous").DefaultGesture2, HostOs.MacOS));
        Assert.Equal("⌃M", HotkeyCatalog.Display(MacAction("Clip.Mute").DefaultGesture, HostOs.MacOS));
        // The physical Control key pressed with Tab on a Mac is the catalogue's "Win+Tab", the default above.
        var pressed = HotkeyCatalog.Format("Tab", PrimaryModifier.ToCatalog(KeyModifiers.Control, mac: true));
        Assert.Equal(HotkeyCatalog.Canonical(MacAction("Tab.Next").DefaultGesture), HotkeyCatalog.Canonical(pressed));
    }

    [Fact]
    public void NoMacDefaultIsAKeyMacOsKeepsForItself()
    {
        var reserved = new[] { "Ctrl+Tab", "Ctrl+Shift+Tab", "Ctrl+M" }.Select(HotkeyCatalog.Canonical).ToHashSet();
        foreach (var action in HotkeyCatalog.ForOs(HotkeyCatalog.All, HostOs.MacOS))
            foreach (var gesture in new[] { action.DefaultGesture, action.DefaultGesture2 }.Where(g => g.Length > 0))
                Assert.False(reserved.Contains(HotkeyCatalog.Canonical(gesture)), $"{action.Id} defaults to {gesture} (Cmd on a Mac, taken by macOS)");
    }

    [Fact]
    public void TheMacDefaultsCollideWithNoOtherCommand()
    {
        var mac = HotkeyCatalog.ForOs(HotkeyCatalog.All, HostOs.MacOS);
        foreach (var id in new[] { "Tab.Next", "Tab.Previous", "Clip.Mute" })
        {
            var own = mac.Single(a => a.Id == id);
            foreach (var gesture in new[] { own.DefaultGesture, own.DefaultGesture2 }.Where(g => g.Length > 0).Select(HotkeyCatalog.Canonical))
                Assert.DoesNotContain(mac, a => a.Id != id && HotkeyCatalog.SameContext(a.Id, id)
                    && new[] { a.DefaultGesture, a.DefaultGesture2 }.Where(g => g.Length > 0).Select(HotkeyCatalog.Canonical).Contains(gesture));
        }
    }

    [Fact]
    public void AUsersOwnKeyStillComesFirst()
    {
        var settings = new HotkeySettings();
        settings.Set("Tab.Next", 1, "Ctrl+Alt+Right");
        Assert.Equal("Ctrl+Alt+Right", HotkeyCatalog.GestureFor(settings, "Tab.Next"));
        settings.Disable("Clip.Mute");
        Assert.Equal("", HotkeyCatalog.GestureFor(settings, "Clip.Mute"));
    }
}
