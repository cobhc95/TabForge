using System;
using TabForge.AudioEngine.Isolation;

namespace TabForge.Avalonia.Views.Fx;

// Owns: the editor's one door to the bundled Wine runtime (Linux): its first-run setup before a bridged plug-in is identified. The setup runs in the editor
//   process on purpose (off the UI thread, behind a "preparing" status), so a first run that takes minutes is not read as a probe timeout.
// Does not own: the runtime, its prefix and its setup lock (WineRuntime in the engine), the probe (PluginCatalog), who waits and what the status says (the callers).
// Tests: ArchitectureGuardTests.EditorNamesTheEngineOnlyAtItsEntryPoints (the only editor file allowed to name the engine); the setup itself: WineRuntimeLinuxTests.
internal static class WineSetup
{
    /// <summary>The first-run setup of the Wine this build ships, to run off the UI thread; null when it ships none. Locating starts no process.</summary>
    public static Action? Locate() => WineRuntime.Locate() is { } runtime ? () => Run(runtime) : null;

    /// <summary>Locates and prepares in one step, off the UI thread; with no Wine shipped only the stale blocks are swept.</summary>
    public static void Prepare() => Run(WineRuntime.Locate());

    // Throws one readable error for a broken, read-only or full prefix.
    private static void Run(WineRuntime? runtime)
    {
        WineRuntime.SweepStaleBlocks();
        runtime?.EnsureReady();
    }
}
