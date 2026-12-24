using System;
using System.Collections.Generic;
using System.Linq;
using TabForge.Models;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the sheet networks' surroundings, each on its own: text lines to tempo and tuning, staves laid on printed lines, a read song to a TabForge song.
// Does not own: whole pages read end to end (PdfRasterImportTests, PdfNotationOnlyImportTests, PdfPictureRobustnessTests).
// Tests: SheetReaderTests (this file).
public sealed class SheetReaderTests
{
    private static List<SheetText> Lines(params string[] text) => text.Select((t, i) => new SheetText(20 * i, 10, 16, t)).ToList();

    [Theory]
    [InlineData("♩ = 132", 6, 132, null)]
    [InlineData("Tempo: 95 bpm", 6, 95, null)]
    [InlineData("Tuning: D A D G B E", 6, null, new[] { 64, 59, 55, 50, 45, 38 })]
    [InlineData("Drop C", 6, null, new[] { 62, 57, 53, 48, 43, 36 })]
    [InlineData("Tune down 1/2 step", 6, null, new[] { 63, 58, 54, 49, 44, 39 })]
    [InlineData("Tuning: B E A D G B E", 7, null, new[] { 64, 59, 55, 50, 45, 40, 35 })]
    [InlineData("B standard", 6, null, new[] { 59, 54, 50, 45, 40, 35 })]
    [InlineData("B standard", 7, null, new[] { 64, 59, 55, 50, 45, 40, 35 })]
    [InlineData("Verse 1", 6, null, null)]
    public void TempoAndTuningComeFromTheTextOnThePage(string text, int strings, int? tempo, int[]? tuning)
    {
        var lines = Lines("A song title", text);
        var read = SheetHeader.Read(lines, lines, strings);
        Assert.Equal(tempo, read.Tempo);
        Assert.Equal(tuning, read.Tuning);
        Assert.Equal(0, read.Capo);
    }

    [Theory]
    [InlineData("Tuning: B E A D G B E", null, 7)]
    [InlineData("5-string bass", null, 5)]
    [InlineData("Bass Standard Tuning", null, 4)]
    [InlineData("Chorus", null, null)]
    [InlineData("Chorus", 4, 4)]
    [InlineData("① = E ② = B ③ = G ④ = D ⑤ = A ⑥ = E", null, 6)]
    [InlineData("① = E ② = B ③ = G ④ = D ⑥ = E", null, 6)]
    [InlineData("① = E ② = B ③ = G ④ = D ⑥ = E", 7, 7)]
    [InlineData("③ = G ⑥ = E", 5, 6)]
    [InlineData("① = E ② = B ③ = G ④ = D ⑤ = A ⑥ = E", 7, 7)]
    public void TheTextSaysHowManyStringsThereAreAndTheTabLinesHaveTheirSay(string text, int? counted, int? strings) =>
        Assert.Equal(strings, SheetHeader.Strings(Lines(text), counted));

