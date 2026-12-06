using System;
using System.IO;
using System.Linq;
using NAudio.MediaFoundation;
using NAudio.Wave;
using TabForge.Audio.Contracts;
using TabForge.AudioEngine;
using TabForge.AudioEngine.Audio;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the proof that an audio clip in every compressed format Windows reads (FLAC, M4A/AAC, WMA) is heard from the song position,
//     not from the file's start: Media Foundation ignores a jump into a FLAC file (and NAudio's reader reports the asked place anyway),
//     so the clip reader places it from the true sample times (WindowsMediaFoundationClipDecoder).
// Does not own: MP3 (ClipStartPositionTests), OGG (no encoder here; managed decoder, AudioDecoderTests), the song position itself.
// Tests: this file.
public class ClipSeekFormatTests
{
    private const int Rate = 44100;
    private const int Seconds = 30;

    // A 440 Hz tone whose level rises with the source second (0.05 at 0 s to 0.95 at the end), so the level heard tells where it was read from.
    private static string MakeWav()
    {
        var wav = Path.Combine(Path.GetTempPath(), "tf-seekfmt-" + Guid.NewGuid().ToString("N") + ".wav");
        using var writer = new WaveFileWriter(wav, new WaveFormat(Rate, 16, 2));
        for (var i = 0; i < Seconds * Rate; i++)
        {
            var v = (short)(32000 * (0.05 + 0.9 * i / ((double)Seconds * Rate)) * Math.Sin(2 * Math.PI * 440 * i / Rate));
            writer.WriteSample(v / 32768f);
            writer.WriteSample(v / 32768f);
        }
        return wav;
    }

    // Encodes the WAV with Media Foundation; null when this Windows has no encoder for it (N editions).
    private static string? Encode(string wav, string ext)
    {
        var file = Path.ChangeExtension(wav, ext);
        try
        {
            MediaFoundationApi.Startup();
            using var reader = new WaveFileReader(wav);
            var type = ext switch
            {
                ".flac" => MediaFoundationEncoder.GetOutputMediaTypes(AudioSubtypes.MFAudioFormat_FLAC)
                    .FirstOrDefault(t => t.SampleRate == Rate && t.ChannelCount == 2 && t.BitsPerSample == 16),
                ".m4a" => MediaFoundationEncoder.SelectMediaType(AudioSubtypes.MFAudioFormat_AAC, reader.WaveFormat, 192000),
                _ => MediaFoundationEncoder.SelectMediaType(AudioSubtypes.MFAudioFormat_WMAudioV8, reader.WaveFormat, 192000),
            };
            if (type is null) return null;
            using var encoder = new MediaFoundationEncoder(type);
            encoder.Encode(file, reader);
            return file;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private static double Peak(ClipSpec spec, double songSec)
    {
        using var player = new ClipPlayer(spec, Rate, new EngineLogWriter(), offline: true);
        var left = new float[4096];
        player.Mix(left, new float[4096], 4096, songSec, playing: true, speed: 1);
        return left.Max(Math.Abs);
    }

    private static double LevelAt(double sourceSec) => 32000 / 32768.0 * (0.05 + 0.9 * sourceSec / Seconds);

    [Theory]
    [InlineData(".flac")]
    [InlineData(".m4a")]
    [InlineData(".wma")]
    public void AClipIsHeardFromTheSongPositionInEveryCompressedFormat(string ext)
    {
        if (!OperatingSystem.IsWindows()) return;
        var wav = MakeWav();
        var file = Encode(wav, ext);
        try
        {
            if (file is null) return;
            // The whole clip at 0 s, the song at 20 s: source 20 s (from the file's start the level would be 0.05).
            Assert.InRange(Peak(new ClipSpec(file, 0, 0, Seconds, 0, 0, 1), 20), LevelAt(20) - 0.03, LevelAt(20) + 0.03);
            // The second piece of a split: trimmed 12 s in, placed at 40 s, the song at 45 s: source 17 s.
            Assert.InRange(Peak(new ClipSpec(file, 40, 12, 18, 0, 0, 1), 45), LevelAt(17) - 0.03, LevelAt(17) + 0.03);
            // Near the start and near the end.
            Assert.InRange(Peak(new ClipSpec(file, 0, 0, Seconds, 0, 0, 1), 1.5), LevelAt(1.5) - 0.03, LevelAt(1.5) + 0.03);
            Assert.InRange(Peak(new ClipSpec(file, 0, 0, Seconds, 0, 0, 1), 28), LevelAt(28) - 0.03, LevelAt(28) + 0.03);
        }
        finally { File.Delete(wav); if (file is not null && File.Exists(file)) File.Delete(file); }
    }

    [Fact]
    public void AFlacSeekLandsOnTheExactFrame()
    {
        if (!OperatingSystem.IsWindows()) return;
        var wav = MakeWav();
        var flac = Encode(wav, ".flac");
        try
        {
            if (flac is null) return;
            using var source = new WaveFileReader(wav);
            foreach (var sec in new[] { 13.37, 0.25, 22.0, 7.5 })
            {
                using var reader = new ClipReader(flac);
                reader.CurrentTime = TimeSpan.FromSeconds(sec);
                Assert.Equal(sec, reader.CurrentTime.TotalSeconds, 3);
                var got = new float[2000];
                Assert.Equal(got.Length, reader.Read(got, 0, got.Length));
                // FLAC is lossless: the samples are the WAV's own from that frame on.
                var frame = (long)Math.Round(sec * Rate);
                source.Position = frame * source.WaveFormat.BlockAlign;
                var expected = source.ToSampleProvider();
                var want = new float[2000];
                expected.Read(want, 0, want.Length);
                for (var i = 0; i < got.Length; i++) Assert.Equal(want[i], got[i], 4);
            }
        }
        finally { File.Delete(wav); if (flac is not null && File.Exists(flac)) File.Delete(flac); }
    }
}
