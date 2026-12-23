using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace TabForge.Audio.Contracts.Platform;

// Owns: decoding FLAC and M4A (AAC, ALAC) on macOS through the system's AudioToolbox (ExtAudioFile), as interleaved 32-bit float at the file's own rate.
// Does not own: which files come here (AudioDecoders), Windows decoding (Media Foundation through NAudio), resampling.
// Threads: one reader per instance, used by one thread at a time, like the managed decoders.
// Tests: AudioDecoderTests (the buffer layout everywhere, a real FLAC on macOS); the packaged program's TestCompressedAudioReads.

/// <summary>The macOS system decoder behind <see cref="IAudioDecoder"/>; the constructor throws when macOS cannot open or decode the file.</summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacAudioFileDecoder : IAudioDecoder
{
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint FileDataFormat = 0x66666D74;     // 'ffmt'
    private const uint ClientDataFormat = 0x63666D74;   // 'cfmt'
    private const uint FileLengthFrames = 0x2366726D;   // '#frm'
    private const uint LinearPcm = 0x6C70636D;          // 'lpcm'
    private const uint FloatPacked = 0x1 | 0x8;         // kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, native byte order, interleaved

    [StructLayout(LayoutKind.Sequential)]
    private struct StreamFormat
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    // AudioBufferList with one AudioBuffer: the buffer holds a pointer, so C puts it at offset 8, four bytes after the count ends.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct BufferList
    {
        [FieldOffset(0)] public uint NumberBuffers;
        [FieldOffset(8)] public uint NumberChannels;
        [FieldOffset(12)] public uint DataByteSize;
        [FieldOffset(16)] public void* Data;
    }

    [DllImport(CoreFoundation)] private static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte* path, nint length, byte isDirectory);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr value);
    [DllImport(AudioToolbox)] private static extern int ExtAudioFileOpenURL(IntPtr url, out IntPtr file);
    [DllImport(AudioToolbox)] private static extern int ExtAudioFileDispose(IntPtr file);
    [DllImport(AudioToolbox)] private static extern int ExtAudioFileGetProperty(IntPtr file, uint property, ref uint size, void* data);
    [DllImport(AudioToolbox)] private static extern int ExtAudioFileSetProperty(IntPtr file, uint property, uint size, void* data);
    [DllImport(AudioToolbox)] private static extern int ExtAudioFileRead(IntPtr file, ref uint frames, BufferList* data);
    [DllImport(AudioToolbox)] private static extern int ExtAudioFileSeek(IntPtr file, long frame);

    private IntPtr _file;
    private readonly long _frames;
    private long _position;   // frames read so far (the next Read starts here)

    public MacAudioFileDecoder(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path);
        IntPtr url;
        fixed (byte* p = bytes) url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, p, bytes.Length, 0);
        if (url == IntPtr.Zero) throw new IOException("The file path could not be opened.");
        int status;
        try { status = ExtAudioFileOpenURL(url, out _file); }
        finally { CFRelease(url); }
        if (status != 0 || _file == IntPtr.Zero) throw new InvalidDataException($"macOS could not open the audio file (status {status}).");
        try
        {
            StreamFormat source = default;
            var size = (uint)sizeof(StreamFormat);
            Check(ExtAudioFileGetProperty(_file, FileDataFormat, ref size, &source), "read the format of");
            if (source.SampleRate < 1 || source.ChannelsPerFrame is 0 or > 64) throw new InvalidDataException("The audio file has no usable sample rate or channel count.");
            SampleRate = (int)Math.Round(source.SampleRate);
            Channels = (int)source.ChannelsPerFrame;
            var client = new StreamFormat
            {
                SampleRate = source.SampleRate, FormatId = LinearPcm, FormatFlags = FloatPacked, FramesPerPacket = 1,
                ChannelsPerFrame = source.ChannelsPerFrame, BitsPerChannel = 32, BytesPerFrame = 4 * source.ChannelsPerFrame, BytesPerPacket = 4 * source.ChannelsPerFrame,
            };
            Check(ExtAudioFileSetProperty(_file, ClientDataFormat, (uint)sizeof(StreamFormat), &client), "decode");
            long frames = 0;
            size = sizeof(long);
            Check(ExtAudioFileGetProperty(_file, FileLengthFrames, ref size, &frames), "read the length of");
            _frames = Math.Max(0, frames);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public TimeSpan TotalTime => TimeSpan.FromSeconds((double)_frames / SampleRate);
    public TimeSpan Time => TimeSpan.FromSeconds((double)_position / SampleRate);

    public void Seek(TimeSpan time)
    {
        var frame = Math.Clamp((long)Math.Round(time.TotalSeconds * SampleRate), 0, _frames);
        if (_file != IntPtr.Zero && ExtAudioFileSeek(_file, frame) == 0) _position = frame;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (_file == IntPtr.Zero) return 0;
        count = Math.Min(count, buffer.Length - offset);
        var wanted = count / Channels;
        var done = 0;
        fixed (float* samples = &MemoryMarshal.GetArrayDataReference(buffer))
        {
            // One call may return fewer frames than asked (a packet boundary); zero frames is the end.
            while (done < wanted)
            {
                var frames = (uint)(wanted - done);
                var list = new BufferList { NumberBuffers = 1, NumberChannels = (uint)Channels, DataByteSize = frames * 4 * (uint)Channels, Data = samples + offset + done * Channels };
                var status = ExtAudioFileRead(_file, ref frames, &list);
                if (status != 0 && _position == 0 && done == 0) Check(status, "decode");   // nothing at all: an error, not a silent song
                if (status != 0 || frames == 0) break;
                done += (int)frames;
            }
        }
        _position += done;
        return done * Channels;
    }

    public void Dispose()
    {
        var file = _file;
        _file = IntPtr.Zero;
        if (file != IntPtr.Zero) ExtAudioFileDispose(file);
    }

    private static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidDataException($"macOS could not {what} the audio file (status {status}).");
    }
}
