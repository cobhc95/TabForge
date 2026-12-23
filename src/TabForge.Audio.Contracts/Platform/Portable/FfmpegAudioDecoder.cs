using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace TabForge.Audio.Contracts.Platform;

// Owns: decoding one audio file through the ffmpeg program: its float WAV output read from a pipe, the length from its report, a seek as a fresh start at that time.
// Does not own: which files come here (AudioDecoders) or finding ffmpeg (FfmpegLocator).
// Security: the container is named from the file extension (-f) and only the file protocol is allowed, so a playlist or a link dressed up as audio opens nothing else.
// Threads: one reader per instance, used by one thread at a time, like the managed decoders; ffmpeg's report is read on a pool thread.
// Tests: AudioDecoderTests (when ffmpeg is found), TestCompressedAudioReads (the packaged ffmpeg).
/// <summary>FLAC, M4A and WMA (and any MP3 or OGG the managed readers refuse) off Windows. The constructor throws when ffmpeg cannot read the file.</summary>
internal sealed class FfmpegAudioDecoder : IAudioDecoder
{
    private const int BytesPerSample = 4;
    private static readonly TimeSpan ReportWait = TimeSpan.FromSeconds(5);

    private readonly string _exe, _file, _container;
    private Process? _process;
    private Stream? _samples;       // null past the end (a seek behind it)
    private byte[] _bytes = Array.Empty<byte>();
    private TimeSpan _start;        // where the running ffmpeg started
    private long _framesRead;       // since then

    public FfmpegAudioDecoder(string exe, string file)
    {
        _exe = exe;
        _file = file;
        _container = ContainerOf(file) ?? throw new NotSupportedException("Not a format read through ffmpeg.");
        var length = new TaskCompletionSource<TimeSpan?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Start(TimeSpan.Zero, length);
            if (_samples is null || SampleRate <= 0 || Channels <= 0) throw new InvalidDataException("ffmpeg could not read the file.");
            // ffmpeg writes the length to its report before the first sample; only the reading of that report may still be under way.
            TotalTime = length.Task.Wait(ReportWait) && length.Task.Result is { } total ? total : throw new InvalidDataException("ffmpeg did not tell the length of the file.");
        }
        catch { Dispose(); throw; }
    }

    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public TimeSpan TotalTime { get; }
    public TimeSpan Time => _start + TimeSpan.FromSeconds(_framesRead / (double)SampleRate);

    /// <summary>ffmpeg's name for the container of a file extension, or null for a format that is not read here.</summary>
    internal static string? ContainerOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".flac" => "flac", ".m4a" => "mov", ".wma" => "asf", ".mp3" => "mp3", ".ogg" => "ogg", _ => null,
    };

    internal static IReadOnlyList<string> Arguments(string container, string file, TimeSpan start)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-threads", "1", "-protocol_whitelist", "file" };
        if (start > TimeSpan.Zero) args.AddRange(new[] { "-ss", start.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture) });
        args.AddRange(new[] { "-f", container, "-i", "file:" + Path.GetFullPath(file), "-map", "0:a:0", "-c:a", "pcm_f32le", "-f", "wav", "pipe:1" });
        return args;
    }

    /// <summary>The time of ffmpeg's "  Duration: 00:03:25.04, start: ..." line; null for any other line and for "N/A".</summary>
    internal static TimeSpan? DurationOf(string line)
    {
        const string key = "Duration: ";
        var text = line.TrimStart();
        if (!text.StartsWith(key, StringComparison.Ordinal)) return null;
        var parts = text[key.Length..].Split(',')[0].Split(':');
        return parts.Length == 3 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(hours * 3600.0 + minutes * 60 + seconds) : null;
    }

    public void Seek(TimeSpan time)
    {
        End();
        Start(time > TimeSpan.Zero ? time : TimeSpan.Zero, null);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        count -= count % Math.Max(1, Channels);
        if (_samples is null || count <= 0) return 0;
        if (_bytes.Length < count * BytesPerSample) _bytes = new byte[count * BytesPerSample];
        int got;
        try { got = _samples.ReadAtLeast(_bytes.AsSpan(0, count * BytesPerSample), count * BytesPerSample, throwOnEndOfStream: false); }
        catch (IOException) { return 0; }   // ffmpeg went away: the rest of the file is silence
        var frames = got / (BytesPerSample * Channels);
        MemoryMarshal.Cast<byte, float>(_bytes.AsSpan(0, frames * Channels * BytesPerSample)).CopyTo(buffer.AsSpan(offset));
        _framesRead += frames;
        return frames * Channels;
    }

    public void Dispose() => End();

    private void Start(TimeSpan at, TaskCompletionSource<TimeSpan?>? length)
    {
        var info = new ProcessStartInfo(_exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in Arguments(_container, _file, at)) info.ArgumentList.Add(a);
        var process = Process.Start(info) ?? throw new InvalidOperationException("ffmpeg could not be started.");
        _process = process;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) length?.TrySetResult(null);   // the report ended without a length
            else if (DurationOf(e.Data) is { } total) length?.TrySetResult(total);
        };
        process.BeginErrorReadLine();
        _start = at;
        _framesRead = 0;
        var output = process.StandardOutput.BaseStream;
        _samples = ReadHeader(output) ? output : null;
    }

    // The WAV header up to the samples: "RIFF" size "WAVE", then chunks; "fmt " gives rate and channels, "data" starts the samples. False when ffmpeg wrote none.
    private bool ReadHeader(Stream stream)
    {
        Span<byte> head = stackalloc byte[12];
        if (stream.ReadAtLeast(head, head.Length, false) < head.Length || !head[..4].SequenceEqual("RIFF"u8)) return false;
        Span<byte> chunk = stackalloc byte[8];
        while (stream.ReadAtLeast(chunk, chunk.Length, false) == chunk.Length)
        {
            if (chunk[..4].SequenceEqual("data"u8)) return true;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (size > 1 << 16) return false;   // ffmpeg writes only small chunks before the samples
            var body = new byte[size + size % 2];
            if (stream.ReadAtLeast(body, body.Length, false) < body.Length) return false;
            if (!chunk[..4].SequenceEqual("fmt "u8) || body.Length < 16) continue;
            Channels = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
            SampleRate = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4));
        }
        return false;
    }

    private void End()
    {
        _samples = null;
        if (_process is not { } process) return;
        _process = null;
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // it ended on its own just now
        process.Dispose();
    }
}
