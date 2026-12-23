using TabForge.Avalonia.Views;
using System;
using Avalonia.Controls;
using System.IO;
using System.Security;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Shell;

// Owns: making the "Open with TabForge" registration of Windows and Linux match the system-integration setting (general.associate): at start-up and each time the
//     setting changes, only when the two differ; a refusal by the system is reported to the person. macOS reads the types from the app bundle, so nothing is done there.
// Does not own: the writes (WindowsFileAssociations and LinuxFileAssociations behind IFileAssociations), the extension names (Services/FileAssociations),
//     the setting itself (MainWindowSettings).
// Tests: TabForge.Avalonia.Tests.FileAssociationSyncTests.
/// <summary>Applies the system-integration setting to the file associations. UI thread only.</summary>
public sealed class FileAssociationSync
{
    private readonly IFileAssociations _associations;
    private readonly string _exePath;
    private readonly Action<string> _report;

    /// <param name="associations">The registration of this system (the adapter, or a test's fake).</param>
    /// <param name="exePath">This executable: the registration points at it.</param>
    /// <param name="report">Shows the outcome or the refusal to the person.</param>
    public FileAssociationSync(IFileAssociations associations, string exePath, Action<string> report)
    {
        _associations = associations;
        _exePath = exePath;
        _report = report;
    }

    /// <summary>Registers TabForge when <paramref name="wanted"/> and it is not registered, or removes the entries when not wanted and they exist; does nothing otherwise.</summary>
    public void Apply(bool wanted)
    {
        if (_exePath.Length == 0) return;
        try
        {
            if (_associations.IsRegistered(_exePath) == wanted) return;
            if (wanted) _associations.Register(_exePath); else _associations.Unregister();
            _report(wanted ? FileAssociationText.Registered : FileAssociationText.Removed);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            // Reported, not swallowed: the system refused the write, so the registration is as it was before this change.
            _report.Error(FileAssociationText.Refused);
        }
    }

    /// <summary>Whether <paramref name="exePath"/> is TabForge itself: a window hosted by anything else (a test runner, dotnet.exe) must not take over or remove the person's registration.</summary>
    internal static bool IsAppExecutable(string exePath) =>
        Path.GetFileName(exePath) is var name && (string.Equals(name, "TabForge.exe", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "TabForge", StringComparison.Ordinal));

    /// <summary>Applies the setting now and again each time the settings change. When <paramref name="owner"/> is given, the change subscription ends with it.</summary>
    public static void Follow(MainWindowSettings? settings, IFileAssociations associations, Action<string> report, Window? owner = null)
    {
        if (settings is null) return;
        if (OperatingSystem.IsMacOS()) return;
        var exePath = Environment.ProcessPath ?? "";
        if (!IsAppExecutable(exePath)) return;
        try
        {
            var sync = new FileAssociationSync(associations, exePath, report);
            sync.Apply(settings.Settings.General.AssociateFiles);
            Action<AppSettings> onChanged = changed =>
            {
                try { sync.Apply(changed.General.AssociateFiles); }
                catch (Exception ex) { Services.Log.Trace.Error(Services.Log.Trace.Ui, "file associations: " + ex.Message); }
            };
            settings.SettingsChanged += onChanged;
            if (owner is not null) owner.Closed += (_, _) => settings.SettingsChanged -= onChanged;
        }
        catch (Exception ex)
        {
            Services.Log.Trace.Error(Services.Log.Trace.Ui, "file associations: " + ex.Message);
        }
    }
}

/// <summary>The status texts of the file-association change (the words match the app's).</summary>
public static class FileAssociationText
{
    public const string Registered = "TabForge now opens .gp and .tforge files";
    public const string Removed = "File associations removed";
    public const string Refused = "The system refused the file-association change";
}
