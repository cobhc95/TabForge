using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Presets;
using TabForge.Score;
using TabForge.Services.Files;
using TabForge.Services.Import;
using TabForge.Services.Music;
using TabForge.Services.Settings;
using Xunit;
using Xunit.Abstractions;

namespace TabForge.Avalonia.Tests;

// Owns: the picture import of tab (File > Import > PDF or picture): TabForge's own PDF export without its attached song read back from its
//   page pictures (frets, bars, rhythm from the notation staff), a picture file of a page through the app's SkiaSharp decoder, the picture
//   limits, and the owner's picture PDFs when TABFORGE_PDF_PICTURE_SAMPLES names their folder (compared with the Guitar Pro file beside them).
// Does not own: the vector PDF import (PdfImportTests) or the digit templates (PdfRasterTemplateTests).
// Tests: PdfRasterImportTests (this file).
public sealed class PdfRasterImportTests
{
    private readonly ITestOutputHelper _output;

    public PdfRasterImportTests(ITestOutputHelper output) => _output = output;

    private static ImportContext Context(string path) =>
        new(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };

    /// <summary>The demo song's first track cut to <paramref name="bars"/> bars, alone in its song.</summary>
    private static SongProject Short(int bars)
    {
        var song = DemoSongFactory.Create();
        var track = song.Tracks.First(t => !t.IsAudio && t.Kind != TrackKind.Drums);
        // Bars of whole notes are left out: hollow heads are not read yet (their bars come back as "rhythm guessed").
        track.Measures = track.Measures.Where(m => m.Cells.All(c => c.IsRest || c.DurationDenominator > 1)).Take(bars).ToList();
        song.Tracks = new List<TrackModel> { track };
        return song;
    }

    private static string Temp(string extension) => Path.Combine(Path.GetTempPath(), $"tf-raster-{Guid.NewGuid():N}{extension}");

    /// <summary>The fretted notes of one bar (string/fret, graces left out), sorted, for a bar-by-bar comparison.</summary>
    internal static List<string> Frets(MeasureModel bar) =>
        bar.Cells.SelectMany(c => c.Notes).Where(n => !n.IsGraceNote).Select(n => $"{n.StringIndex}/{(n.Dead ? "x" : n.Fret.ToString())}").OrderBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>Notes of <paramref name="expected"/> found in <paramref name="actual"/> (multiset), and the count expected.</summary>
    internal static (int Matched, int Total) Match(List<string> expected, List<string> actual)
    {
        var left = actual.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        var matched = 0;
        foreach (var note in expected)
            if (left.TryGetValue(note, out var n) && n > 0) { left[note] = n - 1; matched++; }
        return (matched, expected.Count);
    }

    /// <summary>Onset:value of each beat ("r" a rest); a bar of rests only, or none, is "rest" (an empty bar plays as a whole-bar rest).</summary>
    private static string Onsets(MeasureModel bar) => bar.Cells.All(c => c.IsRest || c.Notes.Count == 0) ? "rest" :
        string.Join(" ", MusicTime.BeatOnsets(bar.Cells).Select(b => $"{b.Start:0.##}:{b.Cell.DurationDenominator}{(b.Cell.IsRest ? "r" : "")}"));

