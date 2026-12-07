using System;
using System.Collections.Generic;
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

// Owns: notation-only pages read by the picture import: TabForge's own export with Show: notation only, saved as a page picture and read
//   back, its pitches (clef, key signature, accidentals, chords) and rhythm compared with the song, the frets chosen by the fingering engine.
// Does not own: tab pages (PdfRasterImportTests) or the degraded copies (PdfPictureRobustnessTests).
// Tests: PdfNotationOnlyImportTests (this file).
public sealed class PdfNotationOnlyImportTests
{
    private readonly ITestOutputHelper _output;

    public PdfNotationOnlyImportTests(ITestOutputHelper output) => _output = output;

    private static ImportContext Context(string path) =>
        new(new ImportGuard(CancellationToken.None, ImportGuard.TimeBudgetFor(path))) { Pictures = new SkiaPictureDecoder() };

    /// <summary>The demo song's first track cut to <paramref name="bars"/> bars, alone in its song.</summary>
    internal static SongProject Short(int bars)
    {
        var song = DemoSongFactory.Create();
        var track = song.Tracks.First(t => !t.IsAudio && t.Kind != TrackKind.Drums);
        track.Measures = track.Measures.Where(m => m.Cells.All(c => c.IsRest || c.DurationDenominator > 1)).Take(bars).ToList();
        song.Tracks = new List<TrackModel> { track };
        return song;
    }

    /// <summary>The first page of the song's export with Show: notation only, as a picture file at <paramref name="scale"/> times screen size.</summary>
    internal static string NotationPage(SongProject song, double scale)
    {
        var document = new SongDocument(() => null) { Project = song, IsNew = true };
        var preview = ScorePdfExport.Preview(document, new AppSettings(), new ScorePdfExportChoice(new[] { 0 }, ScorePdfOutput.Parts, NotationMode.StaffOnly), scale);
        using var page = preview.FirstPage ?? throw new InvalidOperationException(preview.Problem ?? "no preview");
        var path = Path.Combine(Path.GetTempPath(), $"tf-notation-{Guid.NewGuid():N}.png");
        page.Save(path, PngBitmapEncoderOptions.Default);
        return path;
    }

    /// <summary>The sounding pitches of one bar (graces left out), sorted.</summary>
    internal static List<int> Pitches(MeasureModel bar) =>
        bar.Cells.SelectMany(c => c.Notes).Where(n => !n.IsGraceNote && !n.Tied).Select(n => n.MidiValue).Order().ToList();

    /// <summary>Onset:value of each beat ("r" a rest); a bar of rests only, or none, is "rest".</summary>
    internal static string Onsets(MeasureModel bar) => bar.Cells.All(c => c.IsRest || c.Notes.Count == 0) ? "rest" :
        string.Join(" ", MusicTime.BeatOnsets(bar.Cells).Select(b => $"{b.Start:0.##}:{b.Cell.DurationDenominator}{(b.Cell.IsRest ? "r" : "")}"));

    /// <summary>Pitches of <paramref name="expected"/> found in <paramref name="actual"/> (multiset), and the count expected.</summary>
    internal static (int Matched, int Total) Match(List<int> expected, List<int> actual)
    {
        var left = actual.GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        var matched = 0;
        foreach (var p in expected)
            if (left.TryGetValue(p, out var n) && n > 0) { left[p] = n - 1; matched++; }
        return (matched, expected.Count);
    }

    /// <summary>Reads a notation-only picture and compares it with <paramref name="source"/> bar by bar: (pitches matched, pitches, bars
    /// with the same rhythm, bars, every bar holding a wrong or missing pitch flagged).</summary>
    internal (int Matched, int Total, int Rhythm, int Bars, bool WrongBarsFlagged) ReadBack(TrackModel source, string path, PdfImportResult result)
    {
        _output.WriteLine(PdfSongBuilder.Notice(result.Project, result.Review, PdfScoreImport.PictureFileKind));
        var track = Assert.Single(result.Project.Tracks);
        int matched = 0, total = 0, rhythm = 0;
        var flagged = true;
        var bars = Math.Min(source.Measures.Count, track.Measures.Count);
        for (var b = 0; b < bars; b++)
        {
            var (m, t) = Match(Pitches(source.Measures[b]), Pitches(track.Measures[b]));
            (matched, total) = (matched + m, total + t);
            if (Onsets(source.Measures[b]) == Onsets(track.Measures[b])) rhythm++;
            else _output.WriteLine($"bar {b + 1}: expected {Onsets(source.Measures[b])}\n        read     {Onsets(track.Measures[b])}");
            if (m == t && Pitches(track.Measures[b]).Count == t) continue;
            _output.WriteLine($"bar {b + 1}: pitches {string.Join(" ", Pitches(source.Measures[b]))} read {string.Join(" ", Pitches(track.Measures[b]))}");
            if (!result.Review.Any(r => r.Bar == b + 1)) { flagged = false; _output.WriteLine($"bar {b + 1} is wrong and not flagged"); }
        }
        _output.WriteLine($"{Path.GetFileName(path)}: pitches {matched}/{total}, rhythm exact in {rhythm}/{source.Measures.Count} bars, read {track.Measures.Count} bars");
        return (matched, total, rhythm, source.Measures.Count, flagged);
    }