    [Theory]
    [InlineData("① = Eb ② = Bb ③ = Gb ④ = Db ⑤ = Ab ⑥ = Eb")]
    [InlineData("① = Eb ② = Bb ③ = Gb ⑤ = Ab")]                       // two not read: as far from the usual tuning as the others
    [InlineData("① = Eb ② = D ③ = Gb ④ = Db ⑤ = Ab ⑥ = Eb")]          // one misread: a string cannot be a semitone below the next
    public void ATuningTableIsMadeWholeFromTheStringsThatWereRead(string text)
    {
        var lines = Lines(text);
        Assert.Equal([63, 58, 54, 49, 44, 39], SheetHeader.Read(lines, lines, 6).Tuning!);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public void PitchesLessFretsShowTheTuningWhicheverOctaveIsPrinted(int octave)
    {
        int[] drop = [62, 57, 53, 48, 43, 36];
        var open = drop.Select((p, k) => (p, k)).ToDictionary(x => x.k, x => new Dictionary<int, int> { [x.p + octave] = 6, [x.p + octave + 1] = 1 });
        Assert.Equal(drop, SheetHeader.FromNotes(open, 6, null, 0));
    }

    [Theory]
    [InlineData("Ouita Dune dow ½2 stey|① = E   ④ = Db|② = B   ⑤ = Ab|③ = G   ⑥ = E", new[] { 63, 58, 54, 49, 44, 39 })]   // the flats of three were lost
    [InlineData("③ = Gb   ⑥ = Eb", new[] { 63, 58, 54, 49, 44, 39 })]                                 // only one usual tuning has both
    [InlineData("① = B|④ = A", new[] { 59, 54, 50, 45, 40, 35 })]
    [InlineData("y B standard → hA4", new[] { 59, 54, 50, 45, 40, 35 })]
    [InlineData("① = E   ④ = D|② = B   ⑤ = A|③ = F#   ⑥ = E", new[] { 64, 59, 54, 50, 45, 40 })]       // read whole: an unusual tuning stays
    public void AHalfReadTuningIsTheUsualOneThatFits(string text, int[] tuning)
    {
        var lines = text.Split('|').Select((t, i) => new SheetText(100 + 30 * i, 50, 20, t)).ToList();
        Assert.Equal(tuning, SheetHeader.Read(lines, lines, 6).Tuning!);
    }

    [Fact]
    public void ATuningPrintedNoteByNoteWinsOverItsName()
    {
        var lines = Lines("Tuning", "Drop C#", "C F A# D# G C low → high");
        var read = SheetHeader.Read(lines, lines, 6);
        Assert.Equal([60, 55, 51, 46, 41, 36], read.Tuning!);
        Assert.True(read.Spelled);
    }

    private const int PageWidth = 900, PageHeight = 260, First = 80, Pitch = 14;

    // Six lines falling one pixel in 45, as on a page held a little askew.
    private static SheetPlane SlopedStaff(int lines, int thickness = 2, float ink = 60)
    {
        var page = new SheetPlane(PageWidth, PageHeight);
        Array.Fill(page.Values, 240f);
        for (var x = 60; x < 840; x++)
            for (var k = 0; k < lines; k++)
                for (var thick = 0; thick < thickness; thick++) page[First + k * Pitch + x / 45 + thick, x] = ink;
        return page;
    }

    [Fact]
    public void AStaffIsLaidOnItsPrintedLinesFromAnEndToTheOther()
    {
        var on = SheetSnap.Snap(SlopedStaff(6), _ => First + 14, _ => First + 5 * Pitch + 4, 150, 700, 6);
        Assert.True(on.Sure > .5, $"sure {on.Sure}");
        foreach (var x in new[] { 200.0, 450, 700 })
        {
            Assert.InRange(on.Top(x) - (First + x / 45), -1.5, 2.5);
            Assert.InRange(on.Bottom(x) - (First + 5 * Pitch + x / 45), -1.5, 2.5);
        }
        Assert.InRange(on.Left, 45, 80);
        Assert.InRange(on.Right, 820, 855);
    }

    [Fact]
    public void NoteBeamsAcrossAStaffAreNotTakenForItsLines()
    {
        const int beam = Pitch / 2;
        var page = SlopedStaff(5, 1, 170);
        for (var x = 160; x < 780; x++)
            for (var k = 0; k < 3 && x % 160 < 120; k++)                  // three beams over each group of notes, closer than the lines
                for (var y = 0; y < beam; y++) page[First + (int)((1.4 + .75 * k) * Pitch) + y + x / 45, x] = 0;
        var on = SheetSnap.Snap(page, _ => First + 14, _ => First + 4 * Pitch + 4, 180, 740, 5);
        foreach (var x in new[] { 200.0, 450, 700 })
        {
            Assert.InRange(on.Top(x) - (First + x / 45), -1.5, 2.5);
            Assert.InRange(on.Bottom(x) - (First + 4 * Pitch + x / 45), -1.5, 2.5);
        }
        Assert.InRange(on.Left, 45, 80);
        Assert.InRange(on.Right, 820, 855);
    }

    [Fact]
    public void NotesHangingFromTheStaffAboveAndLinesThroughBothAreWipedAndOwnNotesStay()
    {
        const int gap = 10, upper = 40, lower = 160;
        var page = new SheetPlane(400, 260, Enumerable.Repeat(255f, 400 * 260).ToArray());
        void Ink(int x0, int x1, int y0, int y1) { for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) page[y, x] = 0; }
        for (var k = 0; k < 5; k++) { Ink(20, 380, upper + k * gap, upper + k * gap + 1); Ink(20, 380, lower + k * gap, lower + k * gap + 1); }
        Ink(20, 23, upper, lower + 4 * gap);                             // a line down both: their join is seen before anything is wiped
        Ink(110, 112, upper + 20, 120); Ink(100, 112, 112, 121);         // a low note of the upper staff
        Ink(210, 212, 130, lower + 20); Ink(210, 222, 130, 139);         // a high note of the lower staff
        Ink(300, 330, 105, 115);                                         // words between them
        var before = page.Values.ToArray();
        SheetStaff Staff(int at) => new() { Kind = SheetStaffKind.Notation, Left = 20, Right = 380, Top = _ => at, Bottom = _ => at + 4 * gap, Lines = 5, Height = 4 * gap, Y = at };

        var wiped = SheetApart.Wipe(page, Staff(lower), Staff(upper));

        Assert.Equal(255, page[116, 105]);
        Assert.Equal(255, page[100, 110]);
        Assert.Equal(0, page[60, 110]);                                  // the upper staff itself is not touched
        Assert.Equal(255, page[120, 21]);
        Assert.Equal(0, page[134, 215]);
        Assert.Equal(0, page[110, 310]);
        SheetApart.Restore(page, wiped);
        Assert.Equal(before, page.Values);

        SheetApart.Wipe(page, Staff(upper), Staff(lower));                // and the other way round
        Assert.Equal(255, page[134, 215]);
        Assert.Equal(0, page[116, 105]);
    }

