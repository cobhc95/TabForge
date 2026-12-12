using System.Linq;
using TabForge.Features.DrumsToTab;
using TabForge.Models;
using TabForge.Services.Bars;
using TabForge.Services.Music;
using Xunit;

namespace TabForge.Avalonia.Tests;

public class DrumRestTests
{
    [Theory]
    [InlineData(4, 2)]
    [InlineData(8, 1)]
    [InlineData(3, 1)]
    [InlineData(6, 1)]
    [InlineData(12, 5)]
    public void SparseDrumsKeepTheirHitsAndFillTheBar(int division, int step)
    {
        var song = new SongProject();
        var found = new DrumTranscription(120, 4, true, 1,
            [new(0, 0, step, division, DrumPiece.Kick, 100), new(0, 2, 0, 1, DrumPiece.Snare, 90)], [], 0);
        DrumImport.Write(song, found, new DrumImportOptions(true, -1, 0));
        var bar = song.Tracks[0].Measures[0];
        Assert.Equal(BarTimingStatus.Complete, BarTiming.Status(bar, 4, 4));
        var hits = MusicTime.BeatOnsets(bar.Cells).Where(b => b.Cell.Notes.Count > 0).ToArray();
        Assert.Equal(2, hits.Length);
        Assert.Equal(4.0 * step / division, hits[0].Start, 5);
        Assert.Equal(8, hits[1].Start, 5);
        Assert.Contains(bar.Cells, c => c.IsRest && c.WrittenRest);
    }

    [Fact]
    public void UnwritableGapLeavesTheOriginalNotesAndWarning()
    {
        var bar = new MeasureModel();
        var first = new TabCell { DurationDenominator = 16, Notes = [new TabNote()] };
        var next = new TabCell { RhythmicPosition = 7.0 / 6, DurationDenominator = 8, Notes = [new TabNote()] };
        bar.Cells = [first, next];
        DrumRests.Complete(bar, 16);
        Assert.Equal(BarTimingStatus.Underfull, BarTiming.Status(bar, 4, 4));
        Assert.Equal(2, bar.Cells.Count);
        Assert.Equal(7.0 / 6, next.RhythmicPosition);
        Assert.Equal(16, first.DurationDenominator);
    }
}
