using NAudio.Wave;

namespace TabForge.AudioEngine.Audio;

// Owns: opening one clip file as float samples: the managed MP3/OGG decoder first; on Windows Media Foundation with an exact seek
//     (WindowsMediaFoundationClipDecoder) for FLAC, M4A, WMA and any other compressed file; NAudio's file reader for WAV/AIFF (exact readers),
//     off Windows, and when the others reject the file.
// Does not own: resampling, channel mixing or the stretch (ClipPlayer).
// Tests: AudioDecoderTests (the decoder seam).
internal sealed class ClipReader : ISampleProvider, IDisposable
{
    private readonly IAudioDecoder? _decoder;
    private readonly AudioFileReader? _file;

    public ClipReader(string path)
    {
        _decoder = AudioDecoders.TryOpenManaged(path) ?? TryOpenMediaFoundation(path);
        if (_decoder is null)
        {
            AudioDecoders.ThrowIfUnreadableHere(path);
            _file = new AudioFileReader(path);
        }
        WaveFormat = _decoder is { } d ? WaveFormat.CreateIeeeFloatWaveFormat(d.SampleRate, d.Channels) : _file!.WaveFormat;
    }

    // NAudio's Media Foundation reader ignores or misplaces a jump in a FLAC file and reports the asked place anyway (the clip then plays
    // from the file's start while the log says otherwise): every compressed file it would read goes through the exact-seek decoder instead.
    private static IAudioDecoder? TryOpenMediaFoundation(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var ext = Path.GetExtension(path);
        if (ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) || ext.Equals(".aif", StringComparison.OrdinalIgnoreCase) || ext.Equals(".aiff", StringComparison.OrdinalIgnoreCase)) return null;
        try { return new WindowsMediaFoundationClipDecoder(path); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;   // not readable this way: NAudio's reader reports or plays it
        }
    }

    public WaveFormat WaveFormat { get; }
    public TimeSpan TotalTime => _decoder?.TotalTime ?? _file!.TotalTime;
    public TimeSpan CurrentTime
    {
        get => _decoder?.Time ?? _file!.CurrentTime;
        set
        {
            if (_decoder is null) _file!.CurrentTime = value;
            else if (value > TimeSpan.Zero) _decoder.Seek(value); // a fresh decoder already starts at 0 (a managed seek to 0 can drop the first block)
        }
    }

    public int Read(float[] buffer, int offset, int count) => _decoder is not null ? _decoder.Read(buffer, offset, count) : _file!.Read(buffer, offset, count);
    public void Dispose() { _decoder?.Dispose(); _file?.Dispose(); }
}
