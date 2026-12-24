using System;
using System.Collections.Generic;
using System.Linq;
using TabForge.Models;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: a score of several parts read by the sheet networks: which staves are played together, their bars kept level, a piano's two staves, the tracks made of them.
// Does not own: one part's own reading (SheetReaderTests).
// Tests: SheetPartsTests (this file).
public sealed class SheetPartsTests
{
    private static List<(bool Seen, double Gap)> Between(string seen, params double[] gaps) => seen.Zip(gaps, (s, g) => (s == '+', g)).ToList();

    [Theory]
    [InlineData("+..", new double[] { 100, 160, 100 }, "+.+")]                                   // two and two, one join too faint
    [InlineData(".+..+..+", new double[] { 90, 90, 200, 90, 90, 200, 90, 90 }, "++.++.++")]      // voice and piano, three times
    [InlineData("+..+..+", new double[] { 30, 90, 40, 30, 90, 40, 30 }, "+.++.++")]              // the voice comes in with the second system
    [InlineData("......", new double[] { 90, 90, 90, 90, 90, 90 }, "......")]
    [InlineData("+..+", new double[] { 50, 120, 51, 50 }, "+.++")]                               // as near as the joined ones: a join
    [InlineData("+...", new double[] { 90, 92, 95, 91 }, "+...")]                                // all as near: nothing to tell them apart
    public void AScoreRepeatsItsStavesDownThePage(string seen, double[] gaps, string joined) =>
        Assert.Equal(joined, string.Concat(SheetParts.Joins(Between(seen, gaps)).Select(j => j ? '+' : '.')));

    private static SheetPage Drawn(Func<int, int, bool> ink, byte beside = 235)
    {
        var plane = new SheetPlane(600, 420);
        for (var y = 0; y < 420; y++) for (var x = 0; x < 600; x++) plane.Values[y * 600 + x] = x < 20 ? beside : 235;
        SheetStaff Staff(double y) => new() { Kind = SheetStaffKind.Notation, Lines = 5, Left = 60, Right = 560, Y = y, Height = 40, Top = _ => y, Bottom = _ => y + 40 };
        for (var y = 0; y < 420; y++)
            for (var x = 0; x < 600; x++)
                if (ink(x, y) || x is >= 60 and <= 560 && (y is >= 120 and <= 160 && (y - 120) % 10 == 0 || y is >= 260 and <= 300 && (y - 260) % 10 == 0)) plane.Values[y * 600 + x] = 20;
        return new SheetPage(plane, [Staff(120), Staff(260)], []);
    }

    private static bool Joined(SheetPage page) => SheetJoin.Joined(page, page.Staves[0], page.Staves[1]);

    [Fact]
    public void ALineFromStaffToStaffJoinsThemAndAMarginStemsOrThePapersEdgeDoNot()
    {
        Assert.False(Joined(Drawn((_, _) => false)));
        Assert.True(Joined(Drawn((x, y) => x is 58 or 59 or 60 && y is >= 120 and <= 300)));                          // the line at the left
        Assert.True(Joined(Drawn((x, y) => (x is 300 or 301 or 302 or 556 or 557 or 558) && y is >= 120 and <= 300)));     // two bar lines
        Assert.False(Joined(Drawn((x, _) => x is 58 or 59 or 60)));                                                   // a notebook's margin
        Assert.False(Joined(Drawn((x, y) => (x is 300 or 301 or 302 or 400 or 401 or 402) && y is >= 140 and <= 275)));    // two long stems
        Assert.False(Joined(Drawn((x, _) => x < 50)));                                                                // the desk beside the paper
    }

