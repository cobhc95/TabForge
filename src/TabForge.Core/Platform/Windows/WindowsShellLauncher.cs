using System.Diagnostics;

namespace TabForge.Platform.Windows;

// Owns: the Windows shell calls behind IShellLauncher: the shell's own "open" for folders and web addresses.
/// <summary>The Windows adapter of <see cref="IShellLauncher"/>.</summary>
public sealed class WindowsShellLauncher : IShellLauncher
{
    public bool OpenFolder(string folder) => Directory.Exists(folder) && Shell(folder);
    public bool OpenUrl(string url) => ShellCommands.IsWebAddress(url) && Shell(url);

    private static bool Shell(string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }   // Not logged: the caller reports the refusal
    }
}
