using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.MediaFoundation;
using NAudio.Wave;
using TabForge.Audio.Contracts;

namespace TabForge.AudioEngine.Audio;

// Owns: reading a clip file through Media Foundation (Windows: FLAC, M4A/AAC, WMA and any other compressed file the managed decoders do not
//     take) with a seek that lands exactly where it was asked. Media Foundation's own jump cannot be trusted: on a FLAC file it is ignored
//     (the audio comes from 0:00) or lands seconds off, and NAudio's reader reports the asked place either way. Every decoded block carries
//     the true time it starts at, so a seek reopens the file, jumps, reads where it really landed, starts earlier when that is past the
//     place, and decodes forward to the exact frame.
// Does not own: the managed MP3/OGG decoders (AudioDecoders), WAV/AIFF (exact readers, ClipReader), resampling or channel mixing (ClipPlayer).
// Tests: TabForge.Avalonia.Tests.ClipSeekFormatTests.
[SupportedOSPlatform("windows")]
internal sealed class WindowsMediaFoundationClipDecoder : IAudioDecoder
{
    private const int FirstAudio = unchecked((int)0xFFFFFFFD);    // MF_SOURCE_READER_FIRST_AUDIO_STREAM
    private const int AllStreams = unchecked((int)0xFFFFFFFE);    // MF_SOURCE_READER_ALL_STREAMS
    private const int MediaSource = unchecked((int)0xFFFFFFFF);   // MF_SOURCE_READER_MEDIASOURCE
    // How far before the place a jump is retried when Media Foundation lands after it (seconds); then the file's start.
    private static ReadOnlySpan<double> EarlierBy => [0, 1, 5, 30];

    private readonly string _path;
    private IMFSourceReader? _reader;
    private float[] _pending = new float[8192];
    private int _pendingAt;
    private int _pendingLength;
    private long _frame;          // the frame the next Read returns
    private bool _ended;

    public WindowsMediaFoundationClipDecoder(string path)
    {
        _path = path;
        MediaFoundationApi.Startup();
        _reader = Open(path, out var rate, out var channels);
        SampleRate = rate;
        Channels = channels;
        TotalTime = Duration(_reader);
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public TimeSpan TotalTime { get; }
    public TimeSpan Time => TimeSpan.FromSeconds((double)_frame / SampleRate);

    /// <summary>Puts the next <see cref="Read"/> at exactly <paramref name="time"/> (clamped to the file), whatever Media Foundation's jump did.</summary>
    public void Seek(TimeSpan time)
    {
        var target = (long)Math.Round(Math.Clamp(time.TotalSeconds, 0, TotalTime.TotalSeconds) * SampleRate);
        foreach (var earlier in EarlierBy)
        {
            var aim = Math.Max(0, target / (double)SampleRate - earlier);
            Reopen();
            if (aim > 0) Jump(aim);
            if (!FillBlock()) { _frame = target; return; }   // nothing at all after the jump: the end
            if (_frame <= target) { Drop(target - _frame); return; }
            if (aim == 0) break;   // the file's own start is after the place (a stream that starts late): play from there
        }
        // Every jump landed after the place: from the file's start, decoded forward.
        Reopen();
        if (FillBlock() && _frame <= target) Drop(target - _frame);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var written = 0;
        while (written < count)
        {
            if (_pendingLength == 0 && !FillBlock()) break;
            var n = Math.Min(count - written, _pendingLength);
            Array.Copy(_pending, _pendingAt, buffer, offset + written, n);
            _pendingAt += n;
            _pendingLength -= n;
            written += n;
            _frame += n / Channels;
        }
        return written;
    }

    public void Dispose()
    {
        if (_reader is not null) Marshal.ReleaseComObject(_reader);
        _reader = null;
    }

    private void Reopen()
    {
        Dispose();
        _reader = Open(_path, out _, out _);
        _pendingAt = _pendingLength = 0;
        _frame = 0;
        _ended = false;
    }

    private void Jump(double seconds)
    {
        var position = PropVariant.FromLong((long)(seconds * 10_000_000));
        var handle = GCHandle.Alloc(position, GCHandleType.Pinned);
        try { _reader!.SetCurrentPosition(Guid.Empty, handle.AddrOfPinnedObject()); }
        finally { handle.Free(); }
    }

    /// <summary>Decodes and drops <paramref name="frames"/> frames.</summary>
    private void Drop(long frames)
    {
        while (frames > 0)
        {
            if (_pendingLength == 0 && !FillBlock()) return;
            var n = (int)Math.Min(frames, _pendingLength / Channels);
            _pendingAt += n * Channels;
            _pendingLength -= n * Channels;
            _frame += n;
            frames -= n;
        }
    }

    /// <summary>
    /// Decodes the next block into the pending buffer (which must be empty). The first block after an open or a jump sets the frame from its
    /// own timestamp, so the position is where the audio really is. False at the end of the file.
    /// </summary>
    private bool FillBlock()
    {
        var first = _frame == 0 && _pendingAt == 0;
        while (!_ended)
        {
            _reader!.ReadSample(FirstAudio, 0, out _, out var flags, out var timestamp, out var sample);
            if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0) _ended = true;
            if (sample is null) continue;
            try
            {
                sample.ConvertToContiguousBuffer(out var buffer);
                try
                {
                    buffer.Lock(out var data, out _, out var bytes);
                    try
                    {
                        var floats = bytes / sizeof(float);
                        floats -= floats % Channels;
                        if (floats == 0) continue;
                        if (_pending.Length < floats) _pending = new float[floats];
                        Marshal.Copy(data, _pending, 0, floats);
                        _pendingAt = 0;
                        _pendingLength = floats;
                    }
                    finally { buffer.Unlock(); }
                }
                finally { Marshal.ReleaseComObject(buffer); }
            }
            finally { Marshal.ReleaseComObject(sample); }
            if (first) _frame = (long)Math.Round((long)timestamp / 10_000_000.0 * SampleRate);
            return true;
        }
        return false;
    }

    private static IMFSourceReader Open(string path, out int rate, out int channels)
    {
        MediaFoundationInterop.MFCreateSourceReaderFromURL(path, null, out var reader);
        try
        {
            reader.SetStreamSelection(AllStreams, false);
            reader.SetStreamSelection(FirstAudio, true);
            var wanted = new MediaType { MajorType = MediaTypes.MFMediaType_Audio, SubType = AudioSubtypes.MFAudioFormat_Float };
            reader.SetCurrentMediaType(FirstAudio, IntPtr.Zero, wanted.MediaFoundationObject);
            reader.GetCurrentMediaType(FirstAudio, out var current);
            var type = new MediaType(current);
            rate = type.SampleRate;
            channels = Math.Max(1, type.ChannelCount);
            Marshal.ReleaseComObject(current);
            return reader;
        }
        catch
        {
            Marshal.ReleaseComObject(reader);
            throw;
        }
    }

    private static TimeSpan Duration(IMFSourceReader reader)
    {
        var variant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariant>());
        try
        {
            reader.GetPresentationAttribute(MediaSource, MediaFoundationAttributes.MF_PD_DURATION, variant);
            var value = Marshal.PtrToStructure<PropVariant>(variant);
            var ticks = Convert.ToInt64(value.Value);
            PropVariant.Clear(variant);
            return TimeSpan.FromTicks(ticks);   // 100 ns units, as TimeSpan
        }
        finally { Marshal.FreeHGlobal(variant); }
    }
}
