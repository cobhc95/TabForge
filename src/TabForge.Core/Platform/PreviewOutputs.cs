using NAudio.Wave;

namespace TabForge.Platform;

// Owns: opening the default output of this OS for a short preview outside the song's audio engine.
// Does not own: the outputs themselves (NAudio's WaveOutEvent on Windows, PortablePreviewOutput elsewhere).
// Tests: DrumPreviewPlayerTests.
internal static class PreviewOutputs
{
    /// <summary>An output that plays <paramref name="source"/> once <see cref="IWavePlayer.Play"/> is called; throws when there is none.</summary>
    public static IWavePlayer Open(ISampleProvider source)
    {
#if WINDOWS
        var output = new WaveOutEvent();
        try { output.Init(source); }
        catch { output.Dispose(); throw; }
        return output;
#else
        if (Audio.Contracts.Platform.TfPortable.Current is not { } library) throw new InvalidOperationException("The system audio library (tfportable) is not installed next to TabForge.");
        return new Portable.PortablePreviewOutput(library, source);
#endif
    }
}
