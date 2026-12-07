using TabForge.Audio.Contracts.Platform;

namespace TabForge.Services.Hotkeys;

// Owns: the default keys that differ on macOS, where the catalogue's Ctrl is Cmd: Cmd+Tab is the app switcher and Cmd+M is Minimize, so tab
//       switching and Mute clip take the physical Control key there ("Win" in the catalogue), plus Shift+Cmd+] / [ as the Mac's usual tab keys.
// Does not own: the user's own bindings and the presets (they come first in GestureFor and are never changed here), the Windows and Linux defaults.
// Tests: MacShortcutDefaultsTests.
public static partial class HotkeyCatalog
{
    /// <summary>The catalogue as <paramref name="os"/> starts it: on macOS the three commands below get Mac defaults; elsewhere the list as written.</summary>
    internal static IReadOnlyList<HotkeyAction> ForOs(IReadOnlyList<HotkeyAction> actions, HostOs os) => os != HostOs.MacOS ? actions
        : actions.Select(a => MacDefaults(a.Id) is var (first, second) ? a with { DefaultGesture = first, DefaultGesture2 = second } : a).ToList();

    // Control+Tab is what a Windows user's fingers already press; Control+M likewise, and macOS reserves neither (Cmd+M minimises the window).
    internal static (string First, string Second)? MacDefaults(string id) => id switch
    {
        "Tab.Next" => ("Win+Tab", "Ctrl+Shift+OemCloseBrackets"),
        "Tab.Previous" => ("Shift+Win+Tab", "Ctrl+Shift+OemOpenBrackets"),
        "Clip.Mute" => ("Win+M", ""),
        _ => null,
    };
}
