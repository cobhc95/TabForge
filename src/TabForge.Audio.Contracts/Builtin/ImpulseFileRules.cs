namespace TabForge.Audio.Contracts.Builtin;

// Owns: which impulse-response files the IR Loader may open: plain audio-file paths, and network folders only after the user chose a file there.
// Does not own: the list of allowed folders (PluginSettings.ImpulseFolders), reading the file (IrWaveFile), linked audio clips (MediaPathPolicy, ClipPathGuard).
// Tests: ImpulseFileRulesTests.
/// <summary>
/// A song, preset or FX chain from someone else can name any impulse-response file. Opening a path on another computer makes Windows sign in there with
/// the user's account, so such a path is opened only when the user picked a file from that folder before. Nothing here touches the network.
/// </summary>
public static class ImpulseFileRules
{
    /// <summary>The most folders remembered and sent to the engine.</summary>
    public const int MaxFolders = 64;

    /// <summary>What the IR Loader says about a file on a network folder that was not allowed.</summary>
    public const string NetworkText = "is on a network folder. Choose the file again in the IR Loader window to allow that folder.";

    /// <summary>True when <paramref name="path"/> may be opened; otherwise <paramref name="reason"/> says why not, worded to follow the file's name.</summary>
    public static bool IsAllowed(string path, IReadOnlyCollection<string> folders, out string reason)
    {
        if (!ClipPathGuard.IsAllowed(path, out var refused)) { reason = $"is not opened ({refused})."; return false; }
        reason = "";
        if (!IsNetwork(path)) return true;
        var full = Full(path);
        foreach (var folder in folders)
            if (folder.Length > 0 && full.StartsWith(Full(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        reason = NetworkText;
        return false;
    }

    /// <summary>True for a UNC path and for a drive letter mapped to a network folder (Windows only: elsewhere a share is mounted by the user, like a disk).</summary>
    public static bool IsNetwork(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var full = Full(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return Path.GetPathRoot(full) is { Length: > 0 } root && new DriveInfo(root).DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; } // Not logged: not a drive: the read reports the missing file
    }

    private static string Full(string path)
    {
        try { return Path.GetFullPath(path.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return path.Trim(); } // Not logged: a path that cannot resolve is compared as written
    }
}
