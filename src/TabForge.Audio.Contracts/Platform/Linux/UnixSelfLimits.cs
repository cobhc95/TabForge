using System.Runtime.InteropServices;

namespace TabForge.Audio.Contracts.Platform;

// Owns: the kernel limits the import worker sets on itself on Linux and macOS before it parses (setrlimit: data size and CPU seconds), so a
//   burst between the parent's polls (PolledLimitChildGuard, kept) is stopped by the kernel. In the Linux platform folder so the portability
//   guard does not count the libc import; it compiles everywhere and does nothing on Windows (the Job Object holds the worker there).
// Why RLIMIT_DATA, not RLIMIT_AS: the .NET GC reserves far more address space than it commits; Linux counts private writable mappings
//   (committed memory) in RLIMIT_DATA. macOS accepts the call but does not hold mmap to it, so there the polled guard stays the memory limit.
// Does not own: the parent's polled guard or the Windows Job Object (ChildProcessJob).
// Tests: ImportSecurityReviewTests (the limit values; the call itself can only run on Linux or macOS).
/// <summary>Kernel limits a worker process puts on itself (Linux and macOS).</summary>
public static class UnixSelfLimits
{
    private const int RlimitCpu = 0, RlimitData = 2;   // the same numbers on Linux and macOS
    /// <summary>Room above the memory limit for the runtime's own committed memory (thread stacks, JIT, native heaps).</summary>
    internal const long DataHeadroomBytes = 1L << 30;
    /// <summary>Seconds between the soft CPU limit (SIGXCPU) and the hard one (SIGKILL).</summary>
    internal const int CpuGraceSeconds = 5;

    /// <summary>The data-size limit in bytes and the CPU limit in whole seconds for a worker held to <paramref name="memoryLimitBytes"/> and
    /// <paramref name="cpuTimeLimit"/>.</summary>
    internal static (ulong DataBytes, ulong CpuSeconds) Values(long memoryLimitBytes, TimeSpan cpuTimeLimit) =>
        ((ulong)Math.Max(0, memoryLimitBytes) + DataHeadroomBytes, (ulong)Math.Max(1, Math.Ceiling(cpuTimeLimit.TotalSeconds)));

    /// <summary>Sets both limits on this process (never above a hard limit already set); false on Windows or when the kernel refuses.</summary>
    public static bool Apply(long memoryLimitBytes, TimeSpan cpuTimeLimit)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return false;
        var (data, cpu) = Values(memoryLimitBytes, cpuTimeLimit);
        try { return Lower(RlimitData, data, data) & Lower(RlimitCpu, cpu, cpu + CpuGraceSeconds); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private static bool Lower(int resource, ulong soft, ulong hard)
    {
        if (getrlimit(resource, out var now) != 0) return false;
        var limit = new Rlimit { Max = Math.Min(hard, now.Max) };
        limit.Current = Math.Min(soft, limit.Max);
        return setrlimit(resource, ref limit) == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rlimit
    {
        public ulong Current, Max;   // rlim_t is 64-bit on 64-bit Linux and on macOS; RLIM_INFINITY is all ones, so Min keeps a finite value
    }

    [DllImport("libc", SetLastError = true)] private static extern int getrlimit(int resource, out Rlimit limit);
    [DllImport("libc", SetLastError = true)] private static extern int setrlimit(int resource, ref Rlimit limit);
}
