using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Presets;
using TabForge.Presets.FullDemoSong;
using TabForge.Score;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the three PDF outputs and the page size: parts add up the single-track exports, one file per track writes the named files, the band
//   score stacks every chosen track with its bars aligned and never splits a group, one track equals the single-track export byte for byte,
//   the size re-flows the pages, every system lies whole on its page, the paper and the fret backing are white, and the last system keeps its TAB.
// Does not own: the window (ScorePdfExportWindowTests) or the choices (ScorePdfExportPresenterTests).
// Tests: ScorePdfExportOutputTests (this file).
public class ScorePdfExportOutputTests
{
    private static SongDocument Doc(SongProject project) => new(() => null) { Project = project, IsNew = true };

    private static int[] NotationTracks(SongProject project, int count) =>
        Enumerable.Range(0, project.Tracks.Count).Where(i => !project.Tracks[i].IsAudio && project.Tracks[i].Kind != TrackKind.Drums).Take(count).ToArray();

    private static ScorePdfExportChoice Choice(int[] tracks, ScorePdfOutput output = ScorePdfOutput.Parts, NotationMode show = NotationMode.TabAndStaff,
        int size = ScorePdfExportPresenter.DefaultSize) => new(tracks, output, show, size);

    private static string TempPdf() => Path.Combine(Path.GetTempPath(), $"tf-pdf-{Guid.NewGuid():N}.pdf");

    /// <summary>A short song whose last bar holds the highest note of the track: the marks it brings make the systems taller than an empty bar's.</summary>
    private static SongProject TallLastSystem()
    {
        var song = DemoSongFactory.Create();
        var track = song.Tracks[0];
        track.Measures = track.Measures.Take(9).ToList();
        foreach (var other in song.Tracks.Skip(1)) other.Measures = other.Measures.Take(9).ToList();
        var cell = track.Measures[^1].Cells[0];
        cell.Notes.Clear();
        cell.Notes.Add(new TabNote { StringIndex = 0, Fret = 24, Techniques = { "Bend" } });
        return song;
    }

    [AvaloniaFact]
    public async Task PartsAddUpTheSingleTrackExports()
    {
        var document = Doc(DemoSongFactory.Create());
        var tracks = NotationTracks(document.Project, 3);
        var paths = new List<string>();
        try
        {
            var single = 0;
            foreach (var track in tracks)
            {
                paths.Add(TempPdf());
                single += ScorePdfExport.Write(document, new AppSettings(), track, paths[^1]);
            }
            paths.Add(TempPdf());
            var parts = await ScorePdfExport.WritePartsAsync(document, new AppSettings(), Choice(tracks), paths[^1]);
            Assert.Equal(single, parts);
        }
        finally { foreach (var path in paths) File.Delete(path); }
    }

    [AvaloniaFact]
    public async Task OneTrackAtNormalSizeIsTheSingleTrackExportByteForByte()
    {
        var document = Doc(DemoSongFactory.Create());
        var track = NotationTracks(document.Project, 1);
        var (single, parts, band) = (TempPdf(), TempPdf(), TempPdf());
        try
        {
            ScorePdfExport.Write(document, new AppSettings(), track[0], single);
            await ScorePdfExport.WritePartsAsync(document, new AppSettings(), new ScorePdfExportChoice(track, ScorePdfOutput.Parts, NotationMode.TabAndStaff), parts);
            await ScorePdfExport.WriteBandScoreAsync(document, new AppSettings(), Choice(track, ScorePdfOutput.BandScore), band);
            Assert.Equal(File.ReadAllBytes(single), File.ReadAllBytes(parts));
            Assert.Equal(File.ReadAllBytes(single), File.ReadAllBytes(band));
        }
        finally { File.Delete(single); File.Delete(parts); File.Delete(band); }
    }