    [Fact]
    public void BarLinesThroughBothStavesAreFoundAndADoubleOneCountsOnce()
    {
        var page = Drawn((x, y) => (x is >= 300 and <= 302 or >= 550 and <= 552 or >= 557 and <= 559) && y is >= 120 and <= 300 || x is >= 420 and <= 422 && y is >= 140 and <= 275);
        var found = SheetJoin.BarLines(page, page.Staves[0], page.Staves[1]);
        Assert.Equal(2, found.Count);                                // the stem at 421 is none
        Assert.InRange(found[0], 299, 303);
        Assert.InRange(found[1], 549, 560);
    }

    [Fact]
    public void AKnownBarLineIsAddedOnlyWhereTheNetworkSawNone()
    {
        const int columns = 40;
        var values = Enumerable.Repeat(-9f, SheetAnswer.Channels * columns).ToArray();
        values[SheetAnswer.Bar * columns + 10] = 9;
        var answer = new SheetAnswer(values, columns);
        foreach (var c in new[] { 12, 30, -1, 40 }) answer.SeeBar(c);
        Assert.Equal([10, 30], Enumerable.Range(0, columns).Where(c => answer[SheetAnswer.Bar, c] > 0));
    }

    [Fact]
    public void ALoneTabAsHighAsTheNotationAroundItIsNotation()
    {
        static SheetStaff Staff(SheetStaffKind kind, double height) => new() { Kind = kind, Lines = kind == SheetStaffKind.Tab ? 6 : 5, Right = 500, Height = height, Top = _ => 0, Bottom = _ => height };
        List<SheetStaff> With(double tab) => [Staff(SheetStaffKind.Notation, 40), Staff(SheetStaffKind.Tab, tab), Staff(SheetStaffKind.Notation, 41), Staff(SheetStaffKind.Notation, 39)];
        var (alike, tall) = (With(41), With(75));
        SheetPageFinder.NoLoneTab(alike);
        SheetPageFinder.NoLoneTab(tall);
        Assert.All(alike, s => Assert.Equal((SheetStaffKind.Notation, 5), (s.Kind, s.Lines)));
        Assert.Equal(SheetStaffKind.Tab, tall[1].Kind);
    }

    [Fact]
    public void OnlyAClippingIsLookedAtAgainAsASmallerPartOfALargerSheet()
    {
        static double Closer(SheetStaffKind kind, int lines, double height) =>
            SheetNets.Closeup(new SheetPage(new SheetPlane(1000, 500), [new() { Kind = kind, Lines = lines, Right = 900, Height = height, Top = _ => 0, Bottom = _ => height }], []));
        Assert.Equal(1, Closer(SheetStaffKind.Notation, 5, 45));
        Assert.Equal(1, Closer(SheetStaffKind.Tab, 6, 87));                       // a tab's lines stand farther apart
        Assert.InRange(Closer(SheetStaffKind.Notation, 5, 135), 2.9, 3.1);
    }

    private static SheetNote Pitch(int midi) => new(0, 0, midi, SheetMarks.None);
    private static SheetBeat Beat(int voice, int onset, int length, int denominator, params SheetNote[] notes) => new(voice, onset, length, denominator, 0, (0, 0), notes.Length == 0, false, notes.ToList());
    private static SheetBar Bar(int system, params SheetBeat[] beats) => new(1, system, 4, 4, false, false, false, false, beats.ToList());
    private static SheetSong Song(bool bass, params SheetBar[] bars) => new(120, null, 6, 0, true, bass, bars.ToList(), []);

    [Fact]
    public void EveryPartHasAsManyBarsAsTheFullestAndASilentStaffRests()
    {
        List<List<SheetBar>> parts = [[Bar(1, Beat(0, 0, 3840, 1, Pitch(60))), Bar(1, Beat(0, 0, 3840, 1, Pitch(62)))], [Bar(1), Bar(1, Beat(0, 0, 3840, 1, Pitch(40)))]];
        SheetAnswer none = null!;
        SheetParts.Align(parts, [[new SheetSystem(none, 1, 1, true, 0), new SheetSystem(none, 1, 1, true, 0)]]);
        Assert.Equal([2, 2], parts.Select(p => p.Count));
        Assert.True(Assert.Single(parts[1][0].Beats).Rest);
        Assert.False(parts[1][0].Unsure);
    }

