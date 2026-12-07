using System.Diagnostics;

namespace TabForge.Audio.Contracts.Platform;

// Owns: the environment a plug-in or engine helper process must not inherit from its parent (a Windows compatibility layer).
// Does not own: starting the processes (RemotePlugin, Vst32Bridge, PluginCatalog, EngineStartInfo) or their job limits (ChildProcessJob).
// Tests: ChildEnvironmentTests.
/// <summary>Takes out of a child's environment what belongs to the parent alone.</summary>
public static class ChildEnvironment
{
    /// <summary>
    /// Windows' compatibility assistant can mark a program (TabForge, or a test runner) with a layer such as HIGHDPIAWARE; Windows
    /// then sets <c>__COMPAT_LAYER</c> in that process, and every child started from it inherits the layer. A plug-in host or its editor
    /// window would then run DPI-scaled against its own manifest, so the helpers start without it.
    /// </summary>
    public const string CompatLayer = "__COMPAT_LAYER";

    /// <summary>Removes the parent-only variables from <paramref name="start"/> (which must not use the shell) and returns it.</summary>
    public static ProcessStartInfo Clean(ProcessStartInfo start)
    {
        start.Environment.Remove(CompatLayer);
        return start;
    }
}
