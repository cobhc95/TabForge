using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Services.Import;
using TabForge.Services.Music;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the tab PDF import (File > Import > PDF): generated vector PDFs with the probed Guitar Pro geometry read back to the exact song in
//   every structure variant, a tied-over note (a head with no fret), the plain refusals (password, a blank page picture, no tab staff) and the limits (bomb, cycle, truncation);
//   the owner's sample file when TABFORGE_PDF_SAMPLE points at it.
// Does not own: the menu row (MainWindowMenuTests) or the worker transport (TestGuitarProImportWorker).
// Tests: PdfImportTests (this file).
public sealed class PdfImportTests
{
    private const string Standard = "This score file is invalid, truncated, or unsupported.";
    private readonly ITestOutputHelper _output;

    public PdfImportTests(ITestOutputHelper output) => _output = output;

    private static PdfImportResult Read(SyntheticTabPdf.Options options) =>
        PdfScoreImport.Read(SyntheticTabPdf.Write(options), "synthetic.pdf", new ImportContext());

    private static string Beat(double start, TabCell cell) =>
        $"{start.ToString(CultureInfo.InvariantCulture)}:{cell.DurationDenominator}:" + (cell.IsRest ? "rest"
            : string.Join(",", cell.Notes.OrderByDescending(n => n.StringIndex).Select(n => $"{n.StringIndex}/{n.Fret}")));

    private static List<string> Beats(MeasureModel measure) => MusicTime.BeatOnsets(measure.Cells).Select(b => Beat(b.Start, b.Cell)).ToList();

    public static TheoryData<string> Variants => new() { "plain", "compressed", "text arrays", "scaled", "contents array", "broken xref" };

    [Theory]
    [MemberData(nameof(Variants))]
    public void EveryStructureVariantReadsTheExactSong(string variant)
    {
        var result = Read(variant switch
        {
            "compressed" => new SyntheticTabPdf.Options { Compress = true },
            "text arrays" => new SyntheticTabPdf.Options { TextArrays = true },
            "scaled" => new SyntheticTabPdf.Options { Scale = 2 },
            "contents array" => new SyntheticTabPdf.Options { SplitContents = true, Compress = true },
            "broken xref" => new SyntheticTabPdf.Options { BreakXref = true },
            _ => new SyntheticTabPdf.Options(),
        });
        var song = result.Project;
        Assert.Equal("Synthetic Song", song.Title);
        Assert.Equal(100, song.Tempo);
        Assert.Equal((4, 4), (song.TimeSignatureNumerator, song.TimeSignatureDenominator));
        var track = Assert.Single(song.Tracks);
        Assert.Equal(new[] { 64, 59, 55, 50, 45, 40 }, track.StringTunings);
        Assert.Equal(2, track.Measures.Count);
        Assert.Equal(new[] { "0:4:5/0,4/2", "4:8:2/9", "6:8:1/7", "8:2:0/0" }, Beats(track.Measures[0]));
        Assert.Equal(new[] { "0:16:5/3", "1:16:5/5", "2:8:rest", "4:4:3/2", "8:2:rest" }, Beats(track.Measures[1]));
        Assert.Equal(new[] { 40, 47 }, track.Measures[0].Cells[0].Notes.Select(n => n.MidiValue).OrderBy(m => m));
        Assert.Equal("Intro", Assert.Single(song.Markers).Title);
        Assert.Empty(result.Review);
    }

    [Fact]
    public void ATwoDigitFretIsOneNumberAndAnInferredGlyphCodeIsFlagged()
    {
        var result = Read(new SyntheticTabPdf.Options { SecondBarFret = 12 });
        Assert.Equal("4:4:3/12", Beats(result.Project.Tracks[0].Measures[1])[3]);
        var item = Assert.Single(result.Review);
        Assert.Equal((2, 1, 1, PdfScoreImport.Unconfirmed), (item.Bar, item.Page, item.System, item.Reason));
    }

    [Fact]
    public void ANoteHeadWithoutAFretIsTheTiedOverPreviousNote()
    {
        var result = Read(new SyntheticTabPdf.Options { TieOver = true });
        var bar = result.Project.Tracks[0].Measures[0];
        Assert.Equal(new[] { "0:4:5/0,4/2", "4:8:2/9", "6:8:1/7", "8:4:0/0", "12:4:0/0" }, Beats(bar));
        Assert.Equal(new[] { false, true }, MusicTime.BeatOnsets(bar.Cells).Skip(3).Select(b => b.Cell.Notes.Single().Tied));
        Assert.Empty(result.Review);
    }

    [Fact]
    public void ThePdfRouteGoesThroughTheImporterAndReportsItsReviewList()
    {
        var context = new ImportContext();
        var song = GuitarProImporter.ImportBytes(SyntheticTabPdf.Write(new SyntheticTabPdf.Options { SecondBarFret = 12 }), "tab.pdf", context);
        Assert.Equal(2, song.Tracks[0].Measures.Count);
        Assert.Equal("PDF import: 1 track, 2 bars; 1 bar needs review (fret glyph code not confirmed: 1). Review: bar 2 (page 1, system 1): fret glyph code not confirmed.", context.PdfNotice);
        var notices = new List<string>();
        context.AddNoticesTo(notices);
        Assert.Contains(context.PdfNotice, notices);
        Assert.Contains(".pdf", FileTypes.Importable);
        Assert.DoesNotContain(".pdf", FileTypes.AllOpenable);
        Assert.DoesNotContain(".pdf", FileTypes.OpenInApp);
    }

