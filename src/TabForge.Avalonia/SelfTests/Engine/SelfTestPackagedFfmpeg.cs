using System;
using System.Diagnostics;
using System.IO;
using TabForge.Audio;
using TabForge.Audio.Contracts.Platform;
using TabForge.Features.Video;

namespace TabForge;

// Owns: the pin that FLAC, M4A and WMA files open and an MP4 with sound can be written on Linux and macOS with the ffmpeg in the package, so a package
//   without it (or with one that lacks a decoder or an H.264 encoder) fails here. Windows does both itself and skips.
// Does not own: the decoders' exactness (AudioDecoderTests), what a video shows.
// Tests: TestCompressedAudioReads, TestVideoFileWrites.
public static partial class SelfTest
{
    private static void TestCompressedAudioReads()
    {
        if (OperatingSystem.IsWindows()) { Skip("compressed audio: FLAC, M4A and WMA open through ffmpeg", "Windows reads them itself"); return; }
        var ffmpeg = FfmpegLocator.Find();
        Check("compressed audio: ffmpeg is here", ffmpeg is not null);
        if (ffmpeg is null) return;
        var folder = Directory.CreateTempSubdirectory("tabforge-selftest-").FullName;
        try
        {
            var raw = Path.Combine(folder, "tone.raw");
            const int rate = 44100, seconds = 2;
            var tone = new byte[rate * seconds * 4];
            for (var i = 0; i < rate * seconds; i++) BitConverter.TryWriteBytes(tone.AsSpan(i * 4), (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / rate)));
            File.WriteAllBytes(raw, tone);
            foreach (var (extension, codec) in new[] { (".flac", "flac"), (".m4a", "aac"), (".wma", "wmav2") })
            {
                var file = Path.Combine(folder, "tone" + extension);
                RunFfmpeg(ffmpeg, "-f", "f32le", "-ar", "44100", "-ac", "1", "-i", raw, "-c:a", codec, "-b:a", "192k", file);   // at the lowest rates the encoder rings where the tone stops
                Exception? failure = null;
                var peak = 0f;
                var length = 0.0;
                try
                {
                    using var source = new NAudioMediaSource(file);
                    length = source.TotalSeconds;
                    var block = new float[8192];
                    for (int got; (got = source.Read(block, 0, block.Length)) > 0;)
                        for (var i = 0; i < got; i++) peak = Math.Max(peak, Math.Abs(block[i]));
                }
                catch (Exception ex) { failure = ex; }   // Not logged: self-test harness: the failure is recorded as a check result
                Check($"compressed audio: {extension} opens with its length and sound", failure is null && Math.Abs(length - seconds) < 0.2 && peak is > 0.4f and < 0.7f,
                    failure is null ? $"{length:0.00} s, peak {peak:0.00}" : $"{failure.GetType().Name}: {failure.Message}");
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void TestVideoFileWrites()
    {
        if (OperatingSystem.IsWindows()) { Skip("video: an MP4 is written through ffmpeg", "Windows writes video itself (TestVideoEncoderGolden)"); return; }
        var file = Path.Combine(Path.GetTempPath(), "tabforge-selftest-" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            const int width = 1920, height = 1080, fps = 30, frames = 30, rate = 48000;
            var name = "";
            using (var encoder = VideoEncoderFactory.Open(file, width, height, fps, new VideoAudioFormat(rate, 2)))
            {
                name = encoder.EncoderName;
                var picture = new byte[width * height * 4];
                Array.Fill(picture, (byte)128);
                for (var i = 0; i < frames; i++)
                {
                    encoder.WriteFrame(picture, TimeSpan.FromSeconds(i / (double)fps));
                    encoder.WriteAudio(new float[rate / fps * 2]);
                }
                encoder.Finish();
            }
            Check($"video: an MP4 with sound is written ({name})", new FileInfo(file).Length > 1000);
        }
        catch (VideoEncoderException ex) { Check("video: an MP4 with sound is written", false, ex.Message); }
        finally { File.Delete(file); }
    }

    private static void RunFfmpeg(string exe, params string[] arguments)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y" }) info.ArgumentList.Add(a);
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        if (!process.WaitForExit(30000)) process.Kill();
    }
}
