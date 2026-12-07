using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Headless.XUnit;
using TabForge.Audio.Contracts.Platform;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Plugins;
using TabForge.Presenters;
using TabForge.Services.Import;
using TabForge.Services.Project;
using Xunit;
using static TabForge.Avalonia.Tests.HostilePdf;

namespace TabForge.Avalonia.Tests;

// Owns: the security review's worker and song findings: the notice frames a worker may send (16 kept), its log frames (64 written by the app), the Unix worker's own limits and the
//   Windows job's lock-down, the song a PDF carries (only the music, both when TabForge attaches it and when an import opens one), and the
//   open song refusing tracks it cannot hold.
// Does not own: PDF structure, fonts and decoders (PdfHostileStructureTests, PdfHostileFontTests).
// Tests: ImportSecurityReviewTests (this file).
public sealed class ImportSecurityReviewTests
{
    private const string Secret = @"C:\Users\someone\secret";

    private static TrackModel Track(string name)
    {
        var track = new TrackModel
        {
            Name = name, Kind = TrackKind.Guitar, MidiProgram = 29,
            StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 },
            Measures = Enumerable.Range(1, 2).Select(i => new MeasureModel { Number = i }).ToList(),
        };
        track.Measures[0].Cells[0].Notes.Add(new TabNote { StringIndex = 0, Fret = 3, MidiValue = 67 });
        return track;
    }

    /// <summary>A song carrying everything that must not travel: a plug-in and its file, an audio clip's file and the file it came from.</summary>
    private static SongProject PrivateSong()
    {
        var song = new SongProject { Title = "Private", ImportedFrom = Secret + @"\song.gp", Tracks = new List<TrackModel> { Track("Lead") } };
        song.Tracks[0].Rig.Plugins.Add(new PluginSlot { Name = "Amp", Path = Secret + @"\amp.vst3", Format = "VST3" });
        song.Tracks[0].AudioClips.Add(new AudioClip { File = Secret + @"\take.wav", SourceLengthSec = 1, FileLengthSec = 1 });
        return song;
    }

    private static void AssertOnlyMusic(SongProject song)
    {
        Assert.Null(song.ImportedFrom);
        Assert.All(song.Tracks, t => Assert.Empty(t.Rig.Plugins));
        Assert.All(song.Tracks, t => Assert.Empty(t.AudioClips));
        using var json = new StreamReader(new System.IO.Compression.GZipStream(new MemoryStream(ProjectService.PersistBytes(song)), System.IO.Compression.CompressionMode.Decompress));
        Assert.DoesNotContain("secret", json.ReadToEnd(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, song.Tracks[0].Measures[0].Cells[0].Notes[0].Fret);
    }

    [Fact]
    public void AtMostSixteenNoticesAreKept()
    {
        var pipe = new MemoryStream();
        void Frame(byte kind, byte[] payload)
        {
            pipe.WriteByte(kind);
            pipe.Write(BitConverter.GetBytes(payload.Length));
            pipe.Write(payload);
        }
        for (var i = 0; i < 20; i++) Frame(5, Latin1($"notice {i}"));
        Frame(3, Array.Empty<byte>());
        pipe.Position = 0;
        var notices = new List<string>();
        Assert.Equal(3, ImportWorker.ReadNotices(pipe, notices, out var length));
        Assert.Equal(0, length);
        Assert.Equal(ImportWorker.MaxNotices, notices.Count);
        Assert.Equal("notice 15", notices[^1]);
    }

    [Fact]
    public void TheWorkersLogFramesAreWrittenByTheAppAndBounded()
    {
        var pipe = new MemoryStream();
        void Frame(byte kind, string text)
        {
            var payload = System.Text.Encoding.UTF8.GetBytes(text);
            pipe.WriteByte(kind);
            pipe.Write(BitConverter.GetBytes(payload.Length));
            pipe.Write(payload);
        }
        Frame(6, "Eimport\tdamage notice: x");
        Frame(6, "Tnosuch\timport worker: a line");
        Frame(6, "no area");
        Frame(5, "a notice");
        for (var i = 0; i < 80; i++) Frame(6, $"Eimport\tline {i}");
        Frame(3, "");
        pipe.Position = 0;
        var notices = new List<string>();
        var lines = new List<(string Area, string Line, bool Error)>();
        Assert.Equal(3, ImportWorker.ReadNotices(pipe, notices, out _, (area, line, error) => lines.Add((area, line, error))));
        Assert.Equal(new[] { "a notice" }, notices);
        Assert.Equal(("import", "import worker: damage notice: x", true), lines[0]);
        Assert.Equal(("import", "import worker: a line", false), lines[1]);   // an unknown area is the import's; the prefix is not doubled
        Assert.Equal(ImportWorker.MaxLogLines - 1, lines.Count);              // the malformed frame counts, is not written
    }

    [Fact]
    public void TheUnixWorkerLimitsItsOwnDataAndCpuTime()
    {
        Assert.Equal((3UL << 30, 120UL), UnixSelfLimits.Values(2L << 30, TimeSpan.FromSeconds(120)));
        Assert.Equal((1UL << 30, 1UL), UnixSelfLimits.Values(0, TimeSpan.FromMilliseconds(10)));   // at least a second
        if (OperatingSystem.IsWindows()) Assert.False(UnixSelfLimits.Apply(2L << 30, TimeSpan.FromSeconds(120)));
    }

    [Fact]
    public void TheWindowsWorkerJobIsLockedDown()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var job = new ChildProcessJob(256L << 20, TimeSpan.FromSeconds(30), lockDown: true);
        Assert.True(job.IsActive);
    }

    [Fact]
    public void TheSharedCopyCarriesOnlyTheMusicAndLeavesTheSongAlone()
    {
        var song = PrivateSong();
        AssertOnlyMusic(SharedSong.Copy(song));
        Assert.Single(song.Tracks[0].Rig.Plugins);
        Assert.Single(song.Tracks[0].AudioClips);
        Assert.NotNull(song.ImportedFrom);
    }

    [Fact]
    public void AnAttachedSongIsOpenedWithOnlyItsMusic()
    {
        var objects = Page("", Latin1(""));
        objects[0] = Latin1("<< /Type /Catalog /Pages 2 0 R /TabForgeProject 5 0 R >>");
        objects.Add(Stream("", ProjectService.PersistBytes(PrivateSong())));
        var result = PdfScoreImport.Read(Scanned(objects), "attached.pdf", new ImportContext());
        AssertOnlyMusic(result.Project);
    }

    private static PdfImportPlan Plan(SongProject song, params TrackModel[] tracks)
    {
        var source = new PdfImportSource(@"C:\pdfs\in.pdf", new SongProject { Title = "in", Tracks = tracks.ToList() }, null, null);
        var picks = tracks.Select((t, i) => new PdfImportPick(source, t, t.Name, new PdfImportInstrument("Guitar", 29, false, false),
            new PdfImportLanding(true, song.Tracks.Count + i))).ToList();
        return new PdfImportPlan(true, picks, new[] { source });
    }

    [AvaloniaFact]
    public void TheOpenSongRefusesMoreTracksThanItCanHold()
    {
        var open = new SongProject { Title = "Open", Tracks = Enumerable.Range(0, 250).Select(i => Track($"T{i}")).ToList() };
        var document = new SongDocument(() => null) { Project = open };
        var plan = Plan(open, Enumerable.Range(0, 10).Select(i => Track($"New {i}")).ToArray());
        var ex = Assert.Throws<InvalidDataException>(() => PdfImportMerge.IntoSong(document, plan, new List<string>()));
        Assert.Equal("The song would have 260 tracks, and a song holds at most 256. Choose fewer tracks.", ex.Message);
        Assert.Equal(250, document.Project.Tracks.Count);
        Assert.False(document.Undo.CanUndo);
    }

    [AvaloniaFact]
    public void ATrackWhoseIdTheSongHasGetsANewOne()
    {
        var open = new SongProject { Title = "Open", Tracks = new List<TrackModel> { Track("Lead") } };
        var document = new SongDocument(() => null) { Project = open };
        var again = Track("Lead again");
        again.Id = open.Tracks[0].Id;   // a TabForge PDF of this very song keeps its tracks' ids
        Assert.True(PdfImportMerge.IntoSong(document, Plan(open, again), new List<string>()));
        Assert.Equal(2, document.Project.Tracks.Select(t => t.Id).Distinct().Count());
    }
}
