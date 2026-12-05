using TabForge.Audio.Contracts;

namespace TabForge.Playback;

// Owns: the temporary per-channel programs of PlaybackEngine's instrument picker preview (-1: none), read by the scheduler thread and
//   written by the owner thread through Volatile only: no lock, no allocation.
// Does not own: sending a program to the output or when a preview begins and ends (PlaybackEngine.ProgramPreview.cs).
// Tests: InstrumentChoiceTests.
internal sealed class PlaybackEngineProgramPreview
{
    private readonly int[] _programs = Enumerable.Repeat(-1, 16).ToArray();

    /// <summary>The channel's preview program, or -1 when none is active.</summary>
    internal int Of(int channel) => Volatile.Read(ref _programs[channel & 0x0F]);

    /// <summary>Sets the channel's preview program (-1: none).</summary>
    internal void Set(int channel, int program) => Volatile.Write(ref _programs[channel & 0x0F], program);

    /// <summary>Drops every preview: a timeline compiled from the whole song already carries its programs.</summary>
    internal void Clear()
    {
        for (var channel = 0; channel < _programs.Length; channel++) Volatile.Write(ref _programs[channel], -1);
    }

    /// <summary>The program to send for a channel message: the channel's preview for a program change while one is active, else <paramref name="data1"/>.</summary>
    internal int For(int status, int data1)
    {
        if ((status & 0xF0) != MidiStatus.ProgramChange) return data1;
        var p = Volatile.Read(ref _programs[status & 0x0F]);
        return p >= 0 ? p : data1;
    }
}
