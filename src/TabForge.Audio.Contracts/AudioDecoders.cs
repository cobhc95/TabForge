using NLayer;
using NVorbis;

namespace TabForge.Audio.Contracts;

// Owns: the portable compressed-audio decode seam (IAudioDecoder) and the choice of decoder: NLayer for MP3, NVorbis for OGG; off Windows FLAC, M4A
//     and WMA too, through ffmpeg (FfmpegAudioDecoder) and on macOS the system decoder first (MacAudioFileDecoder); the message for a file nothing here reads.
// Does not own: the fallback for everything else (WAV/AIFF/FLAC/AAC/M4A/WMA stay on NAudio and, on Windows, Media Foundation: callers try this first, then their old reader).
// Tests: AudioDecoderTests.

/// <summary>A decoded audio file read as interleaved 32-bit float samples.</summary>
public interface IAudioDecoder : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    TimeSpan TotalTime { get; }
    /// <summary>Where the next <see cref="Read"/> starts.</summary>
    TimeSpan Time { get; }
    void Seek(TimeSpan time);
    /// <summary>Reads up to <paramref name="count"/> samples (all channels); 0 means the end.</summary>
    int Read(float[] buffer, int offset, int count);
}

public static class AudioDecoders
{
    /// <summary>True for the extensions the managed decoders handle (MP3, OGG).</summary>
    public static bool IsManagedFormat(string file)
    {
        var ext = Path.GetExtension(file);
        return ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Opens <paramref name="file"/> with a managed decoder (off Windows also FLAC, M4A and WMA, see <see cref="TryOpenSystem"/>), or returns null when its format is not one of them or the decoder rejects it (the
    /// caller then uses its fallback reader).</summary>
    public static IAudioDecoder? TryOpenManaged(string file)
    {
        if (!IsManagedFormat(file)) return TryOpenSystem(file);
        FileStream? stream = null;
        try
        {
            stream = File.OpenRead(file);
            return Path.GetExtension(file).Equals(".ogg", StringComparison.OrdinalIgnoreCase) ? new OggDecoder(stream) : new Mp3Decoder(stream);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            stream?.Dispose();
            return TryOpenSystem(file); // not decodable by the managed reader (corrupt, wrong container, locked): off Windows ffmpeg may read it, else the fallback reader reports or plays it
        }
    }

    /// <summary>True for the formats only a system decoder reads (FLAC, M4A, WMA): Media Foundation on Windows, AudioToolbox (the first two) and ffmpeg on macOS, ffmpeg on Linux.</summary>
    public static bool IsSystemFormat(string file)
    {
        var ext = Path.GetExtension(file);
        return ext.Equals(".flac", StringComparison.OrdinalIgnoreCase) || ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase) || ext.Equals(".wma", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Off Windows, throws a plain message for a FLAC, M4A or WMA file no decoder here could open, before the caller's fallback reader
    /// fails on the missing Windows library. Does nothing on Windows and for every other format.
    /// </summary>
    public static void ThrowIfUnreadableHere(string file)
    {
        if (OperatingSystem.IsWindows() || !IsSystemFormat(file)) return;
        var kind = Path.GetExtension(file).TrimStart('.').ToUpperInvariant();
        throw new NotSupportedException(Platform.FfmpegLocator.Find() is null
            ? $"Reading {kind} files needs ffmpeg, which is missing. Put ffmpeg next to TabForge or install it, or convert the file to WAV, MP3 or OGG."
            : $"This {kind} file could not be read. It may be damaged or protected; convert it to WAV, MP3 or OGG and add it again.");
    }

    /// <summary>Off Windows: macOS's own decoder for FLAC and M4A, then ffmpeg for every compressed format; null on Windows (the callers' readers do it), for
    /// other formats, and when each rejects the file.</summary>
    private static IAudioDecoder? TryOpenSystem(string file)
    {
        if (OperatingSystem.IsWindows() || Platform.FfmpegAudioDecoder.ContainerOf(file) is not { } container) return null;
        if (OperatingSystem.IsMacOS() && container is ("flac" or "mov") && OpenMac(file) is { } system) return system;
        return Platform.FfmpegLocator.Find() is { } ffmpeg ? OpenFfmpeg(ffmpeg, file) : null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static IAudioDecoder? OpenMac(string file)
    {
        try { return new Platform.MacAudioFileDecoder(file); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }   // missing framework, unreadable or damaged file: ffmpeg tries next
    }

    private static IAudioDecoder? OpenFfmpeg(string ffmpeg, string file)
    {
        try { return new Platform.FfmpegAudioDecoder(ffmpeg, file); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }   // unreadable or damaged file: the caller reports it
    }

    private sealed class Mp3Decoder : IAudioDecoder
    {
        private readonly Stream _stream;
        private readonly MpegFile _file;
        public Mp3Decoder(Stream stream) { _stream = stream; _file = new MpegFile(stream); }
        public int SampleRate => _file.SampleRate;
        public int Channels => _file.Channels;
        public TimeSpan TotalTime => _file.Duration;
        public TimeSpan Time => _file.Time;
        public void Seek(TimeSpan time) => _file.Time = time;
        public int Read(float[] buffer, int offset, int count) => _file.ReadSamples(buffer, offset, count);
        public void Dispose() { _file.Dispose(); _stream.Dispose(); }
    }

    private sealed class OggDecoder : IAudioDecoder
    {
        private readonly VorbisReader _reader;
        public OggDecoder(Stream stream) { _reader = new VorbisReader(stream, true); }
        public int SampleRate => _reader.SampleRate;
        public int Channels => _reader.Channels;
        public TimeSpan TotalTime => _reader.TotalTime;
        public TimeSpan Time => _reader.TimePosition;
        public void Seek(TimeSpan time) => _reader.TimePosition = time;
        public int Read(float[] buffer, int offset, int count) => _reader.ReadSamples(buffer, offset, count);
        public void Dispose() => _reader.Dispose();
    }
}
