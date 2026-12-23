using System;
using System.IO;
using NAudio.Wave;
using TabForge.Audio.Contracts.Platform;
using TabForge.Features.DrumsToTab;
using TabForge.Platform.Portable;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: Listen in Audio to drum tab: only the asked stretch is played, the position follows it, the output is closed at Stop; and the Linux and macOS output on miniaudio's null device.
public class DrumPreviewPlayerTests
{
    private sealed class FakeOutput(ISampleProvider source) : IWavePlayer
    {
        public ISampleProvider Source { get; } = source;
        public bool Disposed { get; private set; }
        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; }
        public WaveFormat OutputWaveFormat => Source.WaveFormat;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped { add { } remove { } }
        public void Init(IWaveProvider waveProvider) { }
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop() => PlaybackState = PlaybackState.Stopped;
        public void Dispose() => Disposed = true;
    }

    // Two seconds of mono at 8 kHz whose sample value is its time in seconds divided by four.
    private static string Ramp()
    {
        var path = Path.Combine(Path.GetTempPath(), "tf-listen-" + Guid.NewGuid().ToString("N") + ".wav");
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(8000, 1));
        for (var i = 0; i < 16000; i++) writer.WriteSample(i / 32000f);
        return path;
    }

    [Fact]
    public void OnlyTheAskedStretchIsPlayed()
    {
        var file = Ramp();
        try
        {
            FakeOutput? output = null;
            using var player = new DrumPreviewPlayer(source => output = new FakeOutput(source));
            player.Play(file, 0.5, 1);
            Assert.True(player.Playing);
            var block = new float[4000];
            Assert.Equal(4000, output!.Source.Read(block, 0, 4000));
            Assert.InRange(block[0], 0.124f, 0.126f);
            Assert.Equal(0.5, player.Position, 3);
            Assert.Equal(4000, output.Source.Read(block, 0, 4000));
            Assert.Equal(0, output.Source.Read(block, 0, 4000));
            Assert.False(player.Playing);
            player.Stop();
            Assert.True(output.Disposed);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ThePortableOutputPullsTheSource()
    {
        if (TfPortable.Current is not { } library) return;   // the native library is not beside the tests (the Windows build has none)
        var file = Ramp();
        try
        {
            using var player = new DrumPreviewPlayer(source => new PortablePreviewOutput(library, source, nullDevice: true));
            player.Play(file, 0, 1);
            Assert.True(System.Threading.SpinWait.SpinUntil(() => !player.Playing, TimeSpan.FromSeconds(10)));
        }
        finally { File.Delete(file); }
    }
}
