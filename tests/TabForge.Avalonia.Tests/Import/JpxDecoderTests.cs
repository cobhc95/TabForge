using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;
using TabForge.Services.Files;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the JPEG 2000 decoder checks: round trips through the test encoder (5/3 exact in every progression order, code-block style, tiling
//   and colour transform; 9/7 within a small tolerance), reduced-resolution decoding, the JP2 wrapper, refusals of damaged, truncated,
//   oversized and unsupported streams (always InvalidDataException), the check callback, and, when TABFORGE_SHEET_SAMPLES is set, every
//   JPX page picture of the 60-other.pdf sample (sizes, a page-like look, timings; page 1 saved as a PNG in tf-samples\jpx-check).
// Does not own: the encoder (JpxTestEncoder) or the PDF picture plumbing (PdfRasterImportTests).
// Tests: JpxDecoderTests (this file).
public sealed class JpxDecoderTests
{
    private const string SamplesVariable = "TABFORGE_SHEET_SAMPLES";
    private readonly ITestOutputHelper _output;

    public JpxDecoderTests(ITestOutputHelper output) => _output = output;

    private sealed class SampleFactAttribute : FactAttribute
    {
        public SampleFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
        {
            if (Environment.GetEnvironmentVariable(SamplesVariable) is not { Length: > 0 })
                Skip = SamplesVariable + " is not set (the sample sheets are not in the repo)";
        }
    }

    /// <summary>A page-like test picture: waves, diagonal strokes of ink and (unless smooth) noise.</summary>
    private static byte[] Picture(int width, int height, int seed, bool smooth = false)
    {
        var random = new Random(seed);
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var v = 150 + 80 * Math.Sin((x + seed) / 6.0) * Math.Cos(y / 8.0) + (smooth ? 0 : random.Next(-25, 26));
                if (!smooth && (x + 2 * y + seed) % 37 < 3) v = 15;
                pixels[y * width + x] = (byte)Math.Clamp((int)v, 0, 255);
            }
        return pixels;
    }

    private static GreyImage Decode(byte[] data, int maxLongSide = 0, Action? check = null, long maxPixels = 100_000_000) =>
        JpxDecoder.Decode(data, maxPixels, maxLongSide, check);

    private static byte Luma(int r, int g, int b) => (byte)Math.Clamp((int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b), 0, 255);

    private static int MaxDifference(byte[] expected, byte[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        return expected.Select((e, i) => Math.Abs(e - actual[i])).Max();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void LosslessGreyRoundTripsExactlyInEveryProgressionOrder(int progression)
    {
        const int width = 75, height = 61;
        var picture = Picture(width, height, progression);
        var options = new JpxTestEncoder.Options
        {
            Progression = progression, Layers = 3, Levels = 3, Precinct = 5, BlockSize = 3, X0 = 3, Y0 = 5,
            TileWidth = 40, TileHeight = 36, TileX0 = 1, TileY0 = 2, TileParts = true, Markers = progression % 2 == 0,
        };
        var image = Decode(JpxTestEncoder.Encode(width, height, [picture], options));
        Assert.Equal((width, height), (image.Width, image.Height));
        Assert.Equal(picture, image.Pixels);
    }

    [Theory]
    [InlineData(0x01)]   // selective arithmetic coding bypass
    [InlineData(0x02)]   // reset of the contexts after each pass
    [InlineData(0x04)]   // termination on each pass
    [InlineData(0x08)]   // vertically causal contexts
    [InlineData(0x20)]   // segmentation symbols
    [InlineData(0x05)]   // bypass with termination on each pass
    [InlineData(0x3F)]   // all of them (and predictable termination)
    public void EveryCodeBlockStyleRoundTripsExactly(int style)
    {
        const int width = 64, height = 50;
        var picture = Picture(width, height, style);
        var options = new JpxTestEncoder.Options { BlockStyle = style, Layers = 2, Levels = 2, BlockSize = 5 };
        Assert.Equal(picture, Decode(JpxTestEncoder.Encode(width, height, [picture], options)).Pixels);
    }

    [Fact]
    public void ManyLayersAndNoWaveletLevelsRoundTripExactly()
    {
        const int width = 33, height = 17;
        var picture = Picture(width, height, 9);
        Assert.Equal(picture, Decode(JpxTestEncoder.Encode(width, height, [picture], new JpxTestEncoder.Options { Levels = 0, Layers = 7 })).Pixels);
        var deep = new JpxTestEncoder.Options { Levels = 5, Layers = 4, BlockSize = 2, Precinct = 3, Progression = 2, Markers = true };
        Assert.Equal(picture, Decode(JpxTestEncoder.Encode(width, height, [picture], deep)).Pixels);
    }

    [Theory]
    [InlineData(2, 2, 0.2)]   // expounded steps of half a grey level
    [InlineData(1, 16, 3.0)]   // derived steps: up to 16 in the finest band
    public void IrreversibleGreyStaysCloseToTheOriginal(int quantStyle, int maxDifference, double meanDifference)
    {
        const int width = 90, height = 70;
        var picture = Picture(width, height, 4);
        var options = new JpxTestEncoder.Options { Reversible = false, QuantStyle = quantStyle, Levels = 4, Layers = 2, X0 = 1, Y0 = 1 };
        var image = Decode(JpxTestEncoder.Encode(width, height, [picture], options));
        var differences = picture.Select((p, i) => Math.Abs(p - image.Pixels[i])).ToArray();
        _output.WriteLine($"quantisation style {quantStyle}: max {differences.Max()}, mean {differences.Average():F3}");
        Assert.True(differences.Max() <= maxDifference && differences.Average() <= meanDifference, $"max {differences.Max()}, mean {differences.Average():F3}");
    }

    [Theory]
    [InlineData(true, 1)]   // RCT
    [InlineData(false, 2)]   // ICT
    public void ColourBecomesItsLuma(bool reversible, int tolerance)
    {
        const int width = 57, height = 43;
        byte[] r = Picture(width, height, 1), g = Picture(width, height, 2), b = Picture(width, height, 3);
        var options = new JpxTestEncoder.Options { Reversible = reversible, Mct = true, Levels = 3, Layers = 2, Progression = 4, Precinct = 4, TileWidth = 32, TileHeight = 32 };
        var image = Decode(JpxTestEncoder.Encode(width, height, [r, g, b], options));
        var expected = r.Select((_, i) => Luma(r[i], g[i], b[i])).ToArray();
        Assert.True(MaxDifference(expected, image.Pixels) <= tolerance, $"max difference {MaxDifference(expected, image.Pixels)}");
    }

    [Fact]
    public void SubsampledComponentsAreSpreadOverTheirPixels()
    {
        const int width = 41, height = 29;
        int cw = (width + 1) / 2, ch = (height + 1) / 2;
        byte[] r = Picture(width, height, 5), g = Picture(cw, ch, 6), b = Picture(cw, ch, 7);
        var options = new JpxTestEncoder.Options { Subsample = 2, Levels = 2, Progression = 3, Precinct = 4 };
        var image = Decode(JpxTestEncoder.Encode(width, height, [r, g, b], options));
        var expected = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) expected[y * width + x] = Luma(r[y * width + x], g[y / 2 * cw + x / 2], b[y / 2 * cw + x / 2]);
        Assert.True(MaxDifference(expected, image.Pixels) <= 1);
    }

    [Fact]
    public void ALargePictureIsDecodedAtAReducedResolutionThatStillCoversTheLongSide()
    {
        const int width = 200, height = 150;
        var picture = Picture(width, height, 8, smooth: true);
        var data = JpxTestEncoder.Encode(width, height, [picture], new JpxTestEncoder.Options { Levels = 3, BlockSize = 5 });
        Assert.Equal((200, 150), (Decode(data).Width, Decode(data).Height));
        var half = Decode(data, maxLongSide: 60);
        Assert.Equal((100, 75), (half.Width, half.Height));
        double difference = 0;   // the low-pass band of a smooth picture is close to its even samples
        for (var y = 0; y < 75; y++)
            for (var x = 0; x < 100; x++) difference += Math.Abs(picture[2 * y * width + 2 * x] - half.Pixels[y * 100 + x]);
        Assert.True(difference / (100 * 75) < 1.5, $"mean difference {difference / (100 * 75):F2}");
        var smallest = Decode(data, maxLongSide: 1);   // never below the coarsest level
        Assert.Equal((25, 19), (smallest.Width, smallest.Height));
    }

    [Fact]
    public void AJp2FileReadsLikeItsCodestream()
    {
        var picture = Picture(30, 20, 11);
        var options = new JpxTestEncoder.Options { Levels = 2 };
        Assert.Equal(picture, Decode(JpxTestEncoder.Encode(30, 20, [picture], options with { Jp2 = true })).Pixels);
    }

    // ---- refusals ----

    private static byte[] Sample(JpxTestEncoder.Options? options = null) => JpxTestEncoder.Encode(48, 40, [Picture(48, 40, 3)], options ?? new JpxTestEncoder.Options());

    private static int MarkerAt(byte[] data, int marker)
    {
        for (var i = 0; i + 1 < data.Length; i++)
            if (data[i] == marker >> 8 && data[i + 1] == (marker & 0xFF)) return i;
        throw new InvalidOperationException("marker not found");
    }

    [Fact]
    public void DamagedInputIsRefusedAsInvalidData()
    {
        var random = new Random(1);
        var noise = new byte[300];
        random.NextBytes(noise);
        var noSiz = Sample();
        noSiz[3] = 0x52;
        var badPsot = Sample();
        var sot = MarkerAt(badPsot, 0xFF90);
        badPsot[sot + 6] = 0x7F;
        byte[][] inputs = [[], [0xFF, 0x4F], [0xFF, 0x4F, 0xFF, 0x51, 0, 41], noise, [0, 0, 0, 12, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A], noSiz, badPsot];
        foreach (var input in inputs) Assert.Throws<InvalidDataException>(() => Decode(input));
    }

    [Fact]
    public void TruncatedStreamsAreRefused()
    {
        var data = Sample(new JpxTestEncoder.Options { Layers = 2, Levels = 3 });
        for (var length = 0; length < data.Length - 2; length += 1 + length / 40)
            Assert.Throws<InvalidDataException>(() => Decode(data[..length]));
    }

    [Fact]
    public void OversizedPicturesAreRefusedBeforeDecoding()
    {
        var data = Sample();
        var huge = (byte[])data.Clone();
        var siz = MarkerAt(huge, 0xFF51);
        huge[siz + 6] = huge[siz + 10] = 0x40;   // Xsiz, Ysiz over 1 billion
        Assert.Equal(PdfScoreImport.TooManyPixels, Assert.Throws<InvalidDataException>(() => Decode(huge)).Message);
        Assert.Equal(PdfScoreImport.TooManyPixels, Assert.Throws<InvalidDataException>(() => Decode(data, maxPixels: 48 * 40 - 1)).Message);
        var tiles = (byte[])data.Clone();
        byte[] grid = [0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1];   // 256 x 256 in 1 x 1 tiles
        grid.CopyTo(tiles, siz + 6);
        Assert.Throws<InvalidDataException>(() => Decode(tiles));
    }

    [Fact]
    public void TooManyWaveletLevelsAreRefused()
    {
        var data = Sample();
        data[MarkerAt(data, 0xFF52) + 9] = 33;
        Assert.Throws<InvalidDataException>(() => Decode(data));
    }

    [Fact]
    public void RegionsOfInterestAndHighThroughputCodingAreRefusedByName()
    {
        var data = Sample();
        var qcd = MarkerAt(data, 0xFF5C);
        var roi = data[..qcd].Concat(new byte[] { 0xFF, 0x5E, 0, 5, 0, 0, 3 }).Concat(data[qcd..]).ToArray();
        Assert.Contains("region of interest", Assert.Throws<InvalidDataException>(() => Decode(roi)).Message, StringComparison.Ordinal);
        var rsiz = (byte[])data.Clone();
        rsiz[MarkerAt(rsiz, 0xFF51) + 4] = 0x40;
        Assert.Contains("HTJ2K", Assert.Throws<InvalidDataException>(() => Decode(rsiz)).Message, StringComparison.Ordinal);
        var style = (byte[])data.Clone();
        style[MarkerAt(style, 0xFF52) + 12] = 0x40;
        Assert.Contains("HTJ2K", Assert.Throws<InvalidDataException>(() => Decode(style)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RandomDamageGivesAPictureOrInvalidDataButNeverAnotherException()
    {
        var random = new Random(42);
        var sources = new[]
        {
            Sample(new JpxTestEncoder.Options { Layers = 3, Progression = 2, Precinct = 4, BlockStyle = 0x3F, Markers = true }),
            Sample(new JpxTestEncoder.Options { Reversible = false, TileWidth = 20, TileHeight = 20, Progression = 4, TileParts = true }),
        };
        var refused = 0;
        for (var round = 0; round < 600; round++)
        {
            var data = (byte[])sources[round % 2].Clone();
            for (var k = random.Next(1, 5); k > 0; k--) data[random.Next(data.Length)] = (byte)random.Next(256);
            try
            {
                var image = Decode(data, maxPixels: 1_000_000);
                Assert.Equal(image.Width * image.Height, image.Pixels.Length);
            }
            catch (InvalidDataException)
            {
                refused++;
            }
        }
        _output.WriteLine($"{refused} of 600 damaged streams refused");
    }

    [Fact]
    public void TheCheckRunsForEveryCodeBlockAndCanCancel()
    {
        var data = JpxTestEncoder.Encode(64, 64, [Picture(64, 64, 2)], new JpxTestEncoder.Options { BlockSize = 3, Levels = 1 });
        var calls = 0;
        Decode(data, check: () => calls++);
        Assert.True(calls >= 64, $"{calls} checks for 64 code-blocks");
        Assert.Throws<OperationCanceledException>(() => Decode(data, check: () => throw new OperationCanceledException()));
    }

    // ---- the real sample ----

    /// <summary>The JPXDecode image streams of a PDF found by scanning its bytes: declared width and height and the stream data.</summary>
    private static IEnumerable<(int Width, int Height, byte[] Data)> JpxStreams(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        for (var at = text.IndexOf("/JPXDecode", StringComparison.Ordinal); at >= 0; at = text.IndexOf("/JPXDecode", at + 1, StringComparison.Ordinal))
        {
            var open = text.LastIndexOf("<<", at, StringComparison.Ordinal);
            var stream = text.IndexOf("stream", at, StringComparison.Ordinal);
            var dictionary = text[open..stream];
            int Number(string key) => int.Parse(Regex.Match(dictionary, "/" + key + @"\s+(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var start = stream + 6;
            if (pdf[start] == '\r') start++;
            if (pdf[start] == '\n') start++;
            yield return (Number("Width"), Number("Height"), pdf[start..(start + Number("Length"))]);
        }
    }

    [SampleFact]
    public void EveryPageOfTheHandwrittenManuscriptDecodes()
    {
        var folder = Environment.GetEnvironmentVariable(SamplesVariable)!;
        var path = Path.Combine(folder, "60-other.pdf");
        if (!File.Exists(path))
        {
            _output.WriteLine($"{path} is not there; nothing to check");
            return;
        }
        var times = new List<double>();
        var page = 0;
        foreach (var (width, height, data) in JpxStreams(File.ReadAllBytes(path)))
        {
            page++;
            var watch = Stopwatch.StartNew();
            var image = JpxDecoder.Decode(data, InputLimits.MaxPdfImagePixels, PdfImageRef.MaxLongSide, null);
            times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal((width, height), (image.Width, image.Height));
            double light = image.Pixels.Count(p => p >= 150) / (double)image.Pixels.Length, dark = image.Pixels.Count(p => p < 130) / (double)image.Pixels.Length;
            _output.WriteLine($"page {page}: {width} x {height}, {times[^1]:F0} ms, light {light:P1}, ink {dark:P2}, mean {image.Pixels.Average(p => p):F0}");
            Assert.True(light > 0.9 && dark > 0.0005 && dark < 0.2, $"page {page} does not look like a page: light {light:P1}, ink {dark:P2}");
            if (page == 1) SavePng(image, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd('\\', '/'))!, "jpx-check", "page1.png"));
        }
        Assert.Equal(32, page);
        _output.WriteLine($"decode time per page: mean {times.Average():F0} ms, max {times.Max():F0} ms");
    }

    private void SavePng(GreyImage image, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque));
        for (var y = 0; y < image.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(image.Pixels, y * image.Width, bitmap.GetPixels() + y * bitmap.RowBytes, image.Width);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, encoded.ToArray());
        _output.WriteLine($"page 1 saved as {path}");
    }
}
