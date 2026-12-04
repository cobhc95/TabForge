using TabForge.Audio.Contracts.Midi;
using TabForge.Audio.Contracts.Midi.Processors;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the namespace of the MIDI types shared through Audio.Contracts (they use its Midi namespace and must not claim Core's or the engine's).
/// Does not own: the processor behaviour (the MIDI tests).
/// Tests: this class.
/// </summary>
public sealed class MidiNamespaceTests
{
    [Fact]
    public void SharedMidiTypesUseTheContractsNamespace()
    {
        Assert.Equal("TabForge.Audio.Contracts.Midi", typeof(MidiBuffer).Namespace);
        Assert.Equal("TabForge.Audio.Contracts.Midi", typeof(MidiProcessorChain).Namespace);
        Assert.Equal("TabForge.Audio.Contracts.Midi", typeof(IMidiProcessor).Namespace);
        Assert.Equal("TabForge.Audio.Contracts.Midi", typeof(IPluginInstance).Namespace);
        Assert.Equal("TabForge.Audio.Contracts.Midi.Processors", typeof(ScaleSnapProcessor).Namespace);
    }
}
