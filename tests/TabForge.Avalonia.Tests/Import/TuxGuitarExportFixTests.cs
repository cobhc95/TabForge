using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using TabForge.Features.TuxGuitar;
using TabForge.Models;
using TabForge.Presets;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the TuxGuitar writer fixes of the export audit: rests for gaps and whole-bar starts (TG-2), the editor's technique tags and the loss list (TG-3).
// Does not own: the reader (TuxGuitarTests) or the save commands (MainWindowLegacyCopyTests).
// Tests: TuxGuitarExportFixTests (this file).
public sealed class TuxGuitarExportFixTests : IDisposable
{
    private const long TickPerQuarter = 2882880;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tf-tgfix-{Guid.NewGuid():N}");

    public TuxGuitarExportFixTests() => Directory.CreateDirectory(_folder);

    public void Dispose() { try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } }

    private static SongProject Song(int bars)
    {
        var song = new SongProject { Title = "T", Tempo = 120 };
        song.Tracks.Add(new TrackModel
        {
            Name = "Lead", Kind = TrackKind.Guitar, StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 }, Measures = TemplateFactory.Measures(bars),
        });
        return song;
    }

    private static TabNote Put(TrackModel t, int bar, int cell, int s, int fret, int denom = 4)
    {
        var c = t.Measures[bar].Cells[cell];
        c.DurationDenominator = denom;
        var n = new TabNote { StringIndex = s, Fret = fret, MidiValue = t.PitchOf(s, fret) };
        c.Notes.Add(n);
        return n;
    }

    private SongProject RoundTrip(SongProject song)
    {
        var path = Path.Combine(_folder, "s.tg");
        File.WriteAllBytes(path, TuxGuitarExporter.ToBytes(song));
        return TuxGuitarImporter.Import(path);
    }

    private static XDocument Content(byte[] tg)
    {
        using var zip = new ZipArchive(new MemoryStream(tg));
        using var stream = zip.GetEntry("content.xml")!.Open();
        return XDocument.Load(stream);
    }

    [Fact]
    public void TG2_AGapIsWrittenAsRestsAndEveryBarStartsAWholeBarLater()
    {
        var song = Song(3);
        Put(song.Tracks[0], 0, 12, 0, 5);   // three beats of nothing first
        Put(song.Tracks[0], 2, 4, 1, 7);    // bar 2 is empty
        var back = RoundTrip(song).Tracks[0];
        Assert.Equal(5, back.Measures[0].Cells[12].Notes.Single().Fret);
        Assert.DoesNotContain(back.Measures[0].Cells.Take(12), c => c.Notes.Count > 0);
        Assert.Equal(7, back.Measures[2].Cells[4].Notes.Single().Fret);

        var measures = Content(TuxGuitarExporter.ToBytes(song)).Descendants("TGTrack").Single().Elements("TGMeasure").ToList();
        long StartOf(XElement measure) => long.Parse(measure.Elements("TGBeat").First().Element("preciseStart")!.Value);
        Assert.Equal(TickPerQuarter, StartOf(measures[0]));
        Assert.Equal(TickPerQuarter + 2 * 4 * TickPerQuarter, StartOf(measures[2]));
    }

    [Fact]
    public void TG3_TheEditorsTechniqueTagsAreWrittenAndTheRestIsReported()
    {
        var song = Song(1);
        var t = song.Tracks[0];
        Put(t, 0, 0, 0, 5).Techniques.UnionWith(new[] { TechniqueNames.PalmMute, TechniqueNames.LetRing });
        Put(t, 0, 4, 1, 5).Techniques.Add(TechniqueNames.WideVibrato);
        Put(t, 0, 8, 2, 5).Techniques.Add(TechniqueNames.LegatoSlide);
        Put(t, 0, 12, 3, 7).Techniques.Add("Golpe");
        t.Measures[0].Cells[0].ChordName = "E5";
        t.Measures[0].Cells[4].Lyrics = "la";
        var back = RoundTrip(song).Tracks[0].Measures[0].Cells;
        Assert.True(TechniqueNames.HasPalmMute(back[0].Notes.Single().Techniques));
        Assert.Contains(TechniqueNames.LetRing, back[0].Notes.Single().Techniques);
        Assert.Contains(back[4].Notes.Single().Techniques, x => x.Contains("Vibrato", StringComparison.Ordinal));
        Assert.Contains(back[8].Notes.Single().Techniques, x => x.Contains("Slide", StringComparison.Ordinal));

        var features = TabForge.Documents.TuxGuitarLosses.Report(song).Losses.Select(l => l.Feature).ToList();
        Assert.Contains("Playing technique Golpe", features);
        Assert.Contains("Chord names", features);
        Assert.Contains("Lyrics", features);
        Assert.DoesNotContain(features, f => f.Contains(TechniqueNames.WideVibrato, StringComparison.Ordinal) || f.Contains(TechniqueNames.LegatoSlide, StringComparison.Ordinal));
    }
}
