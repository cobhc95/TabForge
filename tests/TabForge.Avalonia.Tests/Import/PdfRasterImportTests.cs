using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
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

namespace TabForge.Avalonia.Tests;

// Owns: the picture import of tab (File > Import > PDF or picture): TabForge's own PDF export without its attached song read back from its
//   page pictures (frets, bars, rhythm from the notation staff), a picture file of a page (PNG, JPEG or GIF) through the app's SkiaSharp decoder, the picture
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
        // The demo's bars of sixteen whole notes (far more than their time signature holds) are left out: no page can say what they hold.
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
            Assert.Equal(source.StringTunings, track.StringTunings);
            Assert.DoesNotContain(result.Review, r => r.Reason is PdfScoreImport.TuningGuessed or PdfScoreImport.TuningUnconfirmed);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Half, whole, dotted half and a half-note chord in 4/4: hollow heads with and without a stem.</summary>
    [AvaloniaFact]
    public void HalfAndWholeNotesAreReadFromHollowHeads()
    {
        var song = Short(1);
        var track = song.Tracks[0];
        TabCell Cell(int den, int dots, params (int String, int Fret)[] notes) => new()
        {
            DurationDenominator = den, Dots = dots, IsRest = notes.Length == 0,
            Notes = notes.Select(n => new TabNote { StringIndex = n.String, Fret = n.Fret, MidiValue = track.NoteMidi(n.String, n.Fret) }).ToList(),
        };
        var bars = new[]
        {
            new[] { Cell(2, 0, (2, 5)), Cell(2, 0, (1, 7)) },
            new[] { Cell(1, 0, (3, 2)) },
            new[] { Cell(2, 1, (0, 3)), Cell(4, 0, (4, 5)) },
            new[] { Cell(4, 0, (2, 2)), Cell(4, 0, (2, 4)), Cell(2, 0, (1, 5), (2, 5)) },
            new[] { Cell(1, 0, (5, 3), (4, 5), (3, 5)) },
        };
        track.Measures = bars.Select((cells, i) => new MeasureModel { Number = i + 1, TimeSigNum = 4, TimeSigDenom = 4, Cells = cells.ToList() }).ToList();
        var path = Temp(".pdf");
        try
        {
            ScorePdfExport.Write(new SongDocument(() => null) { Project = song, IsNew = true }, new AppSettings(), 0, path, attachSong: false);
            var result = PdfScoreImport.Read(File.ReadAllBytes(path), path, Context(path));
            _output.WriteLine(PdfSongBuilder.Notice(result.Project, result.Review, PdfScoreImport.PicturesKind));
            var read = Assert.Single(result.Project.Tracks);
            Assert.Equal(bars.Length, read.Measures.Count);
            for (var b = 0; b < bars.Length; b++)
            {
                _output.WriteLine($"bar {b + 1}: expected {Onsets(track.Measures[b])} read {Onsets(read.Measures[b])}");
                Assert.Equal(Frets(track.Measures[b]), Frets(read.Measures[b]));
            }
            Assert.All(Enumerable.Range(0, bars.Length), b => Assert.Equal(Onsets(track.Measures[b]), Onsets(read.Measures[b])));
            Assert.DoesNotContain(result.Review, r => r.Reason is PdfScoreImport.RhythmGuessed or PdfScoreImport.LengthMismatch);
        }
        finally { File.Delete(path); }
    }

    /// <summary>A drum track's page (its TAB lines carry GM drum numbers) comes back as a drum track on channel 10 with the same sounds.</summary>
    [AvaloniaFact]
    public void ADrumStaffComesBackAsADrumTrack()
    {
        var song = DemoSongFactory.Create();
        var drums = song.Tracks.First(t => !t.IsAudio && t.Kind == TrackKind.Drums);
        drums.Measures = drums.Measures.Where(m => m.Cells.Any(c => c.Notes.Count > 0) && m.Cells.All(c => c.IsRest || c.DurationDenominator > 1)).Take(4).ToList();
        song.Tracks = new List<TrackModel> { drums };
        var path = Temp(".pdf");
        try
        {
            ScorePdfExport.Write(new SongDocument(() => null) { Project = song, IsNew = true }, new AppSettings(), 0, path, attachSong: false);
            var result = PdfScoreImport.Read(File.ReadAllBytes(path), path, Context(path));
            _output.WriteLine(PdfSongBuilder.Notice(result.Project, result.Review, PdfScoreImport.PicturesKind));
            var read = Assert.Single(result.Project.Tracks);
            Assert.Equal(TrackKind.Drums, read.Kind);
            Assert.Equal(9, read.MidiChannel);
            Assert.DoesNotContain(result.Review, r => r.Reason is PdfScoreImport.TuningGuessed or PdfScoreImport.TuningFromFirstTrack);
            int matched = 0, total = 0;
            for (var b = 0; b < drums.Measures.Count; b++)
            {
                var (m, n) = Match(Hits(drums.Measures[b], false), Hits(read.Measures[b], false));
                _output.WriteLine($"bar {b + 1}: gp {string.Join(" ", Hits(drums.Measures[b], true))} | read {string.Join(" ", Hits(read.Measures[b], true))}");
                (matched, total) = (matched + m, total + n);
            }
            Assert.True(total > 0 && matched >= 0.9 * total, $"drum sounds {matched}/{total}");
        }
        finally { File.Delete(path); }
    }

    /// <summary>TabForge's label ("Tuning  Drop C" over "C  G  C  F  A  D") is read, its notes checked against its name.</summary>
    [AvaloniaTheory]
    [InlineData(new[] { 62, 57, 53, 48, 43, 36 })]
    [InlineData(new[] { 62, 57, 53, 48, 43, 38 })]
    [InlineData(new[] { 63, 58, 54, 49, 44, 39 })]
    [InlineData(new[] { 61, 59, 55, 50, 45, 40 })]
    public void TheTuningLabelIsReadFromThePagePicture(int[] tuning)
    {
        var song = Short(2);
        song.Tracks[0].StringTunings = tuning.ToList();
        var path = Temp(".pdf");
        try
        {
            ScorePdfExport.Write(new SongDocument(() => null) { Project = song, IsNew = true }, new AppSettings(), 0, path, attachSong: false);
            var result = PdfScoreImport.Read(File.ReadAllBytes(path), path, Context(path));
            _output.WriteLine(PdfSongBuilder.Notice(result.Project, result.Review, PdfScoreImport.PicturesKind));
            Assert.Equal(tuning, Assert.Single(result.Project.Tracks).StringTunings);
            Assert.DoesNotContain(result.Review, r => r.Reason is PdfScoreImport.TuningGuessed or PdfScoreImport.TuningUnconfirmed);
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
            page.Save(path, PngBitmapEncoderOptions.Default);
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

    /// <summary>A GIF (its first frame) is a picture file like a PNG: the app's decoder reads it and File &gt; Import offers it.</summary>
    [Fact]
    public void AGifIsReadLikeAnyPicture()
    {
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        var image = new SkiaPictureDecoder().Decode(gif, InputLimits.MaxPdfImagePixels, PdfImageRef.MaxLongSide);
        Assert.NotNull(image);
        Assert.Equal((1, 1), (image!.Width, image.Height));
        Assert.True(FileTypes.IsPicture(".gif"));
        Assert.Contains("*.gif", PdfImportPromptPresenter.FileFilter, StringComparison.Ordinal);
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
        public PictureSamplesFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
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
            {
                if (source.Tracks[k].Kind == TrackKind.Drums) CompareDrums(source.Tracks[k], song.Tracks[k], $"{Path.GetFileName(gp)} track {k + 1}");
                Compare(source.Tracks[k], song.Tracks[k], $"{Path.GetFileName(gp)} track {k + 1}", k == 0);
            }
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
        _output.WriteLine($"  {name} tuning: gp {string.Join(" ", truth.StringTunings)} | pdf {string.Join(" ", read.StringTunings)}"
            + (truth.StringTunings.SequenceEqual(read.StringTunings) ? " (same)" : " (DIFFERENT)"));
        _output.WriteLine($"  vs {name} ({truth.Name}, {truth.StringTunings.Count} strings): bars {read.Measures.Count}/{truth.Measures.Count}, frets {matched}/{total} "
            + $"({100.0 * matched / Math.Max(1, total):0.0}%), bars with exactly the same frets {exactBars}/{bars}, same rhythm {rhythm}/{bars}");
    }

    /// <summary>A drum track by what it plays: each hit as onset:GM pitch (the line it is printed on does not matter), and the pitches alone.</summary>
    private void CompareDrums(TrackModel truth, TrackModel read, string name)
    {
        int timed = 0, pitched = 0, total = 0, bars = Math.Min(truth.Measures.Count, read.Measures.Count);
        for (var b = 0; b < bars; b++)
        {
            var (m, t) = Match(Hits(truth.Measures[b], true), Hits(read.Measures[b], true));
            (timed, total) = (timed + m, total + t);
            pitched += Match(Hits(truth.Measures[b], false), Hits(read.Measures[b], false)).Matched;
        }
        _output.WriteLine($"  {name} drums: kind gp {truth.Kind} | pdf {read.Kind}, channel {read.MidiChannel + 1}; hits with the same pitch and onset {timed}/{total} "
            + $"({100.0 * timed / Math.Max(1, total):0.0}%), same pitch in the bar {pitched}/{total} ({100.0 * pitched / Math.Max(1, total):0.0}%)");
    }

    private static List<string> Hits(MeasureModel bar, bool onset) =>
        MusicTime.BeatOnsets(bar.Cells).SelectMany(b => b.Cell.Notes.Where(n => !n.IsGraceNote && !n.Tied).Select(n => onset ? $"{b.Start:0.##}:{n.MidiValue}" : $"{n.MidiValue}"))
            .ToList();
}
