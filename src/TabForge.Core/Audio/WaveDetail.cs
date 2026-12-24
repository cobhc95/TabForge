using System.Diagnostics;

namespace TabForge.Audio;

// Owns: the fine outline of an audio file: the highest and lowest sample of every few samples, over all channels, and reading it from an opened file.
// Does not own: when it is read, kept or dropped (WaveformService) or its drawing (TimelineWaveforms).
// Tests: TabForge.Avalonia.Tests.TimelineDeepZoomTests.

/// <summary>
/// What a timeline zoomed in to single milliseconds draws. A step is 8 samples (0.18 ms at 44.1 kHz) up to about 12 minutes of audio and longer beyond, so one
/// file never takes more than 16 MB (a 5-minute song about 6.6 MB).
/// </summary>
public sealed class WaveDetail(short[] high, short[] low, double secondsPerStep)
{
    private const int MinSamplesPerStep = 8;
    private const int MaxSteps = 4_000_000;

    public int Count => high.Length;
    public double SecondsPerStep => secondsPerStep;
    public long Bytes => 2L * (high.Length + low.Length);

    /// <summary>The highest and lowest level (-1 to 1) of the steps from <paramref name="first"/> up to <paramref name="end"/> (not included).</summary>
    public (float High, float Low) Range(int first, int end)
    {
        short top = 0, bottom = 0;
        for (var i = Math.Max(0, first); i < Math.Min(end, high.Length); i++)
        {
            if (high[i] > top) top = high[i];
            if (low[i] < bottom) bottom = low[i];
        }
        return (top / (float)short.MaxValue, bottom / (float)short.MaxValue);
    }

    /// <summary>Reads all of <paramref name="reader"/>; null when it runs past <paramref name="maxSeconds"/> or <paramref name="maxTime"/>, holds nothing, or was cancelled.</summary>
    internal static WaveDetail? Read(IMediaSource reader, double maxSeconds, TimeSpan maxTime, CancellationToken token)
    {
        var seconds = reader.TotalSeconds;
        if (!(seconds <= maxSeconds)) return null;
        var channels = Math.Max(1, reader.Channels);
        var rate = Math.Max(1, reader.SampleRate);
        var perStep = Math.Max(MinSamplesPerStep, (int)Math.Ceiling(seconds * rate / MaxSteps));
        var expected = (int)Math.Clamp(seconds * rate / perStep + 2, 16, MaxSteps + 2);
        List<short> high = new(expected), low = new(expected);
        var buffer = new float[perStep * channels * Math.Max(1, 8192 / perStep)];
        float top = 0, bottom = 0;
        var inStep = 0;
        var clock = Stopwatch.StartNew();
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (token.IsCancellationRequested || clock.Elapsed > maxTime || high.Count > MaxSteps * 1.1) return null;
            for (var i = 0; i < read; i++)
            {
                var sample = buffer[i];
                if (sample > top) top = sample;
                else if (sample < bottom) bottom = sample;
                if (++inStep >= perStep * channels) Add();
            }
        }
        if (inStep > 0) Add();
        return high.Count == 0 ? null : new WaveDetail(high.ToArray(), low.ToArray(), perStep / (double)rate);

        void Add()
        {
            high.Add((short)(Math.Min(top, 1) * short.MaxValue));
            low.Add((short)(Math.Max(bottom, -1) * short.MaxValue));
            (top, bottom, inStep) = (0, 0, 0);
        }
    }
}
