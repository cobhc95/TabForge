using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Services.Media;
using TabForge.Services.Reset;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// The Settings window's Import settings… and Export settings… (a round trip through SettingsFileService, this computer's approvals and plug-in
/// library kept out of both, and a malformed file refused with nothing changed), and the Check now row's click reaching the main window's update command.
/// Owns: these checks. Does not own: the file rules (SettingsFileService, SettingsValidator) or the rows of the window (PreferencesWindowTests).
/// Tests: this class.
/// </summary>
public class PreferencesSettingsTransferTests
{
    private const string RestoreWindowKey = "general.restorewindow";

    private static bool RestoreWindowOf(PreferencesWindow window) =>
        PreferencesCatalog.Build(window.Working).Single(r => r.Key == RestoreWindowKey).Get() is true;

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "tf-prefs-transfer-" + Guid.NewGuid().ToString("N") + ".json");

    /// <summary>Export writes the working settings; importing that file into another window stages the same values.</summary>
    [AvaloniaFact]
    public void ExportedSettingsImportBackWithTheSameValues()
    {
        var path = TempFile();
        try
        {
            var source = new PreferencesWindow(new AvaloniaDialogHost(), new AppSettings());
            source.Write(RestoreWindowKey, false);
            source.ExportSettingsTo(path);

            var target = new PreferencesWindow(new AvaloniaDialogHost(), new AppSettings());
            Assert.True(target.ImportSettingsFrom(path));
            Assert.False(RestoreWindowOf(target));
            Assert.Equal("Settings imported · review, then Apply", target.StatusText);
        }
        finally { File.Delete(path); }
    }

    private const string LocalPlugin = @"C:\tf-local-only\plugin.dll", LocalFolder = @"C:\tf-local-only\Audio";

    /// <summary>Settings whose approvals, plug-in library and crash lists all name <paramref name="plugin"/> and <paramref name="folder"/>.</summary>
    private static AppSettings WithLocalState(string plugin, string folder)
    {
        var settings = new AppSettings();
        settings.Plugins.ApprovedPluginPaths.Add(plugin);
        settings.Plugins.TrustRecords.Add(new PluginFingerprint { Path = plugin, Sha256 = "ab" });
        settings.Plugins.ScanCache.Add(new KnownPlugin { Name = "Plug", Path = plugin });
        settings.Plugins.Probed.Add(new KnownPlugin { Name = "Plug", Path = plugin });
        settings.Plugins.Quarantined.Add(plugin);
        settings.Plugins.CrashProne.Add(plugin);
        settings.Audio.ApprovedMedia.Add(new MediaApproval { Folder = folder });
        return settings;
    }

    /// <summary>Every path the machine-local slots hold, slot by slot.</summary>
    private static string[] LocalState(AppSettings s) =>
        s.Plugins.ApprovedPluginPaths.Concat(s.Plugins.TrustRecords.Select(r => r.Path)).Concat(s.Plugins.ScanCache.Select(k => k.Path))
            .Concat(s.Plugins.Probed.Select(k => k.Path)).Concat(s.Plugins.Quarantined).Concat(s.Plugins.CrashProne)
            .Concat(s.Audio.ApprovedMedia.Select(a => a.Folder)).ToArray();

    /// <summary>
    /// A file that carries approvals, a plug-in library and an emptied quarantine (as files exported by older versions do) gives its
    /// preferences only: the working and the live settings keep this computer's approvals, library and crash lists.
    /// </summary>
    [AvaloniaFact]
    public void ImportTakesPreferencesButNotApprovalsOrThePluginLibrary()
    {
        var path = TempFile();
        try
        {
            var theirs = WithLocalState(@"C:\tf-theirs\plugin.dll", @"C:\tf-theirs\Audio");
            theirs.Plugins.Quarantined.Clear();
            theirs.Plugins.CrashProne.Clear();
            PreferencesCatalog.Build(theirs).Single(r => r.Key == RestoreWindowKey).Set(false);
            SettingsFileService.SaveAtomic(path, theirs);
            Assert.Contains(@"C:\tf-theirs\plugin.dll", SettingsFileService.Load(path).Plugins.ApprovedPluginPaths);   // the file does carry an approval

            var mine = WithLocalState(LocalPlugin, LocalFolder);
            var before = LocalState(mine);
            var window = new PreferencesWindow(new AvaloniaDialogHost(), mine);
            Assert.True(window.ImportSettingsFrom(path));

            Assert.False(RestoreWindowOf(window));
            Assert.Equal(before, LocalState(window.Working));
            Assert.Equal(before, LocalState(window.Saved));
        }
        finally { File.Delete(path); }
    }

    /// <summary>An exported file holds none of this computer's approvals, plug-in library or crash lists (every slot is empty); the working settings keep them.</summary>
    [AvaloniaFact]
    public void ExportLeavesOutApprovalsAndThePluginLibraryAndTheWorkingSettingsKeepThem()
    {
        var path = TempFile();
        try
        {
            var mine = WithLocalState(LocalPlugin, LocalFolder);
            var before = LocalState(mine);
            var window = new PreferencesWindow(new AvaloniaDialogHost(), mine);
            window.ExportSettingsTo(path);

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("tf-local-only", text);
            var root = JsonNode.Parse(text)!;
            // The plug-in slots are the ones the Reset app window's Plug-in library tick owns: both lists name the same slots.
            foreach (var slot in ResetAppSettingsFile.OwnedPaths(ResetAppSettingsGroup.PluginLibrary).Append("Audio.ApprovedMedia"))
                Assert.Empty(slot.Split('.').Aggregate(root, (node, key) => node[key]!).AsArray());
            Assert.Equal(before, LocalState(window.Working));
        }
        finally { File.Delete(path); }
    }

    /// <summary>A file that is not complete JSON is refused: the status line says why, the working settings are the same object with no pending change.</summary>
    [AvaloniaFact]
    public void MalformedSettingsFileIsRefusedAndNothingChanges()
    {
        var path = TempFile();
        try
        {
            File.WriteAllText(path, "{ \"General\": ");
            var window = new PreferencesWindow(new AvaloniaDialogHost(), new AppSettings());
            var working = window.Working;
            var before = RestoreWindowOf(window);
            var pendingBefore = window.PendingChanges();

            Assert.False(window.ImportSettingsFrom(path));
            Assert.StartsWith("Import failed", window.StatusText);
            Assert.Same(working, window.Working);
            Assert.Equal(before, RestoreWindowOf(window));
            Assert.Equal(pendingBefore, window.PendingChanges());
        }
        finally { File.Delete(path); }
    }

    /// <summary>The Check now button, clicked, runs the main window's update command through the row actions.</summary>
    [AvaloniaFact]
    public void CheckNowButtonRunsTheUpdateCommand()
    {
        var ran = new List<string>();
        var actions = new PreferencesRowActions { RunCommand = ran.Add, ManageLinkedAudio = _ => Task.CompletedTask, ManageQuarantine = _ => Task.CompletedTask };
        var window = new PreferencesWindow(new AvaloniaDialogHost(), new AppSettings(), actions);
        window.ShowPage(SettingsCatalog.General);

        var button = Assert.IsType<Button>(window.EditorOf("general.checknow"));
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Assert.Equal(new[] { "Help.CheckForUpdates" }, ran);
    }
}
