namespace TabForge.Plugins;

// Owns: the crash-quarantine list operations (Contains, KeepLive, AllowAgain).
// Does not own: trust/approval records (PluginTrust) or the crash reporter (engine client).
// Tests: ProjectPluginAndClipLimitTests.

/// <summary>
/// The list of plug-ins switched off after they crashed (<see cref="TabForge.Services.Settings.PluginSettings.Quarantined"/>).
/// Paths are added by the engine client on a crash; this is the way back: Allow again takes a path off the list.
/// It never touches trust or approval records, so an untrusted file stays blocked by <see cref="PluginTrust"/>.
/// </summary>
public static class PluginQuarantine
{
    public static bool Contains(ICollection<string>? list, string? path) =>
        list is { Count: > 0 } && !string.IsNullOrEmpty(path) && list.Contains(path, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The quarantine list is engine-owned state: a settings snapshot from Preferences must never replace it (a plug-in that
    /// crashed while Preferences was open would be silently allowed again). Call before the snapshot becomes the live settings.
    /// </summary>
    public static void KeepLive(TabForge.Services.Settings.PluginSettings incoming, TabForge.Services.Settings.PluginSettings live)
    {
        incoming.Quarantined = live.Quarantined;
        incoming.CrashProne = live.CrashProne;   // a crash while Preferences was open must keep the isolation decision too
    }

    /// <summary>Removes every entry equal to <paramref name="path"/> (any case). Returns how many were removed.</summary>
    public static int AllowAgain(List<string>? list, string? path)
    {
        if (list is null || string.IsNullOrEmpty(path)) return 0;
        return list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
    }
}
