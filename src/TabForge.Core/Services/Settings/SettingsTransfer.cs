namespace TabForge.Services.Settings;

// Owns: the settings slots that belong to this computer and never travel in an imported or exported settings file.
// Does not own: reading and writing the file (SettingsFileService) or the Import and Export commands (PreferencesWindow).
// Tests: PreferencesSettingsTransferTests.
/// <summary>Keeps this computer's approvals and plug-in library out of settings files that travel between computers.</summary>
public static class SettingsTransfer
{
    /// <summary>
    /// Gives <paramref name="settings"/> the machine-local slots of <paramref name="local"/> and returns it. Import passes the settings in use,
    /// so a file cannot approve a plug-in or a folder or lift a quarantine; export passes new settings, so the file holds preferences only.
    /// </summary>
    public static AppSettings KeepLocal(AppSettings settings, AppSettings local)
    {
        // The plug-in slots are the ones ResetAppSettingsFile.OwnedPaths(PluginLibrary) names: keep the two lists in step.
        settings.Plugins.ApprovedPluginPaths = local.Plugins.ApprovedPluginPaths;
        settings.Plugins.TrustRecords = local.Plugins.TrustRecords;
        settings.Plugins.ScanCache = local.Plugins.ScanCache;
        settings.Plugins.Probed = local.Plugins.Probed;
        settings.Plugins.Quarantined = local.Plugins.Quarantined;
        settings.Plugins.CrashProne = local.Plugins.CrashProne;
        settings.Audio.ApprovedMedia = local.Audio.ApprovedMedia;
        return settings;
    }
}