    [AvaloniaFact]
    public void TabForgesOwnExportReadsBackFromItsPagePictures()
    {
        var song = Short(12);
        var path = Temp(".pdf");
        try
        {
            ScorePdfExport.Write(new SongDocument(() => null) { Project = song, IsNew = true }, new AppSettings(), 0, path, attachSong: false);
            Assert.DoesNotContain("/TabForgeProject", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path)));
            var watch = Stopwatch.StartNew();
            var result = PdfScoreImport.Read(File.ReadAllBytes(path), path, Context(path));
            _output.WriteLine($"read in {watch.Elapsed.TotalSeconds:0.0} s");
            _output.WriteLine(PdfSongBuilder.Notice(result.Project, result.Review, PdfScoreImport.PicturesKind));
            var track = Assert.Single(result.Project.Tracks);
            var source = song.Tracks[0];
            Assert.Equal(source.Measures.Count, track.Measures.Count);
            int matched = 0, total = 0, rhythm = 0;
            for (var b = 0; b < source.Measures.Count; b++)
            {
                var (m, t) = Match(Frets(source.Measures[b]), Frets(track.Measures[b]));
                (matched, total) = (matched + m, total + t);
                if (Onsets(source.Measures[b]) == Onsets(track.Measures[b])) rhythm++;
                else _output.WriteLine($"bar {b + 1}: expected {Onsets(source.Measures[b])}\n        read     {Onsets(track.Measures[b])}");
                if (m < t) _output.WriteLine($"bar {b + 1}: frets {string.Join(" ", Frets(source.Measures[b]))} read {string.Join(" ", Frets(track.Measures[b]))}");
            }
            _output.WriteLine($"frets {matched}/{total}, rhythm exact in {rhythm}/{source.Measures.Count} bars");
            Assert.True(matched >= total * 0.95, $"frets {matched}/{total}");
            Assert.True(rhythm >= source.Measures.Count * 0.75, $"rhythm exact in {rhythm}/{source.Measures.Count} bars");
            Assert.Equal(source.StringTunings.Count, track.StringTunings.Count);
        }
        finally { File.Delete(path); }
    }

    [AvaloniaFact]
    public void APictureFileOfAPageIsOneSong()
    {
        var song = Short(6);
        var document = new SongDocument(() => null) { Project = song, IsNew = true };
        var preview = ScorePdfExport.Preview(document, new AppSettings(), new ScorePdfExportChoice(new[] { 0 }, ScorePdfOutput.Parts, NotationMode.TabAndStaff), 4);
        using var page = preview.FirstPage ?? throw new InvalidOperationException(preview.Problem ?? "no preview");
        var path = Temp(".png");
        try
        {
            page.Save(path);
            var result = PdfScoreImport.ReadPicture(File.ReadAllBytes(path), path, Context(path));
            var track = Assert.Single(result.Project.Tracks);
            Assert.Equal(song.Tracks[0].Measures.Count, track.Measures.Count);
            var (matched, total) = Enumerable.Range(0, track.Measures.Count)
                .Select(b => Match(Frets(song.Tracks[0].Measures[b]), Frets(track.Measures[b]))).Aggregate((0, 0), (a, m) => (a.Item1 + m.Matched, a.Item2 + m.Total));
            _output.WriteLine($"frets {matched}/{total}");
            Assert.True(matched >= total * 0.95, $"frets {matched}/{total}");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void WithoutTheAppsDecoderAPictureFileIsRefusedPlainly()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGP4DwABAQEAGJ3XAAAAAElFTkSuQmCC");
        var refused = Assert.Throws<InvalidDataException>(() => PdfScoreImport.ReadPicture(png, "page.png", new ImportContext()));
        Assert.Equal(PdfScoreImport.NoPictureDecoder, refused.Message);
    }

    [Fact]
    public void APictureOverTheHeaderSizeLimitIsNotDecoded()
    {
        // A PNG header claiming 20000 x 20000 pixels (400 MP): refused from the header, before any pixel is decoded.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGP4DwABAQEAGJ3XAAAAAElFTkSuQmCC");
        png[16] = 0; png[17] = 0; png[18] = 0x4E; png[19] = 0x20; png[20] = 0; png[21] = 0; png[22] = 0x4E; png[23] = 0x20;
        Assert.Null(new SkiaPictureDecoder().Decode(png, InputLimits.MaxPdfImagePixels, PdfImageRef.MaxLongSide));
        Assert.Equal(TimeSpan.FromSeconds(61), ImportGuard.TimeBudgetFor("page.png"));
    }

    [Fact]
    public void ThePdfTimeBudgetGrowsWithItsPicturesUpToFiveMinutes()
    {
        var path = Temp(".pdf");
        try
        {
            File.WriteAllText(path, string.Concat(Enumerable.Repeat("<< /Subtype /Image /Width 9 >> /ImageMask true /ImageB ", 30)));
            Assert.Equal(TimeSpan.FromSeconds(90), ImportGuard.TimeBudgetFor(path));
            File.WriteAllText(path, string.Concat(Enumerable.Repeat("/Subtype/Image/", 400)));
            Assert.Equal(TimeSpan.FromMinutes(5), ImportGuard.TimeBudgetFor(path));
        }
        finally { File.Delete(path); }
    }

    private sealed class PictureSamplesFactAttribute : FactAttribute
    {
        public PictureSamplesFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("TABFORGE_PDF_PICTURE_SAMPLES") is not { Length: > 0 })
                Skip = "TABFORGE_PDF_PICTURE_SAMPLES is not set (the owner's picture PDFs are not in the repo)";
        }
    }

    /// <summary>The owner's picture PDFs (TABFORGE_PDF_PICTURE_SAMPLES: paths split by ';', read-only, never copied): bars, review and time
    /// per page; with a Guitar Pro file whose name ends in the PDF's name beside one, its tracks compared bar by bar.</summary>
    [PictureSamplesFact]
    public void TheOwnersPicturePdfsAreReadAndComparedWithTheirGuitarProFiles()
    {
        foreach (var path in Environment.GetEnvironmentVariable("TABFORGE_PDF_PICTURE_SAMPLES")!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Assert.True(File.Exists(path), path);
            var watch = Stopwatch.StartNew();
            var result = PdfScoreImport.Read(InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "score file"), path, Context(path));
            var seconds = watch.Elapsed.TotalSeconds;
            var song = result.Project;
            var pages = PdfImageRef.Count(File.ReadAllBytes(path));
            _output.WriteLine($"== {Path.GetFileName(path)}: {seconds:0.0} s for {pages} page pictures ({seconds / Math.Max(1, pages):0.00} s each), "
                + $"{song.Tracks.Count} tracks, bars {string.Join("/", song.Tracks.Select(t => t.Measures.Count))}, tempo {song.Tempo}");
            foreach (var group in result.Review.GroupBy(r => r.Reason).OrderByDescending(g => g.Count()))
                _output.WriteLine($"  {group.Key}: {group.Count()} (by track {string.Join(" ", group.GroupBy(r => r.Track).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}; "
                    + $"bars {string.Join(" ", group.Select(r => r.Bar).Distinct().Take(30))})");
            var flagged = result.Review.Where(r => r.Bar > 0 && r.Track == 1 && r.Reason != PdfScoreImport.UnknownSymbol).Take(12);
            _output.WriteLine("  track 1 first flagged: " + string.Join("; ", flagged.Select(r => $"bar {r.Bar} page {r.Page} system {r.System} {r.Reason}")));
            var name = Path.GetFileNameWithoutExtension(path);
            var gp = Directory.GetFiles(Path.GetDirectoryName(path)!, "*.gp").FirstOrDefault(g => Path.GetFileNameWithoutExtension(g).EndsWith(name, StringComparison.Ordinal));
            if (gp is null) continue;
            var source = GuitarProImporter.Import(gp);
            for (var k = 0; k < Math.Min(source.Tracks.Count, song.Tracks.Count); k++)
                Compare(source.Tracks[k], song.Tracks[k], $"{Path.GetFileName(gp)} track {k + 1}", k == 0);
        }
    }

    private void Compare(TrackModel truth, TrackModel read, string name, bool detail)
    {
        int matched = 0, total = 0, exactBars = 0, rhythm = 0, printed = 0, bars = Math.Min(truth.Measures.Count, read.Measures.Count);
        for (var b = 0; b < bars; b++)
        {
            var (m, t) = Match(Frets(truth.Measures[b]), Frets(read.Measures[b]));
            (matched, total) = (matched + m, total + t);
            if (m == t && Frets(read.Measures[b]).Count == t) exactBars++;
            if (Onsets(truth.Measures[b]) == Onsets(read.Measures[b])) rhythm++;
            else if (printed++ < (detail ? 40 : 6)) _output.WriteLine($"  {name} bar {b + 1} rhythm: gp {Onsets(truth.Measures[b])} | pdf {Onsets(read.Measures[b])}");
            if (m < t && detail) _output.WriteLine($"  bar {b + 1} frets: gp {string.Join(" ", Frets(truth.Measures[b]))} | pdf {string.Join(" ", Frets(read.Measures[b]))}");
        }
        _output.WriteLine($"  vs {name} ({truth.Name}, {truth.StringTunings.Count} strings): bars {read.Measures.Count}/{truth.Measures.Count}, frets {matched}/{total} "
            + $"({100.0 * matched / Math.Max(1, total):0.0}%), bars with exactly the same frets {exactBars}/{bars}, same rhythm {rhythm}/{bars}");
    }
}
