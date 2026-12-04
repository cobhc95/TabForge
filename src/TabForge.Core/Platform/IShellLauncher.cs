using System.Diagnostics;
using TabForge.Audio.Contracts.Platform;

namespace TabForge.Platform;

// Owns: opening a folder or web address with the system's own program, per operating system.
// Does not own: choosing what to open, or the Avalonia launcher window code (FolderLauncher decides which to use).
// Tests: no dedicated test class.
/// <summary>Opens things with the system's default program. Every method answers false (never throws) when nothing could be started.</summary>
public interface IShellLauncher
{
    bool OpenFolder(string folder);

    /// <summary>Opens an http or https address in the default browser; any other scheme is refused.</summary>
    bool OpenUrl(string url);
}

/// <summary>One program start: no shell, every argument its own entry.</summary>
public sealed record ShellCommand(string Program, IReadOnlyList<string> Arguments);

/// <summary>The commands of the non-Windows launchers, as plain data so they can be checked on any machine.</summary>
public static class ShellCommands
{
    /// <summary>macOS: <c>open</c>. Linux: <c>xdg-open</c>. Null for Windows (its adapter uses the shell directly).</summary>
    public static ShellCommand? For(HostOs os, string target) => os switch
    {
        HostOs.MacOS => new ShellCommand("open", new[] { target }),
        HostOs.Linux => new ShellCommand("xdg-open", new[] { target }),
        _ => null,
    };

    /// <summary>True for an absolute http or https address.</summary>
    public static bool IsWebAddress(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}

/// <summary>The macOS and Linux launcher: starts <c>open</c> or <c>xdg-open</c> without a shell and without waiting for it.</summary>
public sealed class ProcessShellLauncher : IShellLauncher
{
    private readonly HostOs _os;

    public ProcessShellLauncher(HostOs os) => _os = os;

    public bool OpenFolder(string folder) => Directory.Exists(folder) && Run(folder);
    public bool OpenUrl(string url) => ShellCommands.IsWebAddress(url) && Run(url);

    private bool Run(string target)
    {
        if (ShellCommands.For(_os, target) is not { } command) return false;
        try
        {
            var start = new ProcessStartInfo(command.Program) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in command.Arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }   // Not logged: the caller reports the refusal
    }
}

/// <summary>The shell launcher of this system, chosen once at start-up.</summary>
public static class ShellLauncher
{
    public static IShellLauncher Current { get; } =
#if WINDOWS
        new Windows.WindowsShellLauncher();
#else
        new ProcessShellLauncher(HostSystem.Current);
#endif
}
