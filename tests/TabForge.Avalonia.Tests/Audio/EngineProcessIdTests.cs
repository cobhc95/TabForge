using System.Diagnostics;
using System.Reflection;
using TabForge.Audio;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: reading the engine's process id while the engine ends on another thread: its clean-up disposes the Process between the check and the read,
//   and the read then says "no engine" instead of throwing out of a Sync on the UI thread (seen intermittently in AvaloniaPlaybackHostTests).
// Does not own: starting or ending the engine (AudioEngineClient.Lifecycle).
// Tests: AudioEngineClient.EngineProcessId.
public sealed class EngineProcessIdTests
{
    [Fact]
    public void AProcessLetGoMeanwhileReadsAsNoEngine()
    {
        using var client = new AudioEngineClient(new TabForge.Plugins.PluginTrust());
        var field = typeof(AudioEngineClient).GetField("_process", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var gone = new Process();   // what a disposed engine Process answers too: "No process is associated with this object"
        field.SetValue(client, gone);
        try { Assert.Null(client.EngineProcessId); }
        finally { field.SetValue(client, null); }
    }
}
