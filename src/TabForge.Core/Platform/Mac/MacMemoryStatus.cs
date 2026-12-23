using System.Runtime.InteropServices;

namespace TabForge.Platform.Mac;

// Owns: the free physical memory of a Mac, from the kernel's page counts (host_statistics64).
// Does not own: choosing the reader of this OS (SystemMemory).
// Tests: SystemMemoryTests (macOS only).
internal static class MacMemoryStatus
{
    private const int VmInfo64 = 4;              // HOST_VM_INFO64
    private const int Words = 38;                // HOST_VM_INFO64_COUNT: vm_statistics64 in 32-bit words
    private const int FreePages = 0, InactivePages = 2;   // the struct starts with free, active, inactive and wired page counts

    /// <summary>Free and inactive (reusable) pages in bytes, or null when the kernel does not answer.</summary>
    public static unsafe ulong? Available()
    {
        var words = stackalloc uint[Words * 2];   // room for a later, longer struct
        var count = (uint)Words;
        try
        {
            if (host_statistics64(mach_host_self(), VmInfo64, words, ref count) != 0) return null;
            return ((ulong)words[FreePages] + words[InactivePages]) * (ulong)Environment.SystemPageSize;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [DllImport("libSystem")] private static extern uint mach_host_self();
    [DllImport("libSystem")] private static extern unsafe int host_statistics64(uint host, int flavor, uint* info, ref uint count);
}