    [AvaloniaFact]
    public async Task OneFilePerTrackWritesTheNamedFilesBesideTheChosenPath()
    {
        var document = Doc(DemoSongFactory.Create());
        var tracks = NotationTracks(document.Project, 2);
        var folder = Path.Combine(Path.GetTempPath(), $"tf-pdf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var names = tracks.Select(t => document.Project.Tracks[t].Name).ToList();
            var paths = ScorePdfExportPresenter.FilePaths(Path.Combine(folder, "Song.pdf"), names);
            await ScorePdfExport.WriteFilePerTrackAsync(document, new AppSettings(), Choice(tracks, ScorePdfOutput.FilePerTrack), paths);

            Assert.Equal(names.Select(n => $"Song - {n}.pdf").OrderBy(n => n), Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(n => n));
            foreach (var path in paths) Assert.StartsWith("%PDF-1.4", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path), 0, 8));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [AvaloniaFact]
    public void TheBandScoreStacksEveryTrackWithItsBarsAlignedAndKeepsGroupsWhole()
    {
        var document = Doc(DemoSongFactory.Create());
        var tracks = NotationTracks(document.Project, 3);
        var band = ScorePdfExport.LayOutBand(document, new AppSettings(), Choice(tracks, ScorePdfOutput.BandScore));

        Assert.Equal(tracks.Length, band.Staves.Count);
        var top = band.Staves[0].Probe.Layout.GetLayout();
        foreach (var staff in band.Staves)
        {
            var layout = staff.Probe.Layout.GetLayout();
            Assert.Equal(band.Systems, layout.SystemCount);
            for (var s = 0; s < band.Systems; s++)
            {
                Assert.Equal(top.Systems[s].Measures.Select(m => m.MeasureIndex), layout.Systems[s].Measures.Select(m => m.MeasureIndex));
                for (var m = 0; m < top.Systems[s].Measures.Count; m++) Assert.Equal(top.Systems[s].Measures[m].X, layout.Systems[s].Measures[m].X, 6);
            }
        }
        var placed = 0;
        for (var i = 0; i < band.Pages.Count; i++)
        {
            var header = i == 0 ? band.Header : 0;
            Assert.Equal(i == 0 ? 0 : band.Header + placed * band.GroupHeight, band.Pages[i].Top, 6);
            var groups = (band.Pages[i].Height - header) / band.GroupHeight;
            Assert.Equal(Math.Round(groups), groups, 6);
            placed += (int)Math.Round(groups);
        }
        Assert.Equal(band.Systems, placed);
        var single = ScorePdfExport.LayOutPart(document, new AppSettings(), Choice(tracks), 0);
        Assert.True(band.Pages.Count >= single.Pages.Count);
    }

    [AvaloniaFact]
    public void ASmallerSizeFitsMoreOnAPageAndALargerOneLess()
    {
        var document = Doc(DemoSongFactory.Create());
        var track = NotationTracks(document.Project, 1);
        var layouts = new[] { 60, 100, 160 }.Select(size => ScorePdfExport.LayOutPart(document, new AppSettings(), Choice(track, size: size), 0)).ToList();
        int PerPage(ScorePdfExport.PartLayout part) => (int)Math.Round((part.Pages[0].Height - part.Header) / part.SystemHeight);

        Assert.True(PerPage(layouts[0]) >= PerPage(layouts[1]) && PerPage(layouts[1]) >= PerPage(layouts[2]));
        Assert.True(layouts[0].Pages.Count <= layouts[1].Pages.Count && layouts[1].Pages.Count <= layouts[2].Pages.Count);
        Assert.True(layouts[0].Systems <= layouts[1].Systems, "a smaller size puts more bars on a line");
    }

    public static IEnumerable<object[]> Songs() => new[] { new object[] { "demo" }, new object[] { "full" }, new object[] { "tall" } };

    [AvaloniaTheory]
    [MemberData(nameof(Songs))]
    public void EverySystemLiesWholeOnItsPageInEveryShowModeAndSize(string song)
    {
        var project = song switch { "demo" => DemoSongFactory.Create(), "full" => FullDemoSongFactory.Create(), _ => TallLastSystem() };
        var document = Doc(project);
        var track = NotationTracks(project, 1);
        foreach (var show in new[] { NotationMode.TabAndStaff, NotationMode.TabOnly, NotationMode.StaffOnly })
            foreach (var size in new[] { 60, 100, 160 })
            {
                var part = ScorePdfExport.LayOutPart(document, new AppSettings(), Choice(track, show: show, size: size), 0);
                var probe = part.Probe;
                // The height the pages are split by is the height the systems are drawn at.
                Assert.Equal(probe.SystemBandHeight, part.SystemHeight, 6);
                var strings = Math.Max(1, probe.Track!.StringTunings.Count);
                for (var s = 0; s < part.Systems; s++)
                {
                    var rowTop = part.Header + s * part.SystemHeight;
                    var linesBottom = show == NotationMode.StaffOnly ? probe.StaffTop(s) + 4 * probe.StaffGap : probe.TabTop(s) + (strings - 1) * probe.StringGap;
                    Assert.True(linesBottom <= rowTop + part.SystemHeight, $"{song} {show} {size}%: system {s} reaches below its row");
                    Assert.Contains(part.Pages, page => page.Top <= rowTop + 1e-6 && rowTop + part.SystemHeight <= page.Top + page.Height + 1e-6);
                }
            }
    }

    [AvaloniaFact]
    public void TheLastSystemOnTheLastPageKeepsItsTabStaff()
    {
        var document = Doc(TallLastSystem());
        var part = ScorePdfExport.LayOutPart(document, new AppSettings(), Choice(NotationTracks(document.Project, 1)), 0);
        var last = part.Pages[^1];
        var rgb = ScorePdfExport.PageRgb(ScorePdfExport.PartPages(part, null).Last(), out var width, out var height);
        var probe = part.Probe;
        var s = part.Systems - 1;
        var strings = Math.Max(1, probe.Track!.StringTunings.Count);
        var bottomString = (int)Math.Round((probe.TabTop(s) + (strings - 1) * probe.StringGap - last.Top) * part.PixelsPerDip);
        Assert.True(bottomString < height, "the last TAB string lies inside the last page");
        var inked = 0;
        for (var y = Math.Max(0, bottomString - 2); y <= Math.Min(height - 1, bottomString + 2); y++)
            for (var x = 0; x < width; x++)
                if (rgb[(y * width + x) * 3] < 200) inked++;
        Assert.True(inked > width / 4, "the last system's bottom TAB string is drawn across the page");
    }

