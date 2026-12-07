using System;
using System.Diagnostics;
using TabForge.Audio.Contracts.Platform;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: proving plug-in helper processes start without a compatibility layer inherited from their parent.
// Does not own: the helpers themselves (Vst32BridgeBlockTests, Vst32Native64Tests run them).
// Tests: ChildEnvironment, Vst32Bridge.ProbeStartInfo, EngineStartInfo.
public sealed class ChildEnvironmentTests
{
    [Fact]
    public void AnInheritedCompatibilityLayerIsTakenOutAndOtherVariablesStay()
    {
        var start = new ProcessStartInfo("helper.exe") { UseShellExecute = false };
        start.Environment[ChildEnvironment.CompatLayer] = "HighDpiAware";
        start.Environment["TF_KEEP"] = "1";
        ChildEnvironment.Clean(start);
        Assert.False(start.Environment.ContainsKey(ChildEnvironment.CompatLayer));
        Assert.Equal("1", start.Environment["TF_KEEP"]);
    }

    [Fact]
    public void ThePluginProbeStartsWithoutTheParentsCompatibilityLayer()
    {
        var before = Environment.GetEnvironmentVariable(ChildEnvironment.CompatLayer);
        try
        {
            Environment.SetEnvironmentVariable(ChildEnvironment.CompatLayer, "HighDpiAware");
            var start = TabForge.AudioEngine.Isolation.Vst32Bridge.ProbeStartInfo("helper.exe", "plugin.dll", new string('0', 64));
            Assert.False(start.Environment.ContainsKey(ChildEnvironment.CompatLayer));
        }
        finally { Environment.SetEnvironmentVariable(ChildEnvironment.CompatLayer, before); }
    }

    // The engine hosts the editors of plug-ins that are not isolated in its own process: it must not run DPI-scaled either.
    [Fact]
    public void TheAudioEngineStartsWithoutTheParentsCompatibilityLayer()
    {
        var before = Environment.GetEnvironmentVariable(ChildEnvironment.CompatLayer);
        try
        {
            Environment.SetEnvironmentVariable(ChildEnvironment.CompatLayer, "HighDpiAware");
            var start = TabForge.Audio.EngineStartInfo.For("engine.exe", "s1", 1, System.IO.Path.GetTempPath());
            Assert.False(start.Environment.ContainsKey(ChildEnvironment.CompatLayer));
        }
        finally { Environment.SetEnvironmentVariable(ChildEnvironment.CompatLayer, before); }
    }
}
