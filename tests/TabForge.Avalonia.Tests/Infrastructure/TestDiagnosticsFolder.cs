using System;
using System.IO;
using System.Runtime.CompilerServices;
using TabForge.Audio;
using TabForge.Audio.Contracts.Platform;
using TabForge.Services.Files;
using TabForge.Services.Log;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: pointing this test run's Diagnostics folder (errors.log, the opt-in traces, the logs of the engines it starts) at a temp folder, so a run
//   never writes into the user's own %LOCALAPPDATA%\TabForge\Diagnostics; an explicit value from the environment wins.
// Does not own: the folder rule itself (UserPaths.Diagnostics) or a test's own profile (UserPaths.SetProfile).
// Tests: TestDiagnosticsFolderTests.
internal static class TestDiagnosticsFolder
{
    [ModuleInitializer]
    internal static void Init()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UserPaths.DiagnosticsVariable))) return;
        Environment.SetEnvironmentVariable(UserPaths.DiagnosticsVariable, Path.Combine(Path.GetTempPath(), "TabForge.Tests", "Diagnostics"));   // this process only
    }
}

[Collection("UserPaths")]
public sealed class TestDiagnosticsFolderTests
{
    [Fact]
    public void ATestRunKeepsItsLogsOutOfTheUsersDiagnosticsFolderAndAProfileStillWins()
    {
        var before = UserPaths.ProfileRoot;
        try
        {
            UserPaths.SetProfile(null);
            var folder = UserPaths.Diagnostics;
            Assert.StartsWith(Path.GetTempPath(), folder, StringComparison.OrdinalIgnoreCase);
            Assert.False(folder.StartsWith(AppFolders.Current.Data, StringComparison.OrdinalIgnoreCase), $"the test run logs into the user's folder: {folder}");
            Assert.Equal(Path.Combine(folder, "errors.log"), FilePathPolicy.DefaultDiagnosticsPath("errors.log"));
            Assert.Equal(Path.Combine(folder, "trace-ui.log"), Trace.PathFor(Trace.Ui));
            Assert.StartsWith(folder, EngineStartInfo.LogPathFor(UserPaths.Diagnostics, "session"), StringComparison.OrdinalIgnoreCase);

            var line = "test-diagnostics-" + Guid.NewGuid().ToString("N");
            Trace.Error(Trace.Ui, line);   // a swallowed error of a test lands in the run's own errors.log (or the file it just rotated to)
            Assert.True(Holds(Path.Combine(folder, "errors.log"), line) || Holds(Path.Combine(folder, "errors.1.log"), line));

            var profile = Path.Combine(Path.GetTempPath(), "tf-diagnostics-profile");
            UserPaths.SetProfile(profile);
            Assert.Equal(Path.Combine(Path.GetFullPath(profile), "Diagnostics"), UserPaths.Diagnostics);
        }
        finally { UserPaths.SetProfile(before); }
    }

    private static bool Holds(string path, string text)
    {
        if (!File.Exists(path)) return false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Contains(text, StringComparison.Ordinal);
    }
}
