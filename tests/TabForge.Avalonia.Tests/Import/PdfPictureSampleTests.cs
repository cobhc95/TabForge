using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Services.Import;
using TabForge.Services.Music;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the owner's picture files (screenshots, phone photos) read through File > Import > PDF or picture when TABFORGE_PICTURE_SAMPLE_FILES
//   names them: what each gives (bars, frets, rhythm, review), and for the small fingerstyle screenshot the frets and rhythm checked by eye.
// Does not own: the rendered-page tests (PdfRasterImportTests, PdfNotationImportTests) or the PDF samples (PdfRasterImportTests).
// Tests: PdfPictureSampleTests (this file).
public sealed class PdfPictureSampleTests
{
    private const string Variable = "TABFORGE_PICTURE_SAMPLE_FILES";
    private readonly ITestOutputHelper _output;

    public PdfPictureSampleTests(ITestOutputHelper output) => _output = output;

    private sealed class PictureSampleFactAttribute : FactAttribute
    {
        public PictureSampleFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
        {
            if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 })
                Skip = Variable + " is not set (the owner's picture files are not in the repo)";
        }
    }

    private static string Cells(MeasureModel bar) => string.Join(" ", MusicTime.BeatOnsets(bar.Cells).Select(b =>
        $"{b.Start:0.##}:{b.Cell.DurationDenominator}{(b.Cell.Dots > 0 ? "." : "")}{(b.Cell.IsRest ? "r" : "[" + string.Join(",", b.Cell.Notes.Select(n => $"{n.StringIndex}/{n.Fret}")) + "]")}"));

    /// <summary>Each picture (paths split by ';', read-only, never copied) imports; its bars, cells and review list are written out.</summary>
    [PictureSampleFact]
    public void TheOwnersPictureFilesImport()
    {
        foreach (var path in Environment.GetEnvironmentVariable(Variable)!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Assert.True(File.Exists(path), path);
            var context = new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = PdfScoreImport.ReadPicture(InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "picture"), path, context);
            var song = result.Project;
            _output.WriteLine($"== {Path.GetFileName(path)}: {watch.Elapsed.TotalSeconds:0.0} s; {PdfSongBuilder.Notice(song, result.Review, PdfScoreImport.PictureFileKind)}");
            foreach (var track in song.Tracks)
            {
                _output.WriteLine($"  {track.Name} ({track.Kind}), tuning {string.Join(" ", track.StringTunings)}, capo {track.Capo}, tempo {song.Tempo}");
                for (var b = 0; b < track.Measures.Count; b++)
                    _output.WriteLine($"  bar {b + 1} {track.Measures[b].TimeSigNum ?? song.TimeSignatureNumerator}/{track.Measures[b].TimeSigDenom ?? song.TimeSignatureDenominator}: "
                        + Cells(track.Measures[b]));
            }
            Assert.NotEmpty(song.Tracks);
            Assert.All(song.Tracks, t => Assert.NotEmpty(t.Measures));
        }
    }

    /// <summary>The frets of the fingerstyle screenshot (8 systems, tab only, tab spacing about 7 pixels) read by eye from enlarged crops: per
    /// system, the note columns left to right, each column its string (0 = top line) and fret digit pairs.</summary>
    private static string[] SmallScreenshotColumns() =>
    [
        "43 32 20 11 53 30 20 10 40 32 22 11 50 32 20 10 51 43 33 22 50 43 32 20 51 43 33 22 53 30 20 10 0043 20 11 20 1353 30 20 30",
        "1140 32 22 32 1050 32 20 32 2251 43 33 43 2050 43 32 43 2251 43 33 43 1053 30 20 30 1143 20 00 20 031053 20 01 20 001140 22 11 22 001050 20 13 20",
        "112251 43 22 43 1132 20 00 20 0133 22 05 22 031053 20 01 20 1143 10 11 32 3053 20 13 00 2240 11 10 22 3250 00 03 05 012233 00 13 01 001143 13 11 10",
        "2233 20 33 32 203053 01 00 13 002043 13 00 16 032453 13 03 16 002540 05 03 01 031050 01 00 13 2533 22 05 07 081525 07 05 18 012233 00 13 05 031020 05 03 01",
        "03112043 00 01 03 00 01 0353 20 22 10 11 13 00 01 0040 11 13 00 32 33 2050 22 20 33 20 11 10 11 2233 11 10 22 20 33 2043 33 32 33 20 22 10 11",
        "2233 11 10 11 10 11 102053 11 13 11 13 00 01 03 002043 11 13 00 13 11 132053 10 11 13 00 13 11 10 113240 22 10 11 11 13 003250 01 00 13 00 11 10 11",
        "2233 11 10 22 20 33 2043 33 32 33 20 22 10 11 2233 11 10 11 10 22 102053 11 13 11 10 11 22 10 002043 11 20 00 001053 01 00 13",
        "112240 32 22 11 112050 13 11 10 2251 43 33 43 2050 43 32 43 2251 43 33 43 1053 30 20 33 11203243",
    ];

    /// <summary>How many of <paramref name="truth"/>'s notes the read columns hold, the two column lists aligned for the most notes in common
    /// (a column missed or split costs only its own notes).</summary>
    private static int NotesRight(List<HashSet<(int, int)>> truth, List<HashSet<(int, int)>> read)
    {
        var best = new int[truth.Count + 1, read.Count + 1];
        for (var i = 1; i <= truth.Count; i++)
            for (var j = 1; j <= read.Count; j++)
                best[i, j] = Math.Max(Math.Max(best[i - 1, j], best[i, j - 1]), best[i - 1, j - 1] + truth[i - 1].Count(read[j - 1].Contains));
        return best[truth.Count, read.Count];
    }

    /// <summary>The owner's small fingerstyle screenshot (the first file named): enlarged before its glyphs are read, its frets mostly right, the
    /// rhythm read from the stems and beams over the tab, tempo 60; what it cannot be sure of (frets, 4/4, capo text) is flagged.</summary>
    [PictureSampleFact]
    public void TheSmallFingerstyleScreenshotReadsItsFretsAndRhythm()
    {
        var path = Environment.GetEnvironmentVariable(Variable)!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
        if (!Path.GetFileName(path).StartsWith("Screenshot 2026-12-06 18-04-47", StringComparison.Ordinal)) return;
        var context = new ImportContext(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };
        var result = PdfScoreImport.ReadPicture(InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "picture"), path, context);
        var track = Assert.Single(result.Project.Tracks);
        Assert.Equal(33, track.Measures.Count);
        Assert.Equal(60, result.Project.Tempo);
        var truth = SmallScreenshotColumns().SelectMany(s => s.Split(' '))
            .Select(c => Enumerable.Range(0, c.Length / 2).Select(i => (c[2 * i] - '0', c[2 * i + 1] - '0')).ToHashSet()).ToList();
        var read = track.Measures.SelectMany(m => MusicTime.BeatOnsets(m.Cells)).Select(b => b.Cell).Where(c => !c.IsRest)
            .Select(c => c.Notes.Select(n => (n.StringIndex, n.Fret)).ToHashSet()).ToList();
        var right = NotesRight(truth, read);
        var total = truth.Sum(c => c.Count);
        _output.WriteLine($"notes right {right} of {total}; columns read {read.Count} of {truth.Count}");
        Assert.True(right >= 0.88 * total, $"{right} of {total} notes right");
        var unread = result.Review.Where(r => r.Reason is PdfScoreImport.RhythmGuessed).Select(r => r.Bar).Distinct().Count();
        Assert.True(unread <= 3, $"{unread} bars with guessed rhythm");
        Assert.Contains(result.Review, r => r.Reason == PdfScoreImport.SignatureGuessed);
        Assert.Contains(result.Review, r => r.Reason.Contains("capo", StringComparison.Ordinal));
        // The fingerstyle eighths: bar 2 is eight eighth notes as printed.
        Assert.Equal(Enumerable.Repeat(8, 8), MusicTime.BeatOnsets(track.Measures[1].Cells).Select(b => b.Cell.DurationDenominator));
    }
}
