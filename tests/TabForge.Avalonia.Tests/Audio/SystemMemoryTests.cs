using System;
using TabForge.Platform;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the free-memory reading: a believable number on the running system, and the parsing of Linux's /proc/meminfo.
public class SystemMemoryTests
{
    [Fact]
    public void ThisSystemAnswersWithABelievableNumber() => Assert.InRange(SystemMemory.Available(), 1UL << 20, 1UL << 45);   // more than 1 MB, less than 32 TB: "unknown" would be the largest number there is

    [Fact]
    public void LinuxMemInfoIsReadInBytes()
    {
        Assert.Equal(12345678UL * 1024, SystemMemory.FromMemInfo(new[] { "MemTotal:       32768000 kB", "MemFree:          100000 kB", "MemAvailable:   12345678 kB" }));
        Assert.Null(SystemMemory.FromMemInfo(new[] { "MemTotal: 1 kB" }));
        Assert.Null(SystemMemory.FromMemInfo(new[] { "MemAvailable: much" }));
    }
}
