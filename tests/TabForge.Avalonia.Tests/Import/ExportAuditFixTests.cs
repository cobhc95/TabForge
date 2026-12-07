using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TabForge.Autosave;
using TabForge.Models;
using TabForge.Playback;
using TabForge.Presets;
using TabForge.Rendering;
using TabForge.Services.Export;
using TabForge.Services.Import;
using TabForge.Services.Project;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the export audit fixes: duplicate sections (GP-2), annotations on beats without notes (GP-1), MusicXML ties (MX-1), legacy bends,
//   lyrics and channels (LG-2, LG-4, LG-5), the .gp and legacy loss lists (GP-3, GP-4), range render (AU-1), MIDI track choice and names (MD-1, MD-2),
//   ASCII string labels (AS-2) and saved startup tracks (NT-1).
// Does not own: the exporters themselves, TuxGuitar (TuxGuitarExportFixTests) or the save commands (MainWindowLegacyCopyTests).
// Tests: ExportAuditFixTests (this file).
public sealed class ExportAuditFixTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tf-eaf-{Guid.NewGuid():N}");

    public ExportAuditFixTests() { Directory.CreateDirectory(_folder); AlphaTabWarmUp.EnsureReady(); }

    public void Dispose() { try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } }

    private static SongProject Song(int bars = 2, string name = "Lead")
    {
        var song = new SongProject { Title = "T", Tempo = 120 };
        song.Tracks.Add(Track(name, bars));
        return song;
    }

    private static TrackModel Track(string name, int bars, int channel = 0) => new()
    {
        Name = name, Kind = TrackKind.Guitar, MidiChannel = channel,
        StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 }, Measures = TemplateFactory.Measures(bars),
    };

    private static TabNote Put(TrackModel t, int bar, int cell, int s, int fret, int denom = 4)
    {
        var c = t.Measures[bar].Cells[cell];
        c.DurationDenominator = denom;
        var n = new TabNote { StringIndex = s, Fret = fret, MidiValue = t.PitchOf(s, fret) };
        c.Notes.Add(n);
        return n;
    }

    private string Write(string name, byte[] bytes) { var path = Path.Combine(_folder, name); File.WriteAllBytes(path, bytes); return path; }

    private static IEnumerable<TabCell> Sounding(MeasureModel m) => m.Cells.Where(c => c.Notes.Count > 0);

    [Fact]
    public void GP2_TwoSectionsOnOneBarExportAndAMidiFileKeepsOnePerBar()
    {
        var song = Song();
        Put(song.Tracks[0], 0, 0, 0, 3);
        song.Markers.Add(new MarkerModel { MeasureIndex = 0, Title = "Intro" });
        song.Markers.Add(new MarkerModel { MeasureIndex = 0, Title = "Verse" });
        GuitarProExporter.Save(song, Path.Combine(_folder, "dup.gp"), embedProject: false);   // threw on the duplicate bar

        var mid = Path.Combine(_folder, "dup.mid");
        MidiExportService.Export(song, mid);
        var back = GuitarProImporter.Import(mid);
        Assert.Equal("Intro", back.Markers.Single(m => m.MeasureIndex == 0).Title);
    }

    /// <summary>A quarter note, then a beat at cell 8 with a chord name, a text and a lyric but no notes.</summary>
    private static SongProject AnnotatedRest()
    {
        var song = Song();
        Put(song.Tracks[0], 0, 0, 0, 3);
        var c = song.Tracks[0].Measures[0].Cells[8];
        c.DurationDenominator = 4; c.ChordName = "Am"; c.Text = "hello"; c.Lyrics = "la";
        Put(song.Tracks[0], 1, 0, 0, 5);
        return song;
    }

    [Fact]
    public void GP1_AnAnnotationWithoutNotesIsWrittenAsARestInGpLegacyAndMusicXml()
    {
        var gp = Path.Combine(_folder, "a.gp");
        GuitarProExporter.Save(AnnotatedRest(), gp, embedProject: false);
        var bar = GuitarProImporter.Import(gp).Tracks[0].Measures[0].Cells;
        Assert.Contains(bar, c => c.ChordName == "Am" && c.Notes.Count == 0);
        Assert.Contains(bar, c => c.Text == "hello");
        Assert.Contains(bar, c => c.Lyrics.Contains("la", StringComparison.Ordinal));

        var legacy = LegacyGpExport.Build(AnnotatedRest(), LegacyGpFormat.Gp5);
        var gp5 = GuitarProImporter.Import(Write("a.gp5", legacy.Bytes)).Tracks[0].Measures[0].Cells;
        Assert.Contains(gp5, c => c.ChordName == "Am");
        Assert.Contains(gp5, c => c.Text == "hello");
        Assert.Contains(legacy.Report.Losses, l => l.Feature == "Lyrics on rests");   // the format puts lyrics on notes only

        var xml = Path.Combine(_folder, "a.musicxml");
        MusicXmlExportService.Export(AnnotatedRest(), xml);
        var text = File.ReadAllText(xml);
        Assert.Contains("<harmony", text);
        Assert.Contains("hello", text);
        Assert.Contains("<text>la</text>", text);
    }

    [Fact]
    public void GP1_AnAnnotationInsideAHeldNoteIsReported()
    {
        var song = AnnotatedRest();
        song.Tracks[0].Measures[0].Cells[0].DurationDenominator = 1;   // the whole note covers cell 8
        Assert.Contains(GpExportPreflight.Analyze(song).Losses, l => l.Feature == "Chord name, text or lyric inside a held note");
    }

    [Fact]
    public void MX1_AnEditorTieGetsItsTieStart()
    {
        var song = Song();
        Put(song.Tracks[0], 0, 12, 1, 5);
        Put(song.Tracks[0], 1, 0, 1, 5).Tied = true;
        var xml = Path.Combine(_folder, "tie.musicxml");
        MusicXmlExportService.Export(song, xml);
        var text = File.ReadAllText(xml);
        Assert.Contains("<tie type=\"start\"", text);
        Assert.Contains("<tied type=\"start\"", text);
    }

    [Fact]
    public void LG2_BendOffsetsKeepTheZeroToSixtyScale()
    {
        var song = Song();
        var note = Put(song.Tracks[0], 0, 0, 2, 7);
        note.Techniques.Add(TechniqueNames.Bend);
        note.BendPoints.AddRange(new[] { new BendPointModel { Offset = 0, Value = 0 }, new BendPointModel { Offset = 30, Value = 4 }, new BendPointModel { Offset = 60, Value = 4 } });
        var score = AlphaTab.Importer.ScoreLoader.LoadScoreFromBytes(LegacyGpExport.Build(song, LegacyGpFormat.Gp5).Bytes, null);
        var bent = score.Tracks[0].Staves[0].Bars[0].Voices[0].Beats[0].Notes[0];
        var offsets = bent.BendPoints!.Select(p => p.Offset).ToList();
        Assert.Equal(0, offsets[0]);
        Assert.Equal(60, offsets[^1]);   // the note's end: 12 on the old 0..12 scale
        Assert.All(offsets, o => Assert.InRange(o, 0, 60));
    }

    [Fact]
    public void LG4_ALyricKeepsItsBeatInGp5AndGp3ReportsLyrics()
    {
        var song = Song();
        for (var i = 0; i < 4; i++) Put(song.Tracks[0], 0, i * 4, 0, i);
        song.Tracks[0].Measures[0].Cells[0].Lyrics = "la";
        song.Tracks[0].Measures[0].Cells[8].Lyrics = "da";
        var gp5 = GuitarProImporter.Import(Write("l.gp5", LegacyGpExport.Build(song, LegacyGpFormat.Gp5).Bytes));
        var sung = Sounding(gp5.Tracks[0].Measures[0]).Select(c => c.Lyrics.Trim()).ToList();
        Assert.Equal(new[] { "la", "", "da", "" }, sung);
        Assert.Contains(LegacyGpExport.Build(song, LegacyGpFormat.Gp3).Report.Losses, l => l.Feature == "Lyrics");
    }

    [Fact]
    public void LG5_NoTracksEffectChannelIsAnotherTracksPrimary()
    {
        var song = new SongProject { Title = "Channels", Tempo = 120 };
        song.Tracks.Add(new TrackModel { Name = "Drums", Kind = TrackKind.Drums, MidiChannel = 9, Measures = TemplateFactory.Measures(1) });
        for (var i = 0; i < 4; i++) song.Tracks.Add(Track($"Gtr {i + 1}", 1, i));
        var score = AlphaTab.Importer.ScoreLoader.LoadScoreFromBytes(LegacyGpExport.Build(song, LegacyGpFormat.Gp5).Bytes, null);
        var channels = score.Tracks.Select(t => (Primary: t.PlaybackInfo.PrimaryChannel, Effect: t.PlaybackInfo.SecondaryChannel)).ToList();
        for (var t = 0; t < channels.Count; t++)
            for (var u = 0; u < channels.Count; u++)
                if (t != u && channels[t].Effect != channels[t].Primary) Assert.NotEqual(channels[u].Primary, channels[t].Effect);
    }

    [Fact]
    public void GP3_GP4_TheGpLossListLeavesOutVolumeAndPanAndNamesWhatIsNotWritten()
    {
        var song = Song();
        var track = song.Tracks[0];
        Put(track, 0, 0, 0, 3);
        track.Measures[0].Cells[0].Mix = new MixChange { Volume = 10, Pan = 4 };
        Assert.DoesNotContain(GpExportPreflight.Analyze(song).Losses, l => l.Feature.Contains("volume", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(LegacyGpExport.Build(song, LegacyGpFormat.Gp5).Report.Losses, l => l.Feature == "Volume, pan and sound changes on a beat");

        track.PartialCapos = new List<PartialCapo> { new() { Fret = 2, StringMask = 0b111 } };
        track.MidiBankMsb = 1;
        track.Measures[1].FreeTime = true;
        track.Measures[0].Cells[0].SoundDurationPercent = 50;
        song.Lyrics = "the whole song";
        var features = GpExportPreflight.Analyze(song).Losses.Select(l => l.Feature).ToList();
        foreach (var expected in new[] { "Partial capo", "Bank select", "Free-time bar", "Sound length of a beat (shorter or longer than written)", "Song lyrics (the lyrics sheet)" })
            Assert.Contains(expected, features);
    }

    [Fact]
    public void AU1_ANoteSoundingAcrossTheRangeStartIsStartedThere()
    {
        var tl = new ScoreTimeline();
        ScoreEvent Midi(double ms, int status, int pitch, int velocity) => new() { TimeMs = ms, Status = status, Data1 = pitch, Data2 = velocity, TrackIndex = 0 };
        tl.Events.AddRange(new[] { Midi(0, 0x90, 60, 100), Midi(2000, 0x80, 60, 0), Midi(0, 0x90, 64, 100), Midi(500, 0x80, 64, 0), Midi(1500, 0x90, 67, 90), Midi(1800, 0x80, 67, 0) });
        var events = RenderSpecBuilder.Events(tl, new[] { 3 }, 1000, 1000, 3000);
        var ons = events.Where(e => (e.Status & 0xF0) == 0x90 && e.Data2 > 0).Select(e => (e.Frame, (int)e.Data1)).ToList();
        Assert.Equal(new[] { (1000L, 60), (1500L, 67) }, ons);   // the held note restarts at the start; the one that ended before it does not
        Assert.Contains(events, e => (e.Status & 0xF0) == 0x80 && e.Data1 == 60 && e.Frame == 2000);
        Assert.All(events, e => Assert.Equal(3, e.Slot));
    }

    [Fact]
    public void MD1_TheTickedTrackIsChosenByIndexNotByName()
    {
        var song = Song(2, "Gtr");
        song.Tracks.Add(Track("Gtr", 2, 1));
        var (_, slice) = MidiExportRange.Resolve(song, new MidiExportSettings { TrackNames = new List<string> { "Gtr" } }, null, null, new[] { 1 });
        Assert.Equal(new[] { 1 }, slice.Tracks.ToArray());
    }

    [Fact]
    public void MD2_TrackAndConductorNamesAreUtf8()
    {
        var song = Song(1, "Gitarre Ä ♪");
        song.Title = "Süß";
        Put(song.Tracks[0], 0, 0, 0, 3);
        var path = Path.Combine(_folder, "names.mid");
        MidiExportService.Export(song, path);
        var bytes = File.ReadAllBytes(path);
        Assert.True(Contains(bytes, Encoding.UTF8.GetBytes("Gitarre Ä ♪")));
        Assert.True(Contains(bytes, Encoding.UTF8.GetBytes("TabForge Süß")));
        Assert.Contains(GuitarProImporter.Import(path).Tracks, t => t.Name == "Gitarre Ä ♪");
    }

    private static bool Contains(byte[] haystack, byte[] needle) =>
        Enumerable.Range(0, haystack.Length - needle.Length + 1).Any(i => haystack.AsSpan(i, needle.Length).SequenceEqual(needle));

    [Fact]
    public void AS2_StringLabelsComeFromTheTuning()
    {
        Assert.Equal(new[] { "e||", "B||", "G||", "D||", "A||", "E||" }, AsciiExportService.StringLabels(new[] { 64, 59, 55, 50, 45, 40 }, 6));
        Assert.Equal(new[] { "E||", "B||", "G||", "D||", "A||", "D||" }, AsciiExportService.StringLabels(new[] { 64, 59, 55, 50, 45, 38 }, 6));
        Assert.Equal(new[] { "G||", "D||", "A||", "E||" }, AsciiExportService.StringLabels(new[] { 43, 38, 33, 28 }, 4));
        Assert.Equal(new[] { "E ||", "C#||" }, AsciiExportService.StringLabels(new[] { 64, 61 }, 2));
        Assert.Equal(new[] { "d#||", "A#||", "F#||", "C#||", "G#||", "D#||" }, AsciiExportService.StringLabels(new[] { 63, 58, 54, 49, 44, 39 }, 6));

        var song = Song(1);
        song.Tracks[0].StringTunings = new List<int> { 64, 59, 55, 50, 45, 38 };
        var path = Path.Combine(_folder, "dropd.txt");
        AsciiExportService.Export(song, path);
        Assert.Contains(File.ReadAllLines(path), l => l.StartsWith("G||", StringComparison.Ordinal));
    }

    [Fact]
    public void NT1_AStartupTrackWithNotesIsSavedAndAnUntouchedOneIsNot()
    {
        var song = Song(1);
        var played = Track("Played", 1, 1); played.StartupTemplateId = "a"; Put(played, 0, 0, 0, 3);
        var untouched = Track("Untouched", 1, 2); untouched.StartupTemplateId = "b";
        song.Tracks.Add(played); song.Tracks.Add(untouched);

        var path = Path.Combine(_folder, "startup.tforge");
        ProjectService.Save(path, song);
        Assert.Equal(new[] { "Lead", "Played" }, ProjectService.Load(path).Tracks.Select(t => t.Name).ToArray());

        var copy = Path.Combine(_folder, "recovery.tforge");
        RecoveryCopyWriter.Write(song, copy);
        Assert.Equal(new[] { "Lead", "Played" }, ProjectService.Load(copy).Tracks.Select(t => t.Name).ToArray());
    }
}
