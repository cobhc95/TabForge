using System.Collections.Generic;
using System.Linq;
using TabForge.Models;
using TabForge.Presets;
using TabForge.Services.Fingering;
using TabForge.Services.Midi;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: TrackFingering on real tracks: the demo-song round trip floor (strip, re-predict, compare), what it writes and what it leaves alone.
// Does not own: the engine's choices on hand-made events (FingeringChordTests, FingeringLineTests) or the opt-in corpus report (FingeringCorpusEvalTests).
// Tests: this class (TrackFingering).
public sealed class FingeringTrackTests(ITestOutputHelper output)
{
    /// <summary>Measured 42.9 % (350 of 816) on 2026-12-05, minus about five points; raise it when the weights are tuned (design D, F8).
    /// The demo's own fingering is generated, not played, so this guards against regressions rather than measuring quality.</summary>
    private const double DemoSongFloor = 0.38;

    private static IEnumerable<TabNote> Notes(TrackModel track) =>
        track.Measures.SelectMany(m => m.Cells.Concat(m.Voice2Cells)).SelectMany(c => c.Notes);

    /// <summary>Beats a hand can play: the demo's dense bars in 3/4 and 6/8 pile 16 notes onto one beat, more than the strings.</summary>
    private static IEnumerable<TabCell> PlayableBeats(TrackModel track) =>
        track.Measures.SelectMany(m => m.Cells).Where(c => c.Notes.Count > 0 && c.Notes.Count <= track.StringTunings.Count);

    [Fact]
    public void TheDemoSongsGuitarFingeringIsReproducedAboveTheFloor()
    {
        var song = DemoSongFactory.Create();
        int total = 0, exact = 0;
        foreach (var track in song.Tracks.Where(t => t.Kind == TrackKind.Guitar))
        {
            var notes = Notes(track).ToList();
            var original = notes.Select(n => (n.StringIndex, n.Fret)).ToList();
            foreach (var n in notes) { n.StringIndex = 0; n.Fret = -1; }
            var report = TrackFingering.Apply(track, 0, track.Measures.Count - 1, new FingeringOptions());
            Assert.Equal(notes.Count, report.Notes);
            Assert.All(PlayableBeats(track).SelectMany(c => c.Notes), n => Assert.True(n.Fret >= 0));
            total += notes.Count;
            exact += notes.Where((n, i) => (n.StringIndex, n.Fret) == original[i]).Count();
        }
        var share = exact / (double)total;
        output.WriteLine($"demo song: {exact} of {total} guitar notes exact = {share:P1}");
        Assert.True(share >= DemoSongFloor, $"exact match {share:P1} is under the floor {DemoSongFloor:P0}");
    }

    [Fact]
    public void WrittenNotesSoundTheirPitchAndNeverShareAStringInABeat()
    {
        var song = DemoSongFactory.Create();
        var track = song.Tracks[0];
        TrackFingering.Apply(track, 0, track.Measures.Count - 1, new FingeringOptions());
        foreach (var cell in PlayableBeats(track))
        {
            Assert.All(cell.Notes, n => Assert.Equal(n.MidiValue, track.PitchOf(n.StringIndex, n.Fret)));
            Assert.Equal(cell.Notes.Count, cell.Notes.Select(n => n.StringIndex).Distinct().Count());
        }
    }

    [Fact]
    public void ADrumTrackIsLeftAlone()
    {
        var drums = DemoSongFactory.Create().Tracks.First(t => t.IsDrumTrack);
        var before = Notes(drums).Select(n => (n.StringIndex, n.Fret)).ToList();
        Assert.Equal(new FingeringReport(0, 0, 0, 0), TrackFingering.Apply(drums, 0, drums.Measures.Count - 1, new FingeringOptions()));
        Assert.Equal(before, Notes(drums).Select(n => (n.StringIndex, n.Fret)));
    }

    [Fact]
    public void BarsOutsideTheRangeAndPinnedNotesKeepTheirFingering()
    {
        var track = DemoSongFactory.Create().Tracks[0];
        var outside = track.Measures.Where((_, b) => b < 10 || b > 12).SelectMany(m => m.Cells).SelectMany(c => c.Notes).ToList();
        var before = outside.Select(n => (n.StringIndex, n.Fret)).ToList();
        var pinned = track.Measures[11].Cells.SelectMany(c => c.Notes).First();
        var pin = (pinned.StringIndex, pinned.Fret);
        TrackFingering.Apply(track, 10, 12, new FingeringOptions { KeepExisting = true }, n => ReferenceEquals(n, pinned));
        Assert.Equal(before, outside.Select(n => (n.StringIndex, n.Fret)));
        Assert.Equal(pin, (pinned.StringIndex, pinned.Fret));
    }
}