    [AvaloniaFact]
    public void ThePaperAndTheFretBackingArePureWhite()
    {
        var plain = SongDocument.BlankProject();
        var noted = SongDocument.BlankProject();
        noted.Tracks[0].Measures[0].Cells[0].Notes.Add(new TabNote { StringIndex = 2, Fret = 8 });
        var settings = new AppSettings();
        settings.Appearance.LightScorePaperColour = "#FAFAF8";   // the user's own paper shade must not reach the page
        var (rgbPlain, rgbNoted, width, height) = (Array.Empty<byte>(), Array.Empty<byte>(), 0, 0);
        foreach (var (project, plainSong) in new[] { (plain, true), (noted, false) })
        {
            var part = ScorePdfExport.LayOutPart(Doc(project), settings, Choice([0], show: NotationMode.TabOnly), 0);
            var rgb = ScorePdfExport.PageRgb(ScorePdfExport.PartPages(part, null).First(), out width, out height);
            if (plainSong) rgbPlain = rgb; else rgbNoted = rgb;
        }
        Assert.Equal(new byte[] { 255, 255, 255 }, rgbNoted[..3]);
        var corner = ((height - 2) * width + width - 2) * 3;
        Assert.Equal(new byte[] { 255, 255, 255 }, rgbNoted[corner..(corner + 3)]);

        // The note's backing: the box where the two pages differ is mostly backing, so its commonest colour is the paper's white.
        int left = width, right = -1, top = height, bottom = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 3;
                if (rgbPlain[i] == rgbNoted[i] && rgbPlain[i + 1] == rgbNoted[i + 1] && rgbPlain[i + 2] == rgbNoted[i + 2]) continue;
                (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
            }
        Assert.True(right >= left, "the note changed the page");
        var colours = new Dictionary<int, int>();
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                var i = (y * width + x) * 3;
                var key = rgbNoted[i] << 16 | rgbNoted[i + 1] << 8 | rgbNoted[i + 2];
                colours[key] = colours.GetValueOrDefault(key) + 1;
            }
        Assert.Equal(0xFFFFFF, colours.MaxBy(pair => pair.Value).Key);
        Assert.DoesNotContain(0xFAFAF8, colours.Keys);
    }

    [AvaloniaFact]
    public async Task TheAttachedSongImportsBackExactlyAndCanBeLeftOut()
    {
        var song = DemoSongFactory.Create();
        var document = Doc(song);
        var tracks = NotationTracks(song, 2);
        var (with, without) = (TempPdf(), TempPdf());
        try
        {
            await ScorePdfExport.WritePartsAsync(document, new AppSettings(), Choice(tracks), with);
            await ScorePdfExport.WritePartsAsync(document, new AppSettings(), Choice(tracks) with { AttachSong = false }, without);
            var imported = TabForge.Services.Import.PdfScoreImport.Read(File.ReadAllBytes(with), with, new TabForge.Services.Import.ImportContext()).Project;
            // The music comes back exactly; what stays on the computer (plug-ins, clips, paths) is not in the PDF (SharedSong).
            Assert.Equal(TabForge.Services.Project.ProjectService.Snapshot(TabForge.Services.Project.SharedSong.Copy(song)), TabForge.Services.Project.ProjectService.Snapshot(imported));
            Assert.Contains("/TabForgeProject", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(with)));
            Assert.Contains("/EmbeddedFiles", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(with)));
            Assert.DoesNotContain("/TabForgeProject", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(without)));
            // Without it the pages are pictures again: the picture reader reads them (PdfRasterImportTests checks what it reads).
            var pictured = TabForge.Services.Import.PdfScoreImport.Read(File.ReadAllBytes(without), without, new TabForge.Services.Import.ImportContext()).Project;
            Assert.NotEmpty(pictured.Tracks);
            Assert.NotEmpty(pictured.Tracks[0].Measures);
        }
        finally { File.Delete(with); File.Delete(without); }
    }

    // The progress line yields to the UI between tracks, so the person can edit while the pages are drawn: the attached song is the one the export began with.
    [AvaloniaFact]
    public async Task AnEditMadeWhileThePagesAreDrawnDoesNotReachTheAttachedSong()
    {
        var song = DemoSongFactory.Create();
        var title = song.Title;
        var path = TempPdf();
        try
        {
            await ScorePdfExport.WritePartsAsync(Doc(song), new AppSettings(), Choice(NotationTracks(song, 2)), path, beforeTrack: i =>
            {
                if (i == 1) song.Title = "Edited meanwhile";
                return Task.CompletedTask;
            });
            var imported = TabForge.Services.Import.PdfScoreImport.Read(File.ReadAllBytes(path), path, new TabForge.Services.Import.ImportContext()).Project;
            Assert.Equal(title, imported.Title);
        }
        finally { File.Delete(path); }
    }
}