    /// <summary>The demo's first twelve bars exported with Show: notation only (treble clef, sharps, 6/8 then 4/4, rests, ledger lines) read
    /// back from the page picture: a guitar track whose frets the engine chose, its pitches and rhythm as written.</summary>
    [AvaloniaFact]
    public void ANotationOnlyPageImportsWithItsPitchesAndRhythm()
    {
        var song = Short(12);
        var path = NotationPage(song, 4);
        try
        {
            var context = Context(path);
            var result = PdfScoreImport.ReadPicture(File.ReadAllBytes(path), path, context);
            var (matched, total, rhythm, bars, _) = ReadBack(song.Tracks[0], path, result);
            var track = result.Project.Tracks[0];
            Assert.Equal(bars, track.Measures.Count);
            Assert.True(matched >= 0.9 * total, $"pitches {matched}/{total}");
            Assert.True(rhythm >= 0.75 * bars, $"rhythm {rhythm}/{bars}");
            Assert.Equal(new[] { 0 }, context.PdfFacts?.FromNotation);
            Assert.All(track.Measures.SelectMany(m => m.Cells).SelectMany(c => c.Notes),
                n => Assert.Equal(n.MidiValue, track.NoteMidi(n.StringIndex, n.Fret)));
        }
        finally { File.Delete(path); }
    }
    /// <summary>A one-track song of the given bars (4/4) on <paramref name="track"/>, in <paramref name="key"/> (sharps +, flats -).</summary>
    internal static SongProject Song(TrackModel track, int key, IEnumerable<TabCell[]> bars)
    {
        var song = Short(1);
        song.KeySignature = key;
        track.Measures = bars.Select((cells, i) => new MeasureModel { Number = i + 1, TimeSigNum = 4, TimeSigDenom = 4, Cells = cells.ToList() }).ToList();
        song.Tracks = new List<TrackModel> { track };
        return song;
    }

    internal static TabCell Cell(TrackModel track, int den, int dots, params (int String, int Fret)[] notes) => new()
    {
        DurationDenominator = den, Dots = dots, IsRest = notes.Length == 0,
        Notes = notes.Select(n => new TabNote { StringIndex = n.String, Fret = n.Fret, MidiValue = track.NoteMidi(n.String, n.Fret) }).ToList(),
    };

    /// <summary>Three flats with a natural and a flat written in, chords, a dotted half, eighths, a rest, a tie into the next bar and a low
    /// whole-note chord with ledger lines: every pitch and value read back.</summary>
    [AvaloniaFact]
    public void KeySignatureAccidentalsChordsAndTiesAreRead()
    {
        var track = Short(1).Tracks[0];
        TabCell C(int den, int dots, params (int, int)[] notes) => Cell(track, den, dots, notes);
        var tied = C(2, 0, (2, 0));
        tied.Notes[0].Tied = true;
        var song = Song(track, -3, new[]
        {
            new[] { C(4, 0, (3, 1)), C(4, 0, (2, 3)), C(8, 0, (1, 4)), C(8, 0, (1, 0)), C(4, 0) },
            new[] { C(2, 1, (4, 1), (3, 1), (2, 0)), C(4, 0, (2, 1)) },
            new[] { C(8, 0, (0, 3)), C(8, 0, (0, 1)), C(8, 0, (1, 4)), C(8, 0, (1, 2)), C(2, 0, (2, 0)) },
            new[] { tied, C(2, 0, (2, 3)) },
            new[] { C(1, 0, (5, 3), (4, 5), (3, 5)) },
        });
        var path = NotationPage(song, 4);
        try
        {
            var result = PdfScoreImport.ReadPicture(File.ReadAllBytes(path), path, Context(path));
            var (matched, total, rhythm, bars, flagged) = ReadBack(track, path, result);
            Assert.Equal(total, matched);
            Assert.Equal(bars, rhythm);
            Assert.True(flagged);
            Assert.Contains(result.Project.Tracks[0].Measures[3].Cells.SelectMany(c => c.Notes), n => n.Tied);
        }
        finally { File.Delete(path); }
    }

    /// <summary>A bass part (TabForge prints it in treble, an octave above how it sounds, with up to six ledger lines below) comes back as a
    /// bass track with the same pitches: notes below a guitar's reach make a bass.</summary>
    [AvaloniaFact]
    public void ABassPartBecomesABassTrack()
    {
        var bass = new TrackModel { Name = "Bass", Kind = TrackKind.Bass, MidiChannel = 1, MidiProgram = 33, StringTunings = new List<int> { 43, 38, 33, 28 } };
        TabCell C(int den, params (int, int)[] notes) => Cell(bass, den, 0, notes);
        var song = Song(bass, 1, new[]
        {
            new[] { C(4, (3, 0)), C(4, (3, 3)), C(4, (2, 2)), C(4, (2, 0)) },
            new[] { C(8, (1, 2)), C(8, (1, 4)), C(8, (0, 2)), C(8, (0, 4)), C(2, (3, 5)) },
            new[] { C(1, (3, 2)) },
        });
        var path = NotationPage(song, 4);
        try
        {
            var result = PdfScoreImport.ReadPicture(File.ReadAllBytes(path), path, Context(path));
            var (matched, total, rhythm, bars, flagged) = ReadBack(bass, path, result);
            Assert.Equal(TrackKind.Bass, result.Project.Tracks[0].Kind);
            Assert.Equal(total, matched);
            Assert.Equal(bars, rhythm);
            Assert.True(flagged);
        }
        finally { File.Delete(path); }
    }
}
