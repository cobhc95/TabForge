using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using SkiaSharp;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Services.Import;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the degraded copies of a tab page picture (TabForge's own page drawn at 288 dpi, then turned 3 degrees either way, blurred, speckled,
//   shrunk to 150 dpi, saved as JPEG at quality 50, warped in a wave, lit unevenly like a photo, ruled with broken lines, or photographed
//   (lying turned and in perspective on a dark table)) read back by
//   the picture import: each has a floor for the frets read right, and every bar holding a wrong or missing fret must be flagged for review.
// Does not own: the clean page pictures (PdfRasterImportTests) or the cleanup itself (RasterCleanup).
// Tests: PdfPictureRobustnessTests (this file).
public sealed class PdfPictureRobustnessTests
{
    private readonly ITestOutputHelper _output;

    public PdfPictureRobustnessTests(ITestOutputHelper output) => _output = output;

    private const float PixelsPerPoint = 4;

    /// <summary>Twelve bars of eighths on random strings and frets 0 to 17 (one- and two-digit), a two-note chord on every fourth beat and
    /// a quarter now and then: about a hundred frets to read, the same every run.</summary>
    private static SongProject Dense()
    {
        var track = PdfNotationOnlyImportTests.Short(1).Tracks[0];
        var random = new Random(11);
        (int, int) Note() => (random.Next(6), random.Next(18));
        var bars = Enumerable.Range(0, 12).Select(b =>
        {
            var cells = new List<TabCell>();
            for (var beat = 0; beat < 8;)
            {
                var quarter = beat % 2 == 0 && random.Next(5) == 0;
                var notes = beat % 4 == 3 ? new[] { (5, random.Next(10)), (1, random.Next(10)) } : new[] { Note() };
                cells.Add(PdfNotationOnlyImportTests.Cell(track, quarter ? 4 : 8, 0, notes));
                beat += quarter ? 2 : 1;
            }
            return cells.ToArray();
        });
        return PdfNotationOnlyImportTests.Song(track, 0, bars);
    }

    /// <summary>The first page of <paramref name="song"/> as TabForge draws it (tab with its notation staff), 288 dpi.</summary>
    private static SKBitmap Page(SongProject song)
    {
        var document = new SongDocument(() => null) { Project = song, IsNew = true };
        var preview = ScorePdfExport.Preview(document, new AppSettings(), new ScorePdfExportChoice(new[] { 0 }, ScorePdfOutput.Parts, NotationMode.TabAndStaff),
            PixelsPerPoint);
        using var page = preview.FirstPage ?? throw new InvalidOperationException(preview.Problem ?? "no preview");
        using var stream = new MemoryStream();
        page.Save(stream, PngBitmapEncoderOptions.Default);
        return SKBitmap.Decode(stream.ToArray());
    }

    private static SKBitmap Drawn(int width, int height, Action<SKCanvas> draw)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        draw(canvas);
        return bitmap;
    }

    // SkiaSharp 3 moved sampling off the paint: high quality is the cubic (Mitchell) sampling the old High filter quality maps to.
    private static readonly SKSamplingOptions HighQuality = new(SKCubicResampler.Mitchell);

    private static SKBitmap Rotated(SKBitmap page, float degrees) => Drawn(page.Width, page.Height, c =>
    {
        using var paint = new SKPaint { IsAntialias = true };
        using var image = SKImage.FromBitmap(page);
        c.RotateDegrees(degrees, page.Width / 2f, page.Height / 2f);
        c.DrawImage(image, 0, 0, HighQuality, paint);
    });

    private static SKBitmap Blurred(SKBitmap page, float sigma) => Drawn(page.Width, page.Height, c =>
    {
        using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma) };
        c.DrawBitmap(page, 0, 0, paint);
    });

    private static SKBitmap Resized(SKBitmap page, double factor) =>
        page.Resize(new SKImageInfo((int)(page.Width * factor), (int)(page.Height * factor), SKColorType.Rgba8888, SKAlphaType.Premul), HighQuality);

    /// <summary>Every pixel's grey passed through <paramref name="change"/> (x, y, grey) and written back as grey.</summary>
    private static SKBitmap Regreyed(SKBitmap page, Func<int, int, double, double> change)
    {
        var copy = page.Copy();
        for (var y = 0; y < copy.Height; y++)
            for (var x = 0; x < copy.Width; x++)
            {
                var c = page.GetPixel(x, y);
                var g = (byte)Math.Clamp(Math.Round(change(x, y, PdfImageRef.Grey(c.Red, c.Green, c.Blue))), 0, 255);
                copy.SetPixel(x, y, new SKColor(g, g, g));
            }
        return copy;
    }

    private static SKBitmap Noisy(SKBitmap page)
    {
        var random = new Random(7);
        return Regreyed(page, (_, _, g) =>
        {
            var roll = random.NextDouble();
            if (roll < 0.004) return 0;
            if (roll < 0.008) return 255;
            double u = 1 - random.NextDouble(), v = random.NextDouble();
            return g + 28 * Math.Sqrt(-2 * Math.Log(u)) * Math.Cos(2 * Math.PI * v);
        });
    }

    /// <summary>Every column moved up or down along a wave (a page bowed in a copier or curling under a camera).</summary>
    private static SKBitmap Wobbly(SKBitmap page, double amplitude)
    {
        var copy = page.Copy();
        for (var x = 0; x < page.Width; x++)
        {
            var shift = amplitude * Math.Sin(2 * Math.PI * x / (0.6 * page.Width));
            for (var y = 0; y < page.Height; y++)
            {
                var from = y + shift;
                int y0 = (int)Math.Floor(from);
                var f = from - y0;
                double At(int yy)
                {
                    if (yy < 0 || yy >= page.Height) return 255;
                    var c = page.GetPixel(x, yy);
                    return PdfImageRef.Grey(c.Red, c.Green, c.Blue);
                }
                var g = (byte)Math.Clamp(Math.Round(At(y0) * (1 - f) + At(y0 + 1) * f), 0, 255);
                copy.SetPixel(x, y, new SKColor(g, g, g));
            }
        }
        return copy;
    }

    /// <summary>Light falling off from one corner to a third of its strength, and a grey cast (a phone photo by a window).</summary>
    private static SKBitmap UnevenlyLit(SKBitmap page) => Regreyed(page, (x, y, g) =>
    {
        double dx = x / (double)page.Width, dy = y / (double)page.Height;
        var light = 0.92 - 0.55 * Math.Sqrt((dx * dx + dy * dy) / 2);
        return g * light + 6;
    });

    /// <summary>The page photographed held up against a dark wall: on a canvas a third larger, its far (lower) edge narrower than its near
    /// one, turned 2 degrees, lit more on one side.</summary>
    private static SKBitmap Photographed(SKBitmap page)
    {
        int w = page.Width * 4 / 3, h = page.Height * 4 / 3;
        var lit = Regreyed(page, (x, y, g) => g * (0.97 - 0.2 * (x + y) / (page.Width + page.Height)));
        var photo = Drawn(w, h, c =>
        {
            c.Clear(new SKColor(40, 48, 90));
            using var paint = new SKPaint { IsAntialias = true };
            using var image = SKImage.FromBitmap(lit);
            c.Translate(w / 6f, h / 10f);
            c.RotateDegrees(2);
            var perspective = new SKMatrix { ScaleX = 1, ScaleY = 1, Persp1 = 0.00004f, Persp2 = 1 };
            c.Concat(in perspective);
            c.DrawImage(image, 0, 0, HighQuality, paint);
        });
        lit.Dispose();
        return photo;
    }

    /// <summary>Short gaps worn into the staff lines (the rows where ink runs across most of the page): three columns of paper in every 37.</summary>
    private static SKBitmap Worn(SKBitmap page)
    {
        var ruled = new bool[page.Height];
        for (var y = 0; y < page.Height; y++)
        {
            var ink = 0;
            for (var x = 0; x < page.Width; x += 2) if (page.GetPixel(x, y).Red < 230) ink++;
            ruled[y] = ink > 0.3 * page.Width / 2;
        }
        bool Near(int y) => ruled[y] || (y > 0 && ruled[y - 1]) || (y + 1 < page.Height && ruled[y + 1]);
        return Regreyed(page, (x, y, g) => Near(y) && x % 37 is 0 or 1 or 2 ? Math.Max(g, 235) : g);
    }

    private static byte[] Encoded(SKBitmap page, SKEncodedImageFormat format, int quality)
    {
        using var image = SKImage.FromBitmap(page);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>The degraded copies, each with its floor (the share of frets read right) and the file kind it is saved as.</summary>
    public static IEnumerable<object[]> Copies() => new[]
    {
        new object[] { "clean", 0.95 },
        new object[] { "turned 3 degrees", 0.9 },
        new object[] { "turned -3 degrees", 0.9 },
        new object[] { "blurred", 0.85 },
        new object[] { "speckled", 0.85 },
        new object[] { "150 dpi", 0.55 },
        new object[] { "jpeg 50", 0.9 },
        new object[] { "wobbly", 0.85 },
        new object[] { "unevenly lit", 0.85 },
        new object[] { "worn lines", 0.9 },
        new object[] { "photographed", 0.9 },
    };

    private static (byte[] Bytes, string Extension) Degrade(SKBitmap page, string copy) => copy switch
    {
        "clean" => (Encoded(page, SKEncodedImageFormat.Png, 100), ".png"),
        "turned 3 degrees" => (Encoded(Rotated(page, 3), SKEncodedImageFormat.Png, 100), ".png"),
        "turned -3 degrees" => (Encoded(Rotated(page, -3), SKEncodedImageFormat.Png, 100), ".png"),
        "blurred" => (Encoded(Blurred(page, 1.6f), SKEncodedImageFormat.Png, 100), ".png"),
        "speckled" => (Encoded(Noisy(page), SKEncodedImageFormat.Png, 100), ".png"),
        "150 dpi" => (Encoded(Resized(page, 150 / (72.0 * PixelsPerPoint)), SKEncodedImageFormat.Png, 100), ".png"),
        "jpeg 50" => (Encoded(page, SKEncodedImageFormat.Jpeg, 50), ".jpg"),
        "wobbly" => (Encoded(Wobbly(page, 0.3 * 7 * PixelsPerPoint), SKEncodedImageFormat.Png, 100), ".png"),
        "unevenly lit" => (Encoded(UnevenlyLit(page), SKEncodedImageFormat.Jpeg, 85), ".jpg"),
        "worn lines" => (Encoded(Worn(page), SKEncodedImageFormat.Png, 100), ".png"),
        "photographed" => (Encoded(Photographed(page), SKEncodedImageFormat.Jpeg, 85), ".jpg"),
        _ => throw new ArgumentOutOfRangeException(nameof(copy)),
    };

    /// <summary>A degraded copy of a tab page reads back with at least its floor of the frets right, and every bar it got wrong is flagged.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Copies))]
    public void ADegradedCopyOfATabPageReadsAboveItsFloorWithItsWrongBarsFlagged(string copy, double floor)
    {
        var song = Dense();
        using var page = Page(song);
        var (bytes, extension) = Degrade(page, copy);
        var path = Path.Combine(Path.GetTempPath(), $"tf-robust-{Guid.NewGuid():N}{extension}");
        var keep = Environment.GetEnvironmentVariable("TABFORGE_KEEP_ROBUSTNESS_COPIES");
        if (!string.IsNullOrEmpty(keep)) File.WriteAllBytes(Path.Combine(keep, copy.Replace(' ', '-') + extension), bytes);
        try
        {
            File.WriteAllBytes(path, bytes);
            var context = new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };
            var result = PdfScoreImport.ReadPicture(bytes, path, context);
            _output.WriteLine(PdfSongBuilder.Notice(result.Project, result.Review, PdfScoreImport.PictureFileKind));
            var source = song.Tracks[0];
            var track = Assert.Single(result.Project.Tracks);
            int matched = 0, total = 0;
            var unflagged = new List<int>();
            for (var b = 0; b < source.Measures.Count; b++)
            {
                var expected = PdfRasterImportTests.Frets(source.Measures[b]);
                var read = b < track.Measures.Count ? PdfRasterImportTests.Frets(track.Measures[b]) : new List<string>();
                var (m, t) = PdfRasterImportTests.Match(expected, read);
                (matched, total) = (matched + m, total + t);
                if (m == t && read.Count == t) continue;
                _output.WriteLine($"bar {b + 1}: expected {string.Join(" ", expected)}\n       read     {string.Join(" ", read)}");
                if (!result.Review.Any(r => r.Bar == b + 1)) unflagged.Add(b + 1);
            }
            _output.WriteLine($"{copy}: frets {matched}/{total} ({100.0 * matched / Math.Max(1, total):0.0}%), bars {track.Measures.Count}/{source.Measures.Count}");
            Assert.Equal(source.Measures.Count, track.Measures.Count);
            Assert.True(matched >= floor * total, $"{copy}: frets {matched}/{total}, floor {floor:P0}");
            Assert.True(unflagged.Count == 0, $"{copy}: wrong bars not flagged: {string.Join(", ", unflagged)}");
        }
        finally { File.Delete(path); }
    }
}
