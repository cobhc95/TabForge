using System.Globalization;

namespace TabForge.Platform;

// Owns: how much physical memory this computer has free now, on each OS.
// Does not own: what is done with the answer (DrumSeparator's low-memory note) or the native calls (Platform/Windows and Platform/Mac).
// Tests: SystemMemoryTests.
/// <summary>The free physical memory. Unknown counts as plenty (<see cref="ulong.MaxValue"/>), so nobody is warned because a reading failed.</summary>
public static class SystemMemory
{
    private const string LinuxMemoryFile = "/proc/meminfo";

    /// <summary>Bytes of physical memory that can be used now without swapping.</summary>
    public static ulong Available()
    {
#if WINDOWS
        return Windows.WindowsMemoryStatus.Available() ?? ulong.MaxValue;
#else
        if (OperatingSystem.IsMacOS()) return Mac.MacMemoryStatus.Available() ?? ulong.MaxValue;
        if (!OperatingSystem.IsLinux()) return ulong.MaxValue;
        try { return FromMemInfo(File.ReadLines(LinuxMemoryFile)) ?? ulong.MaxValue; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ulong.MaxValue; }
#endif
    }

    /// <summary>The MemAvailable line of /proc/meminfo ("MemAvailable:   12345 kB") in bytes; null without one.</summary>
    internal static ulong? FromMemInfo(IEnumerable<string> lines)
    {
        const string key = "MemAvailable:";
        foreach (var line in lines)
        {
            if (!line.StartsWith(key, StringComparison.Ordinal)) continue;
            var number = line[key.Length..].Trim().Split(' ')[0];
            return ulong.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var kilobytes) ? kilobytes * 1024 : null;
        }
        return null;
    }
}
