using System;
using System.Collections.Generic;
using System.Linq;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: a braced grand staff read as one piano: the lower staff's beats leave the bar's tracks but stay beside the upper staff's (each
//   staff keeps its own rhythm), staves not braced in every system stay separate tracks, and review items of later tracks follow the merge.
// Does not own: finding the brace (RasterPageReaderRuleTests) or building the piano's second voice (PdfSheetSampleTests, the owner's
//   Master of Puppets sheet).
// Tests: PdfGrandStaff.Merge.
public sealed class PdfGrandStaffTests
{
    private static PdfStaff Staff(double top, bool braced = false) =>
        new(0, 500, Enumerable.Range(0, 5).Select(i => top + 10.0 * i).ToArray(), false) { BracedBelow = braced };

    private static PdfSystem System(bool braced) =>
        new(1, 1, new List<PdfUnit> { new(Staff(100, braced), null), new(Staff(200), null), new(Staff(300), null) }, new List<double> { 0, 500 }, 3);

    private static List<PdfBeat> Beats(double x) => new() { new PdfBeat { X = x, Denominator = 4 } };

    private static List<PdfBar> Bars(int count) => Enumerable.Range(0, count)
        .Select(_ => new PdfBar { Numerator = 4, Denominator = 4, Beats = new[] { Beats(10), Beats(20), Beats(30) } }).ToList();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyRegularSmallPianoArpeggiosStartTheMelodyAfterTheBass(bool regular)
    {
        var upper = Staff(100, true) with { SmallPiano = true };
        var system = new PdfSystem(1, 1, [new(upper, null), new(Staff(200), null)], [0, 500], 2);
        var bars = Bars(3);
        foreach (var bar in bars)
        {
            var notes = Enumerable.Range(1, 6).Select(i => new PdfBeat { X = !regular && i == 2 ? 14 : 10 * i }).ToList();
            foreach (var n in notes) n.Frets.Add(new PdfFret(n.X, 0, 0, false, Pitch: 60));
            bar.Beats = [notes.Skip(1).ToList(), [notes[0]]];
        }
        var meter = SmallPianoRhythm.Infer([system], bars);
        if (regular) Assert.Equal((6, 8), meter);
        else Assert.Null(meter);
        Assert.All(bars, b => Assert.Equal(regular, b.Beats[0]![0].IsRest));
    }

    [Fact]
    public void ABracedPairBecomesOneTrackWithTheLowerStaffBesideIt()
    {
        var systems = new List<PdfSystem> { System(true), System(true) };
        var bars = Bars(2);
        var review = new List<PdfReviewItem> { new(1, 1, 1, 1, "a"), new(2, 1, 1, 1, "b"), new(3, 2, 1, 1, "c") };
        PdfGrandStaff.Merge(systems, bars, review);
        Assert.All(systems, s => Assert.Equal(2, s.Units.Count));
        Assert.All(systems, s => Assert.Equal(200, s.Units[0].Lower!.Top));
        Assert.All(bars, b => Assert.Equal(2, b.Beats.Length));
        Assert.All(bars, b => Assert.Equal(20, b.Lower[0]![0].X));     // the lower staff's own beats, not merged into the upper's
        Assert.All(bars, b => Assert.Equal(10, b.Beats[0]![0].X));
        Assert.All(bars, b => Assert.Equal(30, b.Beats[1]![0].X));
        Assert.Equal(new[] { 1, 1, 2 }, review.Select(r => r.Track));
    }

    [Fact]
    public void StavesNotBracedInEverySystemStaySeparate()
    {
        var systems = new List<PdfSystem> { System(true), System(false) };
        var bars = Bars(1);
        PdfGrandStaff.Merge(systems, bars, new List<PdfReviewItem>());
        Assert.All(systems, s => Assert.Equal(3, s.Units.Count));
        Assert.Equal(3, bars[0].Beats.Length);
        Assert.Empty(bars[0].Lower);
    }
}