    [Fact]
    public void AnEncryptedPdfIsRefusedAsPasswordProtected() =>
        Assert.Equal("This PDF is password-protected.", Assert.Throws<InvalidDataException>(() => Read(new SyntheticTabPdf.Options { Encrypt = true })).Message);

    [Fact]
    public void APicturesOnlyPdfWithNoStaffInItsPictureGetsThePlainMessage() =>
        Assert.Equal(PdfScoreImport.NoStaffInPictures, Assert.Throws<InvalidDataException>(() => Read(new SyntheticTabPdf.Options { PicturesOnly = true })).Message);

    [Fact]
    public void APdfWithoutATabStaffGetsThePlainMessage() =>
        Assert.Equal(PdfScoreImport.NoTabStaff, Assert.Throws<InvalidDataException>(() => Read(new SyntheticTabPdf.Options { NoTab = true })).Message);

    [Theory]
    [InlineData("bomb")]
    [InlineData("cycle")]
    [InlineData("truncated")]
    [InlineData("not a pdf")]
    public void DamagedOrHostileFilesAreRefusedFastWithTheStandardMessage(string kind)
    {
        var bytes = kind switch
        {
            "bomb" => SyntheticTabPdf.Write(new SyntheticTabPdf.Options { BombBytes = 32 * 1024 * 1024 }),
            "cycle" => SyntheticTabPdf.Write(new SyntheticTabPdf.Options { PageTreeCycle = true }),
            "truncated" => SyntheticTabPdf.Write()[..(SyntheticTabPdf.Write().Length / 2)],
            _ => "PK\u0003\u0004 not a pdf"u8.ToArray(),
        };
        var watch = Stopwatch.StartNew();
        var ex = Assert.Throws<InvalidDataException>(() => PdfScoreImport.Read(bytes, "hostile.pdf", new ImportContext()));
        Assert.Equal(Standard, ex.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "refused slowly: " + watch.Elapsed);
    }

    private sealed class PdfSampleFactAttribute : FactAttribute
    {
        public PdfSampleFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1) : base(sourceFilePath, sourceLineNumber)
        {
            if (Environment.GetEnvironmentVariable("TABFORGE_PDF_SAMPLE") is not { Length: > 0 } path || !File.Exists(path))
                Skip = "TABFORGE_PDF_SAMPLE is not set (the owner's Guitar Pro PDF is not in the repo)";
        }
    }

    /// <summary>The probed owner file (read-only, never copied): 119 bars, D standard, 116 BPM, the first bar's frets as the probe measured them.</summary>
    [PdfSampleFact]
    public void TheOwnersGuitarProPdfReadsAsTheProbeMeasured()
    {
        var path = Environment.GetEnvironmentVariable("TABFORGE_PDF_SAMPLE")!;
        var result = PdfScoreImport.Read(InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "score file"), path, new ImportContext());
        var song = result.Project;
        var track = Assert.Single(song.Tracks);
        _output.WriteLine(PdfSongBuilder.Notice(song, result.Review));
        foreach (var group in result.Review.GroupBy(r => r.Reason)) _output.WriteLine($"{group.Key}: {group.Count()} (bars {string.Join(" ", group.Select(r => r.Bar).Take(40))})");
        for (var b = 0; b < 8; b++) _output.WriteLine($"bar {b + 1}: {string.Join("  ", Beats(track.Measures[b]))}");
        Assert.Equal(119, track.Measures.Count);
        Assert.Equal(new[] { 62, 57, 53, 48, 43, 38 }, track.StringTunings);
        Assert.Equal(116, song.Tempo);
        Assert.Equal(new[] { "5/0,4/2", "5/0,4/5" }, MusicTime.BeatOnsets(track.Measures[0].Cells).Where(b => !b.Cell.IsRest && !b.Cell.Notes.All(n => n.Tied))
            .Select(b => string.Join(",", b.Cell.Notes.OrderByDescending(n => n.StringIndex).Select(n => $"{n.StringIndex}/{n.Fret}"))));
    }

    // A staff too narrow for its right bar line keeps one bar x and so no bar: a tempo read above it has no bar to land on (it used to fail the whole import).
    [Fact]
    public void ASystemWithoutBarsHasNoBarForATempo()
    {
        Assert.Equal(-1, PdfScoreImport.BarAt(new PdfSystem(1, 1, new List<PdfUnit>(), new List<double> { 100 }, 0), 120));
        Assert.Equal(1, PdfScoreImport.BarAt(new PdfSystem(1, 1, new List<PdfUnit>(), new List<double> { 100, 200, 300 }, 0), 250));
    }
}
