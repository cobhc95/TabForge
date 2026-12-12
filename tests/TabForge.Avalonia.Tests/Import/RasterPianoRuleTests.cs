using System;
using System.Collections.Generic;
using System.Linq;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the picture reader's piano rules on a page drawn here: a curved brace joins two staves and a straight bracket does not, repeat
//   signs (two dots beside a bar line) open and close repeats, a head hanging on one staff's ledger lines belongs to that staff however
//   near the other staff it comes, and a time signature's upright stroke is no bar line.
// Does not own: reading whole sheets (PdfSheetSampleTests) or merging the braced tracks (PdfGrandStaffTests).
// Tests: RasterPageReader.Braced, RasterPageReader.Repeats, RasterRhythm.Theirs, RasterPitch.BarLines.
public sealed class RasterPianoRuleTests
{
    private const int W = 700, H = 330, Sp = 16;
    private static readonly int[] Tops = { 60, 180 };

    /// <summary>Two staves 16 pixels apart from x 100 to 650, joined at the left by a brace (or a straight bracket), with a start repeat at
    /// x 300, an end repeat at x 500 on the upper staff, and two ledger lines under the upper staff at x 385-415.</summary>
    private static RasterPage Page(bool brace)
    {
        var pixels = new byte[W * H];
        Array.Fill(pixels, (byte)255);
        void Ink(int x0, int x1, int y0, int y1)
        {
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++) pixels[y * W + x] = 0;
        }
        foreach (var top in Tops)
            for (var l = 0; l < 5; l++) Ink(100, 650, top + l * Sp, top + l * Sp + 1);
        for (var y = Tops[0]; y <= Tops[1] + 4 * Sp + 1; y++)
        {
            var x = brace ? (int)Math.Round(90 - 12 * Math.Sin(Math.PI * (y - Tops[0]) / (Tops[1] + 4 * Sp - Tops[0]))) : 90;
            Ink(x - 1, x + 2, y, y);
        }
        int top0 = Tops[0], bottom0 = Tops[0] + 4 * Sp + 1;
        Ink(300, 304, top0, bottom0);
        Ink(309, 310, top0, bottom0);
        Ink(315, 320, 81, 86);
        Ink(315, 320, 97, 102);
        Ink(480, 485, 81, 86);
        Ink(480, 485, 97, 102);
        Ink(491, 492, top0, bottom0);
        Ink(496, 500, top0, bottom0);
        Ink(380, 420, 140, 141);
        Ink(380, 420, 156, 157);
        return RasterPageReader.Measure(new GreyImage(W, H, pixels), new ImportContext(), denoise: null);
    }

    [Fact]
    public void ACurvedBraceJoinsTwoStavesAndAStraightBracketDoesNot()
    {
        var braced = Page(brace: true);
        Assert.Equal(2, braced.Staves.Count);
        Assert.True(RasterPageReader.Braced(braced, braced.Staves[0], braced.Staves[1]));
        var bracketed = Page(brace: false);
        Assert.False(RasterPageReader.Braced(bracketed, bracketed.Staves[0], bracketed.Staves[1]));
    }

    [Fact]
    public void RepeatDotsAfterABarLineStartARepeatAndBeforeOneEndIt()
    {
        var page = Page(brace: true);
        var repeats = RasterPageReader.Repeats(page, page.Staves[0]).OrderBy(r => r.X).ToList();
        Assert.Equal(2, repeats.Count);
        Assert.True(repeats[0].Start);
        Assert.InRange(repeats[0].X / page.Scale, 300, 311);
        Assert.False(repeats[1].Start);
        Assert.InRange(repeats[1].X / page.Scale, 490, 501);
        Assert.Empty(RasterPageReader.Repeats(page, page.Staves[1]));
    }

    [Fact]
    public void AHeadOnTheUpperStaffsLedgerLinesIsTheUpperStaffsThoughNearerTheLower()
    {
        var page = Page(brace: true);
        var (upper, lower) = (page.Staves[0], page.Staves[1]);
        double x = 400 * page.Scale, y = 164 * page.Scale;    // two ledger lines below the upper staff, 16 pixels above the lower one
        Assert.True(y - upper.Bottom > lower.Top - y);
        Assert.True(RasterRhythm.Theirs(page, upper, lower, x, y));
        Assert.False(RasterRhythm.Theirs(page, lower, upper, x, y));
        // Without the ledger lines (x 200) the nearer staff keeps it.
        Assert.False(RasterRhythm.Theirs(page, upper, lower, 200 * page.Scale, y));
    }

    [Fact]
    public void ATimeSignaturesUprightIsNoBarLine()
    {
        var staff = new RasterStaff(0, 1000, new double[] { 100, 116, 132, 148, 164 }, false);
        var notation = new RasterNotation();
        notation.Signatures.Add(new RasterSignature(200, new List<DigitFeatures>(), new List<DigitFeatures>()));
        var verticals = new List<RasterVertical> { new(210, 100, 164, 2), new(500, 100, 164, 2) };
        Assert.Equal(new[] { 500.0 }, RasterPitch.BarLines(verticals, staff, notation));
    }
}
