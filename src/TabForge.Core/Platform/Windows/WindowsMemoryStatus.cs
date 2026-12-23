using System.Runtime.InteropServices;

namespace TabForge.Platform.Windows;

// Owns: the free physical memory Windows reports (GlobalMemoryStatusEx).
// Does not own: choosing the reader of this OS (SystemMemory).
// Tests: SystemMemoryTests.
internal static class WindowsMemoryStatus
{
    /// <summary>Free physical memory in bytes, or null when Windows does not answer.</summary>
    public static ulong? Available()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? status.AvailablePhysical : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
