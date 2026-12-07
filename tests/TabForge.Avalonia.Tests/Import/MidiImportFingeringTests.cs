using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TabForge.Models;
using TabForge.Services.Import;
using TabForge.Services.Midi;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the fingering and tuning options of a MIDI tab import: defaults as before, the fingering engine on guitar and bass, the detected tuning.
// Does not own: the MIDI reader and quantising (MidiImportTests) and the engine itself (Fingering tests).
// Tests: MidiImportFingeringTests (this file).
public sealed class MidiImportFingeringTests : IDisposable
{
    private const int Div = 480;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"tf-midf-{Guid.NewGuid():N}");

    public MidiImportFingeringTests() => Directory.CreateDirectory(_folder);

    public void Dispose() { try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } }

    private static byte[] Chunk(IEnumerable<(int Tick, byte[] Bytes)> events)
    {
        var body = new List<byte>();
        var last = 0;
        foreach (var (tick, bytes) in events.OrderBy(e => e.Tick))
        {
            var delta = tick - last; last = tick;
            var vlq = new List<byte> { (byte)(delta & 0x7F) };
            for (delta >>= 7; delta > 0; delta >>= 7) vlq.Insert(0, (byte)(0x80 | (delta & 0x7F)));
            body.AddRange(vlq);
            body.AddRange(bytes);
        }
        body.AddRange(new byte[] { 0, 0xFF, 0x2F, 0 });
        var size = new[] { (byte)(body.Count >> 24), (byte)(body.Count >> 16), (byte)(body.Count >> 8), (byte)body.Count };
        return Encoding.ASCII.GetBytes("MTrk").Concat(size).Concat(body).ToArray();
    }

    private static byte[] File1(params byte[][] chunks) =>
        Encoding.ASCII.GetBytes("MThd").Concat(new byte[] { 0, 0, 0, 6, 0, 1, 0, (byte)chunks.Length, Div >> 8, Div & 0xFF }).Concat(chunks.SelectMany(c => c)).ToArray();

    private static IEnumerable<(int, byte[])> Note(int tick, int length, int pitch, int ch = 0)
    {
        yield return (tick, new byte[] { (byte)(0x90 | ch), (byte)pitch, 90 });
        yield return (tick + length, new byte[] { (byte)(0x80 | ch), (byte)pitch, 0 });
    }

    /// <summary>A track on channel <paramref name="ch"/> with a program change (29: overdriven guitar, 33: bass) and the given notes.</summary>
    private static byte[] Track(int program, IEnumerable<(int, byte[])> notes, int ch = 0) =>
        Chunk(new[] { (0, new byte[] { (byte)(0xC0 | ch), (byte)program }) }.Concat(notes));

    /// <summary>Notes in a row, <paramref name="step"/> ticks apart, each as long as the step.</summary>
    private static IEnumerable<(int, byte[])> Line(int step, params int[] pitches) => pitches.SelectMany((p, i) => Note(i * step, step, p));

    private (SongProject Song, ImportContext Context) Load(byte[] file, MidiFingering fingering = MidiFingering.LowestFret,
        MidiTuning tuning = MidiTuning.Standard, ImportContext? context = null)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.mid");
        File.WriteAllBytes(path, file);
        context ??= new ImportContext();
        context.MidiFingering = fingering;
        context.MidiTuning = tuning;
        return (GuitarProImporter.Import(path, context), context);
    }

    private static List<TabNote> Notes(TrackModel track) =>
        track.Measures.SelectMany(m => m.Cells.Concat(m.Voice2Cells)).SelectMany(c => c.Notes).ToList();

    // A minor pentatonic box at the 12th fret, up and down.
    private static readonly int[] Lick = [64, 67, 69, 72, 74, 76, 79, 76, 74, 72, 69, 67, 64, 62, 64, 67];

    [Fact]
    public void DefaultsPutEveryNoteOnItsLowestFret()
    {
        var (song, context) = Load(File1(Track(29, Line(Div / 2, Lick))));
        var track = Assert.Single(song.Tracks);
        Assert.Equal(new[] { 64, 59, 55, 50, 45, 40 }, track.StringTunings);
        var notes = Notes(track);
        Assert.Equal(Lick, notes.Select(n => n.MidiValue));
        Assert.All(notes, n => Assert.Equal(track.StringTunings.Where(o => o <= n.MidiValue).Min(o => n.MidiValue - o), n.Fret));
        Assert.Null(context.DamageNotice);
        Assert.DoesNotContain("tuning", context.MidiNotice);
    }

    [Fact]
    public void EngineKeepsATwelfthFretLickInPosition()
    {
        var file = File1(Track(29, Line(Div / 2, Lick)));
        Assert.Contains(Notes(Load(file).Song.Tracks[0]), n => n.Fret < 10);

        var notes = Notes(Load(file, MidiFingering.Engine).Song.Tracks[0]);
        Assert.Equal(Lick, notes.Select(n => n.MidiValue));
        Assert.All(notes, n => Assert.InRange(n.Fret, 10, 17));
    }

    [Fact]
    public void EngineGivesChordNotesDistinctStrings()
    {
        int[][] chords = [[40, 47, 52, 56, 59, 64], [48, 52, 55, 59, 64], [45, 52, 57, 61, 64], [50, 57, 62, 66]];
        var events = chords.SelectMany((c, i) => c.SelectMany(p => Note(i * Div * 2, Div * 2, p)));
        var track = Load(File1(Track(25, events)), MidiFingering.Engine).Song.Tracks[0];
        var cells = track.Measures.SelectMany(m => m.Cells).Where(c => c.Notes.Count > 0 && !c.Notes[0].Tied).ToList();
        Assert.Equal(chords.Length, cells.Count);
        for (var i = 0; i < chords.Length; i++)
        {
            Assert.Equal(chords[i].OrderBy(p => p), cells[i].Notes.Select(n => n.MidiValue).OrderBy(p => p));
            Assert.Equal(cells[i].Notes.Count, cells[i].Notes.Select(n => n.StringIndex).Distinct().Count());
        }
    }

    [Fact]
    public void EngineKeepsTiedNotesOnTheirString()
    {
        // The last lick note rings over two bar lines; a second line in voice 2 plays across it.
        var lead = Lick.SelectMany((p, i) => Note(i * Div / 2, i == Lick.Length - 1 ? Div * 9 : Div / 2, p));
        var under = Enumerable.Range(0, 6).SelectMany(i => Note(8 * Div + i * Div * 2, Div * 2, i % 2 == 0 ? 45 : 52));
        var track = Load(File1(Track(29, lead.Concat(under))), MidiFingering.Engine).Song.Tracks[0];
        var tied = 0;
        foreach (var lane in new Func<MeasureModel, List<TabCell>>[] { m => m.Cells, m => m.Voice2Cells })
        {
            TabNote[] before = [];
            foreach (var cell in track.Measures.SelectMany(lane).Where(c => c.Notes.Count > 0))
            {
                foreach (var note in cell.Notes.Where(n => n.Tied))
                {
                    var origin = Assert.Single(before, b => b.MidiValue == note.MidiValue);
                    Assert.Equal((origin.StringIndex, origin.Fret), (note.StringIndex, note.Fret));
                    tied++;
                }
                before = cell.Notes.ToArray();
            }
        }
        Assert.True(tied >= 2, $"{tied} tied notes");
    }

    [Fact]
    public void DetectPicksDropDForALowDRiffAndLosesNoNotes()
    {
        int[][] riff = [[38, 45, 50], [38, 45, 50], [41, 48, 53], [43, 50, 55], [38, 45, 50], [38], [38], [40, 47, 52]];
        var events = riff.SelectMany((c, i) => c.SelectMany(p => Note(i * Div / 2, Div / 2, p)));
        var file = File1(Track(29, events));
        Assert.NotNull(Load(file).Context.DamageNotice);   // standard tuning cannot play D2

        var (song, context) = Load(file, MidiFingering.Engine, MidiTuning.Detect);
        var track = song.Tracks[0];
        Assert.Equal(new[] { 64, 59, 55, 50, 45, 38 }, track.StringTunings);
        Assert.Null(context.DamageNotice);
        Assert.Equal(riff.Sum(c => c.Length), Notes(track).Count);
        Assert.Contains("Detected tuning: drop D (", context.MidiNotice);
    }

    [Fact]
    public void DetectKeepsAStandardFileStandard()
    {
        int[][] riff = [[40, 47, 52], [43, 50, 55], [45, 52, 57], [40, 47, 52], [64], [67], [69], [71]];
        var events = riff.SelectMany((c, i) => c.SelectMany(p => Note(i * Div / 2, Div / 2, p)));
        var (song, context) = Load(File1(Track(29, events), Track(33, Line(Div, 40, 43, 45, 47, 28, 31, 33, 35))), tuning: MidiTuning.Detect);
        Assert.Equal(new[] { 64, 59, 55, 50, 45, 40 }, song.Tracks[0].StringTunings);
        Assert.Equal(new[] { 43, 38, 33, 28 }, song.Tracks[1].StringTunings);
        Assert.DoesNotContain("tuning", context.MidiNotice);
        Assert.Null(context.DamageNotice);
    }

    [Fact]
    public void DetectNamesTheLowestPitchNoTuningReaches()
    {
        var (_, context) = Load(File1(Track(29, Line(Div, 64, 28, 52))), tuning: MidiTuning.Detect);
        Assert.Contains("1 MIDI note could not be written", context.DamageNotice);
        Assert.Contains("The lowest, E1, is below every tuning tried.", context.DamageNotice);
    }

    [Fact]
    public void DrumsAndKeysAreUntouched()
    {
        var drums = Chunk(Enumerable.Range(0, 16).SelectMany(i => Note(i * Div / 2, Div / 2, i % 2 == 0 ? 36 : 38, ch: 9)));
        var keys = Chunk(Enumerable.Range(0, 16).SelectMany(i => Note(i * Div / 2, Div / 2, 36 + i * 3, ch: 1)));
        var file = File1(drums, keys);
        static string Print(SongProject s) => string.Join("|", s.Tracks.Select(t => $"{t.Kind} {string.Join(",", t.StringTunings)}: "
            + string.Join(" ", Notes(t).Select(n => $"{n.MidiValue}@{n.StringIndex}/{n.Fret}"))));

        var before = Print(Load(file).Song);
        var after = Load(file, MidiFingering.Engine, MidiTuning.Detect);
        Assert.Equal(new[] { TrackKind.Drums, TrackKind.Keys }, after.Song.Tracks.Select(t => t.Kind));
        Assert.Equal(before, Print(after.Song));
        Assert.DoesNotContain("tuning", after.Context.MidiNotice);
    }

    [Fact]
    public void CancellingStopsTheFingeringPromptly()
    {
        var pitches = Enumerable.Range(0, 24_000).Select(i => 48 + (i * 7 + i / 5) % 30).ToArray();
        var file = File1(Track(29, Line(Div / 4, pitches)));
        using var cancel = new CancellationTokenSource();
        var context = new ImportContext(new ImportGuard(cancel.Token, TimeSpan.FromMinutes(5)));
        var clock = Stopwatch.StartNew();
        cancel.CancelAfter(TimeSpan.FromMilliseconds(300));
        Assert.ThrowsAny<OperationCanceledException>(() => Load(file, MidiFingering.Engine, context: context));
        Assert.True(clock.ElapsedMilliseconds < 300 + 1500, $"stopped after {clock.ElapsedMilliseconds} ms");
    }
}
