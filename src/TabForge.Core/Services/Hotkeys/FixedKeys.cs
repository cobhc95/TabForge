// Owns: the master list of the FIXED key texts: keys that menus, tooltips and help show but that are not bindable on the Shortcuts page
//   (the piano roll's clipboard keys, Del, the arrow keys, "Esc twice" for Clear loop) and the mouse-modifier hints (Ctrl+wheel, Ctrl+click).
// Does not own: bindable commands (HotkeyCatalog: read those with HotkeyCatalog.DisplayAll / TooltipWithKey so a rebind shows everywhere).
// Tests: TabForge.Avalonia.Tests.HotkeyLiteralGuardTests (no gesture literal may appear outside this file and the HotkeyCatalog files).
using TabForge.Audio.Contracts.Platform;

namespace TabForge.Services.Hotkeys;

/// <summary>Display texts of keys that are fixed (not on the Shortcuts page). A bindable command's key never goes here.</summary>
public static class FixedKeys
{
    // Clipboard and selection keys of views that read their own keys (the piano roll).
    public const string Cut = "Ctrl+X", Copy = "Ctrl+C", Paste = "Ctrl+V", SelectAll = "Ctrl+A";
    public const string Delete = "Del", Backspace = "Backspace", Escape = "Esc", Enter = "Enter";

    /// <summary>Clear loop: the first Esc clears the selection, the second the loop.</summary>
    public const string EscTwice = "Esc twice";

    // Arrow keys (transpose by a semitone, by an octave with Shift).
    public const string Up = "Up", Down = "Down", ShiftUp = "Shift+Up", ShiftDown = "Shift+Down";

    /// <summary>Move the selected rows of a list one place up or down (the MIDI processing chain).</summary>
    public const string AltUp = "Alt+Up", AltDown = "Alt+Down";

    // The texts below are shown as prose, so they follow the system's words (Cmd on macOS); Windows and Linux keep them as written.

    /// <summary>Search box of the guide window.</summary>
    public static string Find { get; } = PlatformWords.For("Ctrl+F");

    // Mouse-modifier hints for tooltips.
    public static string CtrlWheel { get; } = PlatformWords.For("Ctrl+wheel");
    public static string CtrlClick { get; } = PlatformWords.For("Ctrl+click");
}
