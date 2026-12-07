using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TabForge.Models;
using TabForge.Playback;
using TabForge.Presets;
using TabForge.Services.Export;
using TabForge.Services.Import;
using TabForge.Services.Midi;
using TabForge.Services.Settings;
using TabForge.Services.Tracks;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: "Mix changes follow the track sliders": a mix point (Mix Table volume / pan, MIDI clip CC7 / CC10) is heard as its value × track volume / the
//   track's mix base and offset by the track's pan from its base pan (MixPointLevels), in the compiled timeline (render, export), at import (the base,
//   the level-0 file), in a .gp round trip, and by the "Mix changes" setting (Guitar Pro 5 style: the base follows the slider).
// Does not own: the live send (VolPanLiveProbeTests).
// Tests: MixPointLevelsTests (this file).
public sealed class MixPointLevelsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tf-mixrel-{Guid.NewGuid():N}");

    public MixPointLevelsTests() { Directory.CreateDirectory(_folder); AlphaTabWarmUp.EnsureReady(); }

    public void Dispose() { try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } }

    [Fact]
    public void APointIsHeardAsAShareOfTheTrackVolumeAndMovesWithItsPan()
    {
        var song = Song(4);
        var track = song.Tracks[0];
        track.Measures[2].Cells[0].Mix = new MixChange { Volume = 13, Pan = -2 };   // 13 of 16 (104) and 48
        (track.MixBaseVolume, track.MixBasePan) = (100, 64);
        Assert.Equal((104, 48), Heard(song));   // at the base: as written
        (track.Volume, track.Pan) = (50, 34);
        Assert.Equal((52, 18), Heard(song));    // the slider at half: half the written level; the pan 30 to the left
        var point = Points(song, 7).Single();
        Assert.Equal(104, point.MixRaw);       // the written value rides along for the live send
    }

    [Fact]
    public void ThePanOffsetIsClampedAtTheEnds()
    {
        var song = Song(4);
        var track = song.Tracks[0];
        track.Measures[1].Cells[0].Mix = new MixChange { Pan = 6 };    // 112
        track.Measures[2].Cells[0].Mix = new MixChange { Pan = -6 };   // 16
        (track.MixBaseVolume, track.MixBasePan) = (100, 64);
        track.Pan = 127;   // +63
        Assert.Equal(new[] { 127, 79 }, Points(song, 10).Select(e => e.Data2));
        track.Pan = 0;     // -64
        Assert.Equal(new[] { 48, 0 }, Points(song, 10).Select(e => e.Data2));
    }

    [Fact]
    public void WithoutABaseThePointsPlayAsWrittenWhateverTheSlider()
    {
        var song = Song(4);
        song.Tracks[0].Measures[2].Cells[0].Mix = new MixChange { Volume = 13, Pan = -2 };
        song.Tracks[0].Volume = 40;
        Assert.Equal((104, 48), Heard(song));   // a song from before 0.9.14 sounds as it did
    }

    [Fact]
    public void ImportGivesTheTrackItsLevelAsTheBaseAndALevelZeroTrackItsFirstPoint()
    {
        var song = Song(4);
        song.Tracks.Add(Track("Bass", 1, 4));
        song.Tracks[0].Volume = 90;
        song.Tracks[0].Measures[1].Cells[0].Mix = new MixChange { Volume = 13 };
        song.Tracks[1].Volume = 0;   // a file that mutes the header and does the levels in mix points
        song.Tracks[1].Measures[1].Cells[0].Mix = new MixChange { Volume = 11 };
        song.Tracks[1].Measures[3].Cells[0].Mix = new MixChange { Volume = 6 };
        var path = Path.Combine(_folder, "levels.gp");
        File.WriteAllBytes(path, GuitarProExporter.ToBytes(song, embedProject: false));
        var back = GuitarProImporter.Import(path);
        Assert.Equal(90, back.Tracks[0].Volume);
        Assert.Equal(90, back.Tracks[0].MixBaseVolume);
        Assert.Equal(back.Tracks[0].Pan, back.Tracks[0].MixBasePan);
        Assert.Equal(88, back.Tracks[1].Volume);   // the first point (11 of 16) is the track's level and base, so the song plays as written
        Assert.Equal(88, back.Tracks[1].MixBaseVolume);
        Assert.Equal(new[] { 88, 48 }, Points(back, 7, track: 1).Select(e => e.Data2));
    }

    [Fact]
    public void ImportLeavesATrackWithoutPointsWithoutABase()
    {
        var path = Path.Combine(_folder, "plain.gp");
        File.WriteAllBytes(path, GuitarProExporter.ToBytes(Song(2), embedProject: false));
        var back = GuitarProImporter.Import(path).Tracks[0];
        Assert.Null(back.MixBaseVolume);
        Assert.Null(back.MixBasePan);
    }

    [Fact]
    public void ACleanGpSaveAndReopenSoundsTheSame()
    {
        var song = Song(4);
        var track = song.Tracks[0];
        track.Measures[1].Cells[0].Mix = new MixChange { Volume = 12, Pan = -2 };
        track.Measures[3].Cells[0].Mix = new MixChange { Volume = 8 };
        (track.MixBaseVolume, track.MixBasePan) = (100, 64);
        (track.Volume, track.Pan) = (50, 80);   // heard 48, 64 and 32: whole mix steps, so the file's 0..16 scale holds them exactly
        var path = Path.Combine(_folder, "trip.gp");
        File.WriteAllBytes(path, GuitarProExporter.ToBytes(song, embedProject: false));
        var back = GuitarProImporter.Import(path);
        Assert.Equal(Levels(song), Levels(back));
        Assert.Equal(new[] { 48, 32 }, Points(back, 7).Select(e => e.Data2));
        // An embedded TabForge project keeps the written points and the base exactly.
        File.WriteAllBytes(path, GuitarProExporter.ToBytes(song, embedProject: true));
        var embedded = GuitarProImporter.Import(path).Tracks[0];
        Assert.Equal((100, 64, 12), (embedded.MixBaseVolume, embedded.MixBasePan, embedded.Measures[1].Cells[0].Mix?.Volume));
    }

    [Fact]
    public void FollowingTheSlidersAFaderMoveScalesThePointsOfASongWithoutABase()
    {
        var song = Song(4);
        song.Tracks[0].Measures[2].Cells[0].Mix = new MixChange { Volume = 13 };
        TrackGroupEdits.ResetLevel(song, new[] { 0 }, TrackLevel.Volume, 50);   // the default: the points follow the sliders
        Assert.Equal(100, song.Tracks[0].MixBaseVolume);   // the level before the move is the base
        Assert.Equal(52, Points(song, 7).Single().Data2);
    }

    [Fact]
    public void SetTheLevelGuitarPro5StyleKeepsThePointsAsWritten()
    {
        var song = Song(4);
        var track = song.Tracks[0];
        track.Measures[2].Cells[0].Mix = new MixChange { Volume = 13, Pan = -2 };
        (track.MixBaseVolume, track.MixBasePan) = (100, 64);
        TrackGroupEdits.ResetLevel(song, new[] { 0 }, TrackLevel.Volume, 50, setsLevel: true);
        TrackGroupEdits.ShiftLevel(song, new[] { 0 }, TrackLevel.Pan, -30, setsLevel: true);
        Assert.Equal((50, 34), (track.Volume, track.Pan));
        Assert.Equal((104, 48), Heard(song));   // the mix point sets the level absolutely
        var setup = MidiTimelineBuilder.Build(song, new PlaybackOptions()).ChannelSetup.First(e => e.TrackIndex == 0 && (e.Status & 0xF0) == 0xB0 && e.Data1 == 7);
        Assert.Equal(50, setup.Data2);   // the slider is the level up to the first point
        var withoutBase = Song(4);
        withoutBase.Tracks[0].Measures[2].Cells[0].Mix = new MixChange { Volume = 13 };
        TrackGroupEdits.ResetLevel(withoutBase, new[] { 0 }, TrackLevel.Volume, 50, setsLevel: true);
        Assert.Null(withoutBase.Tracks[0].MixBaseVolume);   // a song from before 0.9.14 stays as written
    }

    [Fact]
    public void TheSettingDefaultsToFollowingTheSlidersAndUnknownValuesFallBackToIt()
    {
        Assert.Equal(MixChangeModes.FollowSliders, new AudioSettings().MixChanges);
        var settings = new AppSettings();
        settings.Audio.MixChanges = "Absolute";
        Assert.Equal(MixChangeModes.FollowSliders, SettingsValidator.Normalize(settings).Audio.MixChanges);
        settings.Audio.MixChanges = "set the level (guitar pro 5)";
        Assert.Equal(MixChangeModes.SetLevel, SettingsValidator.Normalize(settings).Audio.MixChanges);
        Assert.True(MixChangeModes.SetsLevel(MixChangeModes.SetLevel));
        Assert.False(MixChangeModes.SetsLevel(MixChangeModes.FollowSliders));
    }

    [Fact]
    public void MidiImportCc7AndCc10ClipPointsFollowTheTrackSliders()
    {
        var path = Path.Combine(_folder, "cc.mid");
        var lead = Chunk(new[] { Name("Lead"), (0, new byte[] { 0xC0, 29 }), Cc(Div, 7, 100), Cc(Div, 10, 40) }.Concat(Note(0, Div / 2, 52)).Concat(Note(2 * Div, Div / 2, 55)));
        File.WriteAllBytes(path, Smf(Chunk(new[] { (0, new byte[] { 0xFF, 0x51, 3, 0x07, 0xA1, 0x20 }) }), lead));
        var song = GuitarProImporter.Import(path, new ImportContext { MidiMode = MidiImportMode.Midi });
        var track = song.Tracks[0];
        Assert.Equal((track.Volume, track.Pan), (track.MixBaseVolume, track.MixBasePan));   // the clip's CC7 / CC10 points play as written at import
        Assert.Equal(new[] { 100 }, Points(song, 7).Select(e => e.Data2));
        (track.Volume, track.Pan) = (track.Volume / 2, track.Pan - 20);
        Assert.Equal(new[] { 50 }, Points(song, 7).Select(e => e.Data2));
        Assert.Equal(new[] { 20 }, Points(song, 10).Select(e => e.Data2));
        Assert.Equal(new[] { 40 }, Points(song, 10).Select(e => e.MixRaw));
    }

    // The heard volume and pan of the track's only volume / pan mix point.
    private static (int Volume, int Pan) Heard(SongProject song) => (Points(song, 7).Single().Data2, Points(song, 10).Single().Data2);

    // The compiled (render, export and playback) values of every mix point of one controller on the track's own channel.
    private static List<ScoreEvent> Points(SongProject song, int controller, int track = 0)
    {
        var channel = ChannelAllocator.Assign(song)[track];
        return MidiTimelineBuilder.Build(song, new PlaybackOptions()).Events
            .Where(e => !e.IsSetup && e.TrackIndex == track && e.Channel == channel && (e.Status & 0xF0) == 0xB0 && e.Data1 == controller).ToList();
    }

    // The track's level and every mix point as compiled: what a save and reopen must keep.
    private static List<(int Cc, int Value)> Levels(SongProject song)
    {
        var timeline = MidiTimelineBuilder.Build(song, new PlaybackOptions());
        var channel = ChannelAllocator.Assign(song)[0];
        return timeline.ChannelSetup.Concat(timeline.Events.Where(e => !e.IsSetup))
            .Where(e => e.TrackIndex == 0 && e.Channel == channel && (e.Status & 0xF0) == 0xB0 && e.Data1 is 7 or 10)
            .Select(e => (e.Data1, e.Data2)).ToList();
    }

    private static SongProject Song(int bars)
    {
        var song = new SongProject { Title = "T", Tempo = 120, TimeSignatureNumerator = 4, TimeSignatureDenominator = 4 };
        song.Tracks.Add(Track("Lead", 0, bars));
        return song;
    }

    private static TrackModel Track(string name, int channel, int bars)
    {
        var track = new TrackModel
        {
            Name = name, Kind = TrackKind.Guitar, MidiChannel = channel,
            StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 }, Measures = TemplateFactory.Measures(bars),
        };
        foreach (var m in track.Measures)
            m.Cells = Enumerable.Range(0, 4).Select(_ => new TabCell { DurationDenominator = 4, Notes = { new TabNote { StringIndex = 0, Fret = 3, MidiValue = 67 } } }).ToList();
        return track;
    }

    // A minimal Standard MIDI File (format 1, 480 ticks a quarter).
    private const int Div = 480;
    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);
    private static (int, byte[]) Name(string text) { var b = Ascii(text); return (0, new byte[] { 0xFF, 0x03, (byte)b.Length }.Concat(b).ToArray()); }
    private static (int, byte[]) Cc(int tick, int controller, int value) => (tick, new byte[] { 0xB0, (byte)controller, (byte)value });
    private static IEnumerable<(int, byte[])> Note(int tick, int len, int pitch)
    {
        yield return (tick, new byte[] { 0x90, (byte)pitch, 90 });
        yield return (tick + len, new byte[] { 0x80, (byte)pitch, 0 });
    }
    private static byte[] Chunk(IEnumerable<(int Tick, byte[] Bytes)> events)
    {
        var body = new List<byte>(); var last = 0;
        foreach (var (tick, bytes) in events.OrderBy(e => e.Tick)) { Vlq(body, tick - last); last = tick; body.AddRange(bytes); }
        body.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
        return Ascii("MTrk").Concat(new byte[] { 0, 0, (byte)(body.Count >> 8), (byte)body.Count }).Concat(body).ToArray();
    }
    private static void Vlq(List<byte> into, int value)
    {
        var bytes = new Stack<byte>();
        bytes.Push((byte)(value & 0x7F));
        while ((value >>= 7) > 0) bytes.Push((byte)((value & 0x7F) | 0x80));
        into.AddRange(bytes);
    }
    private static byte[] Smf(params byte[][] chunks) =>
        Ascii("MThd").Concat(new byte[] { 0, 0, 0, 6, 0, 1, 0, (byte)chunks.Length, Div >> 8, Div & 0xFF }).Concat(chunks.SelectMany(c => c)).ToArray();
}