    // A page of five staves with bar lines, seen by a camera: its rows slant by slope (more so at the foot, by fan), its uprights lean.
    private static SheetPlane Slanted(double slope, double fan, double lean)
    {
        const int w = 1200, h = 1500;
        var page = new SheetPlane(w, h);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var row = (y - h / 2.0 - slope * (x - w / 2.0)) / (1 + fan * (x - w / 2.0) / h) + h / 2.0;     // where this point stood on the paper
                double column = x + lean * (row - h / 2.0), down = (row - 200) % 240, across = (column - 150) % 180;
                var staff = row is >= 200 and < 1400 && column is >= 150 and <= 1050 && down <= 65;
                page[y, x] = staff && (down % 16 < 2 || across < 3) ? 40 : 235;
            }
        return page;
    }

    [Theory]
    [InlineData(.12, 0, 0)]
    [InlineData(-.08, 0, -.08)]
    [InlineData(.03, .08, .05)]
    public void ATiltedPageIsTurnedLevelAndUpright(double slope, double fan, double lean)
    {
        var level = SheetLevel.Level(Slanted(slope, fan, lean));
        var flat = SheetLevel.Slant(level, 4);
        Assert.InRange(flat.Slope, -.0101, .0101);
        Assert.InRange(flat.Fan, -.0201, .0201);
        // Every upright of a staff stands in one column: the bar line at the staff's top line is above the one at its bottom line.
        var dark = Enumerable.Range(0, level.Height).Select(y => Enumerable.Range(300, 600).Count(x => level[y, x] < 140)).ToArray();
        var top = Array.FindIndex(dark, d => d > 400);
        double Bar(int y) => Enumerable.Range(300, 600).Where(x => level[y, x] < 140).Average();
        Assert.InRange(Bar(top + 40) - Bar(top + 9), -3, 3);
    }

    [Fact]
    public void ALevelPageAndAnEmptyOneAreLeftAlone()
    {
        var page = Slanted(0, 0, 0);
        Assert.Same(page, SheetLevel.Level(page));
        var empty = new SheetPlane(800, 1000, Enumerable.Repeat(240f, 800 * 1000).ToArray());
        Assert.Same(empty, SheetLevel.Level(empty));
    }

    // What the reader network would answer for one notation line: bar lines, and quarter notes on a middle line, at the given columns.
    private static SheetSystem Answered(int columns, int[] lines, int[] quarters, int? sign = null, (int Over, int Under) meter = default)
    {
        var v = Enumerable.Repeat(-9f, SheetAnswer.Channels * columns).ToArray();
        void On(int channel, int column) => v[channel * columns + column] = 9;
        for (var c = 0; c < columns; c++) { On(SheetAnswer.Clef + 1, c); On(SheetAnswer.Key + 7, c); }
        foreach (var c in lines) On(SheetAnswer.Bar, c);
        foreach (var c in quarters)
        {
            On(SheetAnswer.Beat, c);
            foreach (var first in new[] { SheetAnswer.Kind, SheetAnswer.Dots, SheetAnswer.Tuplet, SheetAnswer.Accidental + 6 * 18 }) On(first, c);
            On(SheetAnswer.Value + 2, c);
            On(SheetAnswer.Step + 18, c);
        }
        if (sign is { } at) { On(SheetAnswer.Bar + 3, at); On(SheetAnswer.Over + meter.Over, at); On(SheetAnswer.Under + 1 + (int)Math.Log2(meter.Under) - 1, at); }
        return new SheetSystem(new SheetAnswer(v, columns), 1, 1, true, 0);
    }

    // What the reader network would answer for one bar of quarters on the third string of a tab, at columns 10, 20 and so on.
    private const int TabColumns = 90;
    private static float[] Tabbed(params int[] frets)
    {
        var v = Enumerable.Repeat(-9f, SheetAnswer.Channels * TabColumns).ToArray();
        void Put(int channel, int column, float value = 9) => v[channel * TabColumns + column] = value;
        for (var c = 0; c < TabColumns; c++) for (var s = 0; s < 6; s++) Put(SheetAnswer.Fret + 32 * s, c, 0);
        foreach (var c in new[] { 2, 85 }) Put(SheetAnswer.Bar, c);
        for (var i = 0; i < frets.Length; i++)
        {
            foreach (var first in new[] { SheetAnswer.Beat, SheetAnswer.Kind, SheetAnswer.Dots, SheetAnswer.Tuplet, SheetAnswer.Value + 2 }) Put(first, 10 * i + 10);
            Put(SheetAnswer.Fret + 32 * 2 + frets[i] + 1, 10 * i + 10);
        }
        return v;
    }

    [Fact]
    public void ATabFullOfDrumNumbersIsADrumPart()
    {
        bool Drums(params int[] frets)
        {
            var decoder = new SheetDecoder(6);
            decoder.Read([new SheetSystem(new SheetAnswer(Tabbed(frets), TabColumns), 1, 1, false, 6)]);
            return decoder.Drums;
        }
        Assert.True(Drums(29, 29, 29, 4));
        Assert.False(Drums(24, 22, 29, 12));
    }

    [Theory]
    [InlineData(10, false)]          // barely a grace note, and the bar is a quarter short without it
    [InlineData(18, true)]           // clearly one
    public void ABarOneNoteShortTakesBackADoubtfulGraceNote(float grace, bool stays)
    {
        var v = Tabbed(5, 7, 5, 5);
        v[(SheetAnswer.Kind + 2) * TabColumns + 20] = grace;
        var beats = Assert.Single(new SheetDecoder(6).Read([new SheetSystem(new SheetAnswer(v, TabColumns), 1, 1, false, 6)])).Beats;
        Assert.Equal(stays, beats[1].Grace);
        if (!stays) Assert.Equal([0, 960, 1920, 2880], beats.Select(b => b.Onset));
    }

    [Fact]
    public void ASlurTakesInItsDoubtfulNeighbourAndTabPrintsNoAccents()
    {
        const int columns = TabColumns;
        var v = Tabbed(5, 7, 5, 5);
        void Put(int channel, int column, float value = 9) => v[channel * columns + column] = value;
        foreach (var c in new[] { 10, 20, 30, 40 }) Put(SheetAnswer.Technique + 10 * 2 + 8, c);
        Put(SheetAnswer.Technique + 10 * 2, 10, 4);                 // the first note surely slurred, the second not quite, the third clearly not
        Put(SheetAnswer.Technique + 10 * 2, 20, -1);
        List<SheetMarks> Read(bool notes) => Assert.Single(new SheetDecoder(6).Read([new SheetSystem(new SheetAnswer(v, columns), 1, 1, notes, 6)])).Beats.Select(b => b.Notes[0].Marks).ToList();
        Assert.Equal([SheetMarks.Hopo, SheetMarks.Hopo, SheetMarks.None, SheetMarks.None], Read(false));
        Assert.All(Read(true), m => Assert.True((m & SheetMarks.Accent) != 0));
    }

    [Theory]
    [InlineData(1, true)]            // barely seen: without it the dotted half under the quarters fills the bar
    [InlineData(9, false)]           // surely there: the bar is bent around it
    public void ARestThatOnlySpoilsATwoVoiceBarIsNone(float seen, bool gone)
    {
        const int columns = 110;
        var system = Answered(columns, [2, 50, 105], [10, 22, 34, 60, 75, 90], 5, (3, 4));
        var v = Enumerable.Range(0, SheetAnswer.Channels * columns).Select(i => system.Answer[i / columns, i % columns]).ToArray();
        void On(int channel, int column, float value = 9) => v[channel * columns + column] = value;
        foreach (var c in new[] { 60, 82 }) { On(SheetAnswer.Kind + 4 + (c == 82 ? 1 : 0), c); On(SheetAnswer.Tuplet + 7, c); On(SheetAnswer.Beat + 1, c, c == 82 ? seen : 9); }
        foreach (var channel in new[] { SheetAnswer.Value + 8 + 1, SheetAnswer.Dots + 3 + 1, SheetAnswer.Step + 5, SheetAnswer.StepVoice + 5, SheetAnswer.Accidental + 6 * 5 }) On(channel, 60);   // a dotted half
        foreach (var channel in new[] { SheetAnswer.Value + 8 + 3, SheetAnswer.Dots + 3 }) On(channel, 82);                                                                                         // an eighth rest
        var beats = new SheetDecoder(6).Read([new SheetSystem(new SheetAnswer(v, columns), 1, 1, true, 0)])[1].Beats;           // the first bar may be a short one
        Assert.Equal(gone, !beats.Any(b => b.Rest));
        if (gone) Assert.Equal((0, 2880), beats.Where(b => b.Voice == 1).Select(b => (b.Onset, b.Length)).Single());
    }

    [Fact]
    public void ABendBesideAnOpenStringIsTheFrettedNotes()
    {
        var v = Tabbed(0, 0, 5, 5);
        void Put(int channel, int column, float value = 9) => v[channel * TabColumns + column] = value;
        Put(SheetAnswer.Fret + 32 * 3 + 7 + 1, 10);                 // the first open string has a seventh fret beside it, the second stands alone
        foreach (var c in new[] { 10, 20 }) Put(SheetAnswer.Technique + 10 * 2 + 2, c);
        var beats = Assert.Single(new SheetDecoder(6).Read([new SheetSystem(new SheetAnswer(v, TabColumns), 1, 1, false, 6)])).Beats;
        Assert.Equal([(0, false), (7, true)], beats[0].Notes.OrderBy(n => n.Fret).Select(n => (n.Fret, (n.Marks & SheetMarks.Bend) != 0)));
    }

    [Fact]
    public void ATieCarriesASharpOverTheBarLineForItsNoteOnly()
    {
        const int columns = 60, height = 18;
        var v = Enumerable.Repeat(-9f, SheetAnswer.Channels * columns).ToArray();
        void Put(int channel, int column) => v[channel * columns + column] = 9;
        foreach (var c in new[] { 2, 28, 55 }) Put(SheetAnswer.Bar, c);
        foreach (var (c, value) in new[] { (10, 0), (33, 1), (44, 1) })
        {
            foreach (var first in new[] { SheetAnswer.Beat, SheetAnswer.Kind, SheetAnswer.Dots, SheetAnswer.Tuplet, SheetAnswer.Value + value, SheetAnswer.Step + height }) Put(first, c);
            Put(SheetAnswer.Accidental + 6 * height + (c == 10 ? 3 : 0), c);
        }
        Put(SheetAnswer.StepTie + height, 33);
        for (var c = 0; c < 6; c++) Put(SheetAnswer.Key + 7, c);                 // no key signature
        var bars = new SheetDecoder(6).Read([new SheetSystem(new SheetAnswer(v, columns), 1, 1, true, 0)]);
        var pitches = bars.SelectMany(b => b.Beats).SelectMany(b => b.Notes).Select(n => n.Midi).ToList();
        Assert.Equal([pitches[0], pitches[0], pitches[0] - 1], pitches);
    }

    [Fact]
    public void SmallFiguresAfterATallNoteAreALineOfTheirOwn()
    {
        // A note 40 rows high, then marks 14 rows high; and the same marks after one as high as they are.
        static double Tall(int note, bool number = false)
        {
            var page = new SheetPlane(400, 200, Enumerable.Repeat(250f, 400 * 200).ToArray());
            void Ink(int x0, int x1, int y0, int y1) { for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++) page[y, x] = 10; }
            Ink(100, 106, 120 - note, 120);
            if (number) Ink(80, 86, 124, 138);                                   // a bar number whose top is just inside the patch
            foreach (var x in new[] { 122, 134, 146, 158 }) Ink(x, x + 8, 106, 120);
            return Assert.Single(SheetTextCut.Lines(page, 95, 75, 172, 125, 0, 1)).Tall;
        }
        Assert.InRange(Tall(40), 12, 17);
        Assert.InRange(Tall(40, true), 12, 17);
        Assert.InRange(Tall(20), 18, 23);
    }

    [Fact]
    public void AnOpenBookIsReadPageAfterPageAndOneShortRowIsNot()
    {
        static SheetStaff Staff(double left, double right, double y) => new() { Kind = SheetStaffKind.Notation, Left = left, Right = right, Y = y, Height = 40, Top = _ => y, Bottom = _ => y + 40 };
        var book = Enumerable.Range(0, 4).SelectMany(i => new[] { Staff(520, 900, 100 * i + 8), Staff(50, 480, 100 * i) }).ToList();
        Assert.Equal([0, 100, 200, 300, 8, 108, 208, 308], SheetReader.InOrder(book).Select(s => s.Y));
        List<SheetStaff> page = [Staff(50, 900, 0), Staff(50, 480, 100), Staff(520, 900, 102), Staff(50, 900, 200), Staff(50, 900, 300)];
        Assert.Equal([0, 100, 102, 200, 300], SheetReader.InOrder(page).Select(s => s.Y));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]          // two strokes that do not share a line are note stems, or nothing
    public void AStaffThatLostItsLinesStandsWhereItsBarLinesDo(bool level)
    {
        var page = new SheetPlane(900, 200);
        Array.Fill(page.Values, 255f);
        void Stroke(int x, int top) { for (var y = top; y <= top + 40; y++) for (var i = 0; i < 2; i++) page[y, x + i] = 0; }
        Stroke(100, 80); Stroke(450, level ? 84 : 92); Stroke(800, 88);
        var snapped = SheetSnap.Snap(page, _ => 80, _ => 120, 100, 800, 5);
        Assert.Equal(80, snapped.Top(100), 1.0);
        Assert.Equal(level ? 88 : 80, snapped.Top(800), 1.0);
        Assert.Equal(level ? 128 : 120, snapped.Bottom(800), 1.0);
    }

    [Theory]
    [InlineData(80, 20, false)]          // photographed in the dark
    [InlineData(30, 220, true)]          // printed light on dark
    [InlineData(230, 20, false)]
    public void OnlyAPagePrintedLightOnDarkIsTurnedOver(byte paper, byte ink, bool turned)
    {
        const int w = 600, h = 400;
        var pixels = Enumerable.Range(0, w * h).Select(i => i / w % 100 < 36 && i / w % 100 % 7 < 2 && i % w is > 50 and < 550 ? ink : paper).ToArray();
        var grey = SheetPageFinder.Grey(new GreyImage(w, h, pixels));
        Assert.Equal(turned ? 255 - paper : paper, grey[20, 20]);
    }

    [Fact]
    public void ASheetOfPaperOnADarkDeskIsCutOut()
    {
        const int w = 900, h = 600;
        var pixels = Enumerable.Range(0, w * h).Select(i => i % w is >= 300 and < 700 && i / w is >= 100 and < 520 ? (byte)230 : (byte)40).ToArray();
        var sheet = RasterPhoto.Sheet(new GreyImage(w, h, pixels));
        Assert.NotNull(sheet);
        Assert.InRange(sheet.Width, 385, 415);
        Assert.InRange(sheet.Height, 405, 435);
        Assert.Null(RasterPhoto.Sheet(new GreyImage(w, h, Enumerable.Repeat((byte)230, w * h).ToArray())));
    }

    [Fact]
    public void SixOfSevenLinesAreNotAsGoodAsAllSeven()
    {
        var staff = new SheetStaff { Kind = SheetStaffKind.Tab, Left = 0, Right = 900, Top = _ => 100, Bottom = _ => 220, Height = 120 };
        var all = new SheetSnapped(_ => 100, _ => 220, 0, 900, .8);
        var six = new SheetSnapped(_ => 100, _ => 200, 0, 900, .85);
        Assert.True(SheetReader.Filled(staff, all, 7) > SheetReader.Filled(staff, six, 6));
        Assert.Equal(.8, SheetReader.Filled(staff, all, 7), 6);
    }

    [Fact]
    public void WithNoTimeSignatureTheBarsThemselvesSayTheMeter()
    {
        int[] lines = [2, 40, 80, 120, 160], quarters = [.. Enumerable.Range(0, 4).SelectMany(b => new[] { 10, 20, 30 }.Select(c => 40 * b + c))];
        var bars = new SheetDecoder(6).Read([Answered(170, lines, quarters)]);
        Assert.Equal(4, bars.Count);
        Assert.All(bars, b => Assert.Equal((3, 4, 3), (b.Numerator, b.Denominator, b.Beats.Count)));

        bars = new SheetDecoder(6).Read([Answered(170, lines, quarters, 5, (4, 4))]);       // a printed one is believed
        Assert.All(bars, b => Assert.Equal((4, 4), (b.Numerator, b.Denominator)));

        bars = new SheetDecoder(6).Read([Answered(90, lines[..3], quarters[..6])]);          // a clipping of two bars that agree
        Assert.All(bars, b => Assert.Equal((3, 4), (b.Numerator, b.Denominator)));

        bars = new SheetDecoder(6).Read([Answered(90, lines[..3], quarters[..5])]);          // and of two that do not
        Assert.All(bars, b => Assert.Equal((4, 4), (b.Numerator, b.Denominator)));
    }

    [Fact]
    public void TheFiguresOfATimeSignatureAreNoNotes()
    {
        var bars = new SheetDecoder(6).Read([Answered(90, [2, 45, 85], [7, 15, 25, 35, 50, 60, 70], 6, (3, 4))]);
        Assert.Equal([3, 3], bars.Select(b => b.Beats.Count));
        Assert.All(bars, b => Assert.False(b.Unsure));
    }

    private static SheetBeat Beat(int onset, int length, int denominator, params SheetNote[] notes) => new(0, onset, length, denominator, 0, (0, 0), notes.Length == 0, false, notes.ToList());

    private static SheetSong Song(bool notation, params SheetBar[] bars) => new(140, notation ? null : [64, 59, 55, 50, 45, 38], 6, 0, notation, false, bars.ToList(), []);

    private static TrackModel Track(SheetSong song, out PdfImportResult result)
    {
        result = SheetSongBuilder.Build(song, 1, "sheet.png", new ImportContext(), PdfScoreImport.PictureFileKind);
        return Assert.Single(result.Project.Tracks);
    }

    [Fact]
    public void AReadTabBarBecomesABarWithItsFretsRestsAndMarks()
    {
        var bar = new SheetBar(1, 1, 4, 4, false, false, false, false,
            [Beat(0, 960, 4, new SheetNote(5, 0, 0, SheetMarks.PalmMute), new SheetNote(4, 0, 0, SheetMarks.PalmMute)), Beat(960, 960, 4), Beat(1920, 1920, 2, new SheetNote(0, 12, 0, SheetMarks.Vibrato))]);
        var track = Track(Song(false, bar), out var result);
        Assert.Equal(140, result.Project.Tempo);
        Assert.Equal(38, track.StringTunings[^1]);
        var measure = Assert.Single(track.Measures);
        var notes = measure.Cells.SelectMany(c => c.Notes).ToList();
        Assert.Equal([(4, 0), (5, 0), (0, 12)], notes.OrderBy(n => n.Fret).ThenBy(n => n.StringIndex).Select(n => (n.StringIndex, n.Fret)));
        Assert.Equal("0:4 4:4r 8:2", PdfNotationOnlyImportTests.Onsets(measure));
        Assert.Empty(result.Review);
    }

    [Fact]
    public void TwoVoicesOnOneStaffShareTheBar()
    {
        var low = new SheetBeat(1, 0, 3840, 1, 0, (0, 0), false, false, [new SheetNote(0, 0, 45, SheetMarks.None)]);
        var bar = new SheetBar(1, 1, 4, 4, false, false, false, false, [Beat(0, 1920, 2, new SheetNote(0, 0, 64, SheetMarks.None)), Beat(1920, 1920, 2, new SheetNote(0, 0, 67, SheetMarks.None)), low]);
        var track = Track(Song(true, bar), out _);
        Assert.Equal([45, 64, 67], track.Measures[0].Cells.Concat(track.Measures[0].Voice2Cells).SelectMany(c => c.Notes).Where(n => !n.Tied).Select(n => n.MidiValue).Order());
    }

    [Theory]
    [InlineData(27)]        // printed where it sounds, read an octave low
    [InlineData(39)]
    public void NotationIsPutOnTheNeckOfThePrintedTuning(int lowest)
    {
        var bar = new SheetBar(1, 1, 4, 4, false, false, false, false, [Beat(0, 1920, 2, new SheetNote(0, 0, lowest, SheetMarks.None)), Beat(1920, 1920, 2, new SheetNote(0, 0, lowest + 6, SheetMarks.None))]);
        int[] down = [63, 58, 54, 49, 44, 39];
        var track = Track(Song(true, bar) with { Tuning = down }, out _);
        Assert.Equal(down, track.StringTunings);
        Assert.Equal([39, 45], track.Measures[0].Cells.SelectMany(c => c.Notes).Select(n => n.MidiValue));
    }

    [Fact]
    public void APickupStandsAtTheEndOfItsBar()
    {
        var pickup = new SheetBar(1, 1, 4, 4, false, false, false, false, [Beat(0, 480, 8, new SheetNote(1, 5, 0, 0)), Beat(480, 480, 8, new SheetNote(1, 7, 0, 0))]);
        var whole = new SheetBar(1, 1, 4, 4, false, false, false, false, [Beat(0, 3840, 1, new SheetNote(1, 8, 0, 0))]);
        var track = Track(Song(false, pickup, whole), out _);
        var cells = track.Measures[0].Cells;
        Assert.Equal(16, cells.Count);
        Assert.Equal([12, 14], Enumerable.Range(0, 16).Where(c => cells[c].Notes.Count > 0));
        Assert.Equal(8, track.Measures[1].Cells[0].Notes[0].Fret);
    }

    // Each beat sure of its value (16, 8, 4) with no tuplet seen.
    private static double[][] Certain(params int[] denominators) => denominators.Select(d => SheetValues.All
        .Select(v => (v.Denominator == d ? 0 : 20.0) + 20 * v.Dots + (v.TupletIndex == 0 ? 0 : 20)).ToArray()).ToArray();

    [Fact]
    public void ABarTooLongByWhatItsTripletsWouldSaveHasTriplets()
    {
        var (values, full) = SheetValues.Fill(Certain([.. Enumerable.Repeat(16, 24)]), 3840);
        Assert.True(full);
        Assert.All(values, v => Assert.Equal((16, 3), (SheetValues.All[v].Denominator, SheetValues.All[v].Tuplet.Notes)));

        (values, full) = SheetValues.Fill(Certain(4, 8, 8, 8, 4, 8, 8), 3840);
        Assert.True(full);
        Assert.Equal([0, 3, 3, 3, 0, 0, 0], values.Select(v => SheetValues.All[v].Tuplet.Notes));

        (_, full) = SheetValues.Fill(Certain(4, 4, 4, 4, 4), 3840);        // simply a beat too many
        Assert.False(full);
        (_, full) = SheetValues.Fill(Certain(4, 8, 8, 8, 2), 3840, places: [10, 20, 26, 32, 38]);
        Assert.True(full);
        (_, full) = SheetValues.Fill(Certain(4, 8, 8, 8, 2), 3840, places: [10, 20, 30, 40, 50]);        // four as far apart are four eighths
        Assert.False(full);
    }

    [Fact]
    public void InABarThatMustBeBentTheNoteWithMoreRoomIsTheLongerOne()
    {
        // Four eighths where five were counted for: either the second or the third may be a quarter, by the network's word alone the second.
        double[][] Cost()
        {
            var cost = Certain(8, 8, 8, 8);
            foreach (var (i, by) in new[] { (1, 4.0), (2, 4.5) }) cost[i][Array.FindIndex([.. SheetValues.All], v => v.Ticks == 960 && v.TupletIndex == 0)] = by;
            return cost;
        }
        Assert.Equal([480, 960, 480, 480], SheetValues.Fill(Cost(), 2400).Values.Select(v => SheetValues.All[v].Ticks));
        var weighed = Cost();
        SheetValues.Weigh(weighed, 2400, [10, 17, 24, 35], []);
        Assert.Equal([480, 480, 960, 480], SheetValues.Fill(weighed, 2400).Values.Select(v => SheetValues.All[v].Ticks));
    }

    private static SheetVoices.Voice Voice(double[][] cost, params int[] columns)
    {
        var values = cost.Select(c => Array.IndexOf(c, c.Min())).ToArray();
        var at = 0.0;
        return new SheetVoices.Voice(columns, cost, values, values.Select(v => { var on = at; at += SheetValues.All[v].Ticks; return on; }).ToArray());
    }

    [Fact]
    public void NotesAboveEachOtherSoundTogether()
    {
        // Eighths over two dotted quarters in 6/8, the first one's dot missed and the second read as a half.
        var upper = Voice(Certain(8, 8, 8, 8, 8, 8), 2, 6, 10, 14, 18, 22);
        var cost = Certain(4, 2);
        foreach (var beat in cost)
            for (var v = 0; v < beat.Length; v++) if (SheetValues.All[v] is { Denominator: 4, Dots: 1, TupletIndex: 0 }) beat[v] = 4;
        var lower = Voice(cost, 2, 14);
        Assert.False(SheetVoices.Agree(upper, lower));

        var (above, below) = SheetVoices.Together(upper, lower, 2880)!.Value;
        Assert.True(SheetVoices.Agree(above, below));
        Assert.Equal([0, 480, 960, 1440, 1920, 2400], above.Onsets);
        Assert.Equal([0, 1440], below.Onsets);
        Assert.All(below.Values, v => Assert.Equal(1440, SheetValues.All[v].Ticks));
    }

    [Fact]
    public void ASecondVoiceMayEnterLateWithoutItsRest()
    {
        var upper = Voice(Certain(4, 4, 4, 4), 2, 8, 14, 20);
        var lower = Voice(Certain(2), 14);
        var (_, below) = SheetVoices.Together(upper, lower, 3840)!.Value;
        Assert.Equal([1920], below.Onsets);
        Assert.Null(SheetVoices.Together(Voice(Certain(4, 4), 2, 8), Voice(Certain(4, 4), 2, 8), 3840));       // half a bar is missing
    }

    [Fact]
    public void ATripletWithoutItsFigureStartsOnABeatAndHoldsNoRests()
    {
        bool[] silent = [false, true, false, false, false, false, true, false, false, false];
        var (values, full) = SheetValues.Fill(Certain([.. Enumerable.Repeat(8, 10)]), 3840, silent);
        Assert.True(full);
        Assert.Equal([0, 0, 3, 3, 3, 0, 0, 3, 3, 3], values.Select(v => SheetValues.All[v].Tuplet.Notes));

        (_, full) = SheetValues.Fill(Certain([.. Enumerable.Repeat(8, 10)]), 3840);        // without the rests it could be any three
        Assert.False(full);
    }

    [Fact]
    public void OnlyTheFirstBarMayBeShort()
    {
        var (values, full) = SheetValues.Fill(Certain(8), 1920, opening: true);
        Assert.True(full);
        Assert.Equal(480, SheetValues.All[values[0]].Ticks);
        (_, full) = SheetValues.Fill(Certain(8), 1920);
        Assert.False(full);

        var cost = Certain(8, 16);
        for (var v = 0; v < cost[0].Length; v++) if (SheetValues.All[v] is { Denominator: 8, Dots: 1, TupletIndex: 0 }) cost[0][v] = 4;       // a dot that is hard to see
        (values, full) = SheetValues.Fill(cost, 3840, opening: true);
        Assert.True(full);
        Assert.Equal([720, 240], values.Select(v => SheetValues.All[v].Ticks));
    }

    [Fact]
    public void ABarThatDoesNotAddUpIsMarkedForReview()
    {
        var bar = new SheetBar(1, 1, 4, 4, false, false, true, false, [Beat(0, 960, 4, new SheetNote(2, 5, 0, SheetMarks.None))]);
        Track(Song(false, bar), out var result);
        Assert.Contains(result.Review, r => r.Bar == 1);
    }
}