    [Fact]
    public void ASystemWithFewerStavesHasLeftOutItsUpperOnes()
    {
        static SheetSystem Staff(int system, int strings) => new(null!, 1, system, true, strings);
        var parts = SheetParts.Split([[Staff(1, 1), Staff(1, 2)], [Staff(2, 2)], [Staff(3, 1), Staff(3, 2)]], true)!;
        Assert.Equal([[1, 3], [1, 2, 3]], parts.Select(p => p.Select(s => s.Number)));
        Assert.All(parts[1], s => Assert.Equal(2, s.Strings));
    }

    [Fact]
    public void TrebleOverBassIsAPianoWithAHandInEachVoice()
    {
        var song = SheetParts.Song([Song(false, Bar(1, Beat(0, 0, 3840, 1, Pitch(72)))), Song(true, Bar(1, Beat(0, 0, 1920, 2, Pitch(48)), Beat(0, 1920, 1920, 2, Pitch(43))))]);
        Assert.Empty(song.Others);
        var piano = Assert.Single(SheetSongBuilder.Build(song, 1, "sheet.png", new ImportContext(), PdfScoreImport.PictureFileKind).Project.Tracks);
        Assert.Equal(TrackKind.Keys, piano.Kind);
        var measure = Assert.Single(piano.Measures);
        Assert.Single(measure.Cells.SelectMany(c => c.Notes));
        Assert.Equal(2, measure.Voice2Cells.SelectMany(c => c.Notes).Count());
        Assert.Equal(5, measure.Voice2Cells.SelectMany(c => c.Notes).Select(n => n.MidiValue).Max() - measure.Voice2Cells.SelectMany(c => c.Notes).Select(n => n.MidiValue).Min());
    }

    [Fact]
    public void TwoGuitarsAreTwoTracks()
    {
        var song = SheetParts.Song([Song(false, Bar(1, Beat(0, 0, 3840, 1, Pitch(64)))), Song(false, Bar(1, Beat(0, 0, 3840, 1, Pitch(52))))]);
        var tracks = SheetSongBuilder.Build(song, 1, "sheet.png", new ImportContext(), PdfScoreImport.PictureFileKind).Project.Tracks;
        Assert.Equal(["Guitar 1", "Guitar 2"], tracks.Select(t => t.Name));
        Assert.NotEqual(tracks[0].MidiChannel, tracks[1].MidiChannel);
    }

    [Fact]
    public void TwoVoicesOfOneHandAreWrittenAsOneWithTheLongerNoteTiedOn()
    {
        var one = SheetParts.OneVoice([Beat(0, 0, 1920, 2, Pitch(72)), Beat(1, 0, 960, 4, Pitch(60)), Beat(1, 960, 960, 4, Pitch(62))], 1);
        Assert.Equal([(0, 960, 2), (960, 960, 2)], one.Select(b => (b.Onset, b.Length, b.Notes.Count)));
        Assert.All(one, b => Assert.Equal(1, b.Voice));
        Assert.Equal([72], one[1].Notes.Where(n => (n.Marks & SheetMarks.Tied) != 0).Select(n => n.Midi));
    }

    [Fact]
    public void AValueShorterThanASongHoldsDoesNotThrowTheSheetAway()
    {
        var song = Song(false, Bar(1, Beat(0, 0, 1920, 2, Pitch(64)), new SheetBeat(0, 1920, 30, 128, 0, (0, 0), false, false, [Pitch(65)]), Beat(0, 1950, 1890, 2, Pitch(67))));
        var track = Assert.Single(SheetSongBuilder.Build(song, 1, "sheet.png", new ImportContext(), PdfScoreImport.PictureFileKind).Project.Tracks);
        Assert.Equal(3, track.Measures[0].Cells.Sum(c => c.Notes.Count));
    }
}
