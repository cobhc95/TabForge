using System;
using global::Avalonia.Input;
using TabForge.Services.Hotkeys;

namespace TabForge.Avalonia.Platform;

// Owns: which key counts as "the primary modifier" (Ctrl on Windows and Linux, Cmd on macOS): the one place that names KeyModifiers.Control,
//       and the mapping between pressed keys and the catalogue's modifiers (catalogue "Ctrl" = the primary key, "Win" = the other system key).
// Does not own: the shortcut catalogue or its labels (Core HotkeyCatalog).
// Tests: PortabilityGuardTests (no other file tests KeyModifiers.Control directly), MacPortTests (the mapping on both systems).
internal static class PrimaryModifier
{
    private static readonly bool Mac = OperatingSystem.IsMacOS();

    /// <summary>The primary modifier of this system: Ctrl, or Cmd (Meta) on macOS.</summary>
    public static KeyModifiers Key { get; } = Mac ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>True when the primary modifier (Ctrl; Cmd on macOS) is held.</summary>
    public static bool HasPrimary(this KeyModifiers modifiers) => modifiers.HasFlag(Key);

    /// <summary>The catalogue modifiers of a key press on this system.</summary>
    public static HotkeyModifiers ToCatalog(KeyModifiers modifiers) => ToCatalog(modifiers, Mac);

    /// <summary>The pressed keys of catalogue modifiers on this system.</summary>
    public static KeyModifiers FromCatalog(HotkeyModifiers modifiers) => FromCatalog(modifiers, Mac);

    // macOS swaps the two system keys: Cmd is the catalogue's "Ctrl" (Cmd+S saves) and the Control key is its "Win" slot.
    internal static HotkeyModifiers ToCatalog(KeyModifiers modifiers, bool mac)
    {
        var mods = HotkeyModifiers.None;
        if (modifiers.HasFlag(mac ? KeyModifiers.Meta : KeyModifiers.Control)) mods |= HotkeyModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Alt)) mods |= HotkeyModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Shift)) mods |= HotkeyModifiers.Shift;
        if (modifiers.HasFlag(mac ? KeyModifiers.Control : KeyModifiers.Meta)) mods |= HotkeyModifiers.Windows;
        return mods;
    }

    internal static KeyModifiers FromCatalog(HotkeyModifiers modifiers, bool mac)
    {
        var keys = KeyModifiers.None;
        if (modifiers.HasFlag(HotkeyModifiers.Control)) keys |= mac ? KeyModifiers.Meta : KeyModifiers.Control;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) keys |= KeyModifiers.Alt;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) keys |= KeyModifiers.Shift;
        if (modifiers.HasFlag(HotkeyModifiers.Windows)) keys |= mac ? KeyModifiers.Control : KeyModifiers.Meta;
        return keys;
    }
}
