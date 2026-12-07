using TabForge.Audio.Contracts.Platform;
using TabForge.Platform;
using TabForge.Services.App;

namespace TabForge.Services.Files;

// Owns: the one place that resolves every per-user folder.
// Does not own: what is stored in them, or where each operating system keeps the defaults (IAppFolders).
// Tests: TabForge.Avalonia.Tests.TestDiagnosticsFolderTests (the Diagnostics folder of a test run), SelfTestProfileOwnerIdTests.
/// <summary>
/// The one place that resolves every per-user folder (settings, plug-in approvals and scan cache, chain states, presets, drum maps,
/// templates, recent files (inside settings), recovery, autosave, crash logs and diagnostics). By default these are
/// %APPDATA%\TabForge and %LOCALAPPDATA%\TabForge; with <c>--profile &lt;folder&gt;</c> everything lives under that folder instead and the
/// real user folders are never read or written (for test runs that must leave the user's own data untouched).
/// </summary>
public static class UserPaths
{
    public const string ProfileSwitch = "--profile";

    // Not reset by SelfTestProfile.Dispose: the process exits after the self-test.
    /// <summary>The folder given with <c>--profile</c>, or null for the normal per-user locations.</summary>
    public static string? ProfileRoot { get; private set; }

    public static bool IsProfile => ProfileRoot is not null;

    /// <summary>True when <c>--profile</c> points at the real %APPDATA% or %LOCALAPPDATA% TabForge folder (so it is not a test profile at all).</summary>
    public static bool ProfileIsRealUserFolder => ProfileRoot is { } p
        && new[] { AppFolders.Current.Settings, AppFolders.Current.Data }
            .Any(f => string.Equals(Path.TrimEndingDirectorySeparator(p), f, PathComparer.Comparison));

    /// <summary>Roaming data: settings.json, plug-in library, chain states, presets, drum maps, templates.</summary>
    public static string Roaming => ProfileRoot ?? AppFolders.Current.Settings;

    /// <summary>Local data: Recovery (autosave), Diagnostics (crash logs, self-test logs).</summary>
    public static string Local => ProfileRoot ?? AppFolders.Current.Data;

    public static string SettingsFile => Path.Combine(Roaming, "settings.json");
    public static string Templates => Path.Combine(Roaming, "Templates");
    public static string Recovery => Path.Combine(Local, "Recovery");
    /// <summary>Crash, engine and self-test logs: Diagnostics inside a <c>--profile</c> folder, else the folder a test run names in
    /// <see cref="DiagnosticsVariable"/>, else the system's log folder (AppFolders.Logs).</summary>
    public static string Diagnostics => ProfileRoot is { } profile ? Path.Combine(profile, "Diagnostics")
        : Environment.GetEnvironmentVariable(DiagnosticsVariable) is { Length: > 0 } folder && Path.IsPathFullyQualified(folder) ? folder
        : AppFolders.Current.Logs;

    /// <summary>
    /// Test seam: a run without a profile (the unit tests) names its own Diagnostics folder here, so its errors.log, traces and engine logs stay
    /// out of the user's; the processes it starts inherit it. A profile wins, and without the variable nothing changes.
    /// </summary>
    public const string DiagnosticsVariable = "TABFORGE_DIAGNOSTICS_DIR";

    /// <summary>Test seam: sets or clears the profile folder.</summary>
    internal static void SetProfile(string? folder) =>
        ProfileRoot = string.IsNullOrWhiteSpace(folder) ? null : Path.GetFullPath(folder);

    /// <summary>Self-test runs: keeps an explicit <c>--profile</c>, otherwise uses a fresh temp folder so no test writes to the user's real settings or logs. Dispose the result to delete the temp folder.</summary>
    public static SelfTestProfile ApplySelfTestProfile(string[] args)
    {
        var rest = ApplyProfileArgument(args);
        if (IsProfile) return new SelfTestProfile(rest, null);
        var profile = new SelfTestProfile(rest, Path.Combine(Path.GetTempPath(), SelfTestProfile.FolderPrefix + Guid.NewGuid().ToString("N")));
        profile.SweepStale();
        SetProfile(profile.AutoFolder);
        return profile;
    }


    /// <summary>
    /// Finds <c>--profile &lt;folder&gt;</c> (also <c>--profile=&lt;folder&gt;</c>) in <paramref name="args"/>, activates it and returns the
    /// arguments without it. Safe to call more than once on the same arguments.
    /// </summary>
    public static string[] ApplyProfileArgument(string[] args)
    {
        var rest = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == ProfileSwitch && i + 1 < args.Length) { SetProfile(args[++i]); continue; }
            if (args[i].StartsWith(ProfileSwitch + "=", StringComparison.Ordinal)) { SetProfile(args[i][(ProfileSwitch.Length + 1)..]); continue; }
            rest.Add(args[i]);
        }
        return rest.ToArray();
    }
}
