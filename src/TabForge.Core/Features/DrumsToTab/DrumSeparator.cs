using System.Collections.Immutable;
using System.IO.Compression;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TabForge.Features.DrumsToTab;

// Owns: pulling the drums out of a full song before transcription, with the bundled HT-Demucs model (MIT, Meta Platforms;
//   weights quantised to 4/8 bits, see Models/THIRD-PARTY.txt) run by ONNX Runtime: 7.8 s chunks, 25 % overlap-add.
// Does not own: finding hits (DrumHitDetector) or deciding whether a file is a full song (the window asks the user).
// Tests: TestDrumSeparatorLoads (self-test: the bundled model loads and runs).
// Memory: the model (~41 MB), its four STFT tables (4 x 33.5 MB) and the run (~2.3 GB peak) live only for one Separate call.
public static class DrumSeparator
{
    public const string ModelFile = "drums-separator.onnx.br";
    private const int Rate = 44100, Segment = 343980, Bins = 2049, Fft = 4096;

    // The four STFT/iSTFT tables the exported graph takes as inputs, in this order (see the model build notes).
    private static readonly ImmutableArray<string> TableInputs =
    [
        "/real_stft/Constant_14_output_0", "/real_stft/Constant_15_output_0", "/real_istft/Constant_7_output_0", "/real_istft/Constant_8_output_0",
    ];

    public static string ModelPath => Path.Combine(AppContext.BaseDirectory, "Models", ModelFile);

    /// <summary>Memory one separation peaks at (bytes), for the low-memory warning.</summary>
    public const long PeakMemory = 2_300_000_000;

    /// <summary>True when less physical memory is free than one separation peaks at (with a margin), so the window can warn.</summary>
    public static bool LowMemory => FreeMemory() < (ulong)(PeakMemory * 1.3);

    // Unknown counts as plenty, so no warning shows for a reading that failed.
    private static ulong FreeMemory()
    {
        var status = new MemoryStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? status.AvailablePhysical : ulong.MaxValue;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    /// <summary>True when the separation model ships with this build.</summary>
    public static bool IsAvailable => Present.Value;
    private static readonly Lazy<bool> Present = new(() => File.Exists(ModelPath));   // shipped with the app: checked once, off the hot path

    /// <summary>The drum part of <paramref name="mono"/> at <paramref name="rate"/>, returned at 44.1 kHz. Off the UI thread.</summary>
    public static float[] Separate(float[] mono, int rate, IProgress<double>? progress, CancellationToken cancel)
    {
        var input = rate == Rate ? mono : Resample(mono, rate);
        // The shipped graph is already optimised offline (ORT "extended"); optimising again at load would peak near 4.3 GB.
        // No arena or pre-planned memory pattern either: they keep memory reserved between chunks. Peak about 2.3 GB.
        // ONNX Runtime's official build sends usage telemetry to Microsoft unless the app turns it off; TabForge sends nothing.
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_DISABLE_ALL, EnableCpuMemArena = false, EnableMemoryPattern = false,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount - 1) };   // one core left for the window
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");   // workers sleep between steps instead of spinning
        using var session = new InferenceSession(LoadModel(), options);
        var tables = Tables();
        var total = input.Length;
        var overlap = Segment / 4;
        var stride = Segment - overlap;
        var window = new float[Segment];
        for (var i = 0; i < Segment; i++) window[i] = 1;
        for (var i = 0; i < overlap; i++) window[i] = window[Segment - 1 - i] = i / (float)(overlap - 1);
        var drums = new float[total];
        var weight = new float[total];
        var chunk = new float[2 * Segment];
        var chunks = Math.Max(1, (total + stride - 1) / stride);
        for (var c = 0; c < chunks; c++)
        {
            cancel.ThrowIfCancellationRequested();
            var start = c * stride;
            var length = Math.Min(Segment, total - start);
            if (length <= 0) break;
            Array.Clear(chunk);
            Array.Copy(input, start, chunk, 0, length);
            Array.Copy(input, start, chunk, Segment, length);
            var feeds = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("mix", new DenseTensor<float>(chunk, new[] { 1, 2, Segment })) };
            for (var t = 0; t < TableInputs.Length; t++)
                feeds.Add(NamedOnnxValue.CreateFromTensor(TableInputs[t], new DenseTensor<float>(tables[t], new[] { Bins, 1, Fft })));
            using var results = session.Run(feeds);
            var stems = results.First().AsTensor<float>();   // [1, 4, 2, Segment]; drums first
            for (var i = 0; i < length; i++)
            {
                var w = window[i];
                drums[start + i] += 0.5f * (stems[0, 0, 0, i] + stems[0, 0, 1, i]) * w;
                weight[start + i] += w;
            }
            progress?.Report((c + 1) / (double)chunks);
        }
        for (var i = 0; i < total; i++) drums[i] /= MathF.Max(weight[i], 1e-8f);
        return drums;
    }

    private static byte[] LoadModel()
    {
        using var file = File.OpenRead(ModelPath);
        using var brotli = new BrotliStream(file, CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        brotli.CopyTo(bytes);
        return bytes.ToArray();
    }

    // STFT: cos / -sin(2 pi k n / N) x periodic Hann / 64; iSTFT the same with the inner bins doubled.
    private static float[][] Tables()
    {
        var tables = new float[4][];
        for (var t = 0; t < 4; t++) tables[t] = new float[Bins * Fft];
        var hann = new double[Fft];
        for (var n = 0; n < Fft; n++) hann[n] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / Fft);
        Parallel.For(0, Bins, k =>
        {
            var inner = k == 0 || k == Bins - 1 ? 1.0 : 2.0;
            for (var n = 0; n < Fft; n++)
            {
                var angle = 2 * Math.PI * ((long)k * n % Fft) / Fft;
                var c = Math.Cos(angle) * hann[n] / 64;
                var s = -Math.Sin(angle) * hann[n] / 64;
                var at = k * Fft + n;
                tables[0][at] = (float)c;
                tables[1][at] = (float)s;
                tables[2][at] = (float)(inner * c);
                tables[3][at] = (float)(inner * s);
            }
        });
        return tables;
    }

    internal static float[] Resample(float[] mono, int rate)
    {
        var source = new ArraySource(mono, rate);
        var resampler = new WdlResamplingSampleProvider(source, Rate);
        var output = new List<float>((int)((long)mono.Length * Rate / rate) + Rate);
        var buffer = new float[Rate];
        int read;
        while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0) output.AddRange(buffer.AsSpan(0, read));
        return output.ToArray();
    }

    private sealed class ArraySource(float[] samples, int rate) : ISampleProvider
    {
        private int _at;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        public int Read(float[] buffer, int offset, int count)
        {
            var n = Math.Min(count, samples.Length - _at);
            Array.Copy(samples, _at, buffer, offset, n);
            _at += n;
            return n;
        }
    }
}
