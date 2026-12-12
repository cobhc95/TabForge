using System;
using System.Linq;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the picture reader's rules for small grey signs and stems on a page drawn here (a staff 20 pixels apart in pale grey, black heads,
//   stems and bars): a sharp or natural whose uprights are thin grey strokes and whose bars lie on the staff lines is still read, a 'flat'
//   beside two uprights is that sign, a ring left of a head is no sign, a key of such sharps is read, and a stem drawn as a pale line
//   anti-aliased over two columns still makes its head a note, and a key's black sharp after the header is no rest.
// Does not own: reading whole sheets (PdfSheetSampleTests) or the piano rules (RasterPianoRuleTests).
// Tests: RasterPitch.Uprights (through RasterPitch.Read), RasterRhythm.Stem and its rest reading (through RasterRhythm.Read).
public sealed class RasterSignRuleTests
{
    private const int W = 700, H = 320, Sp = 20, Top = 100;
    private const byte Line = 190, Upright = 130;

    private sealed class Page
    {
        public readonly byte[] Pixels = new byte[W * H];

        public Page()
        {
            Array.Fill(Pixels, (byte)255);
            for (var l = 0; l < 5; l++) Fill(40, 680, Top + l * Sp, Top + l * Sp + 1, Line);
            // Black ink in the margin, so the page is not taken for a pale one and darkened (its greys must stay grey).
            Fill(0, 29, 240, 309, 0);
        }

        public void Fill(int x0, int x1, int y0, int y1, byte value)
        {
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++) Pixels[y * W + x] = Math.Min(Pixels[y * W + x], value);
        }

        /// <summary>A filled head centred at (x, y) with a black stem rising from its right edge.</summary>
        public void Note(int x, int y, byte stem = 0)
        {
            for (var dy = -9; dy <= 9; dy++)
                for (var dx = -12; dx <= 12; dx++)
                    if (dx * dx / 144.0 + dy * dy / 81.0 <= 1) Pixels[(y + dy) * W + x + dx] = 0;
            Fill(x + 11, x + 12, y - 70, y, stem);
        }

        /// <summary>A sharp (or, <paramref name="natural"/>, a natural) left of a head at (x, y): grey one-pixel uprights 2.6 spacings tall,
        /// black bars three pixels thick on the staff lines a spacing apart.</summary>
        public void Sign(int x, int y, bool natural = false)
        {
            int left = x - 34, right = x - 28;
            if (natural)
            {
                Fill(left, left, y - 26, y + 10, Upright);
                Fill(right, right, y - 10, y + 26, Upright);
            }
            else
            {
                Fill(left, left, y - 26, y + 26, Upright);
                Fill(right, right, y - 26, y + 26, Upright);
            }
            Fill(left - 2, right + 2, y - 11, y - 9, 0);
            Fill(left - 2, right + 2, y + 9, y + 11, 0);
        }

        public RasterPitchReading Read(out RasterNotation notation)
        {
            var page = RasterPageReader.Measure(new GreyImage(W, H, Pixels), new ImportContext(), denoise: null);
            Assert.Single(page.Staves);
            var staff = page.Staves[0];
            notation = RasterRhythm.Read(page, staff, 0, page.Height, new ImportContext(), page.Staves);
            return RasterPitch.Read(page, staff, notation, page.Verticals);
        }
    }

    [Fact]
    public void AGreySharpWhoseBarsLieOnTheLinesRaisesItsHeadAndAGreyNaturalCancelsIt()
    {
        var page = new Page();
        page.Note(250, 150);   // A4 in the space between the middle line and the one under it
        page.Note(400, 150);
        page.Note(550, 150);
        page.Sign(250, 150);
        page.Sign(550, 150, natural: true);
        var notes = page.Read(out _).Notes;
        Assert.Equal(3, notes.Count);
        Assert.Equal(notes[0].Pitches[0], notes[1].Pitches[0]);   // the sharp holds to the bar's end
        Assert.Equal(notes[0].Pitches[0] - 1, notes[2].Pitches[0]);
    }

    [Fact]
    public void ABrokenSharpTakenForAFlatIsReadAsASharp()
    {
        var plain = new Page();
        plain.Note(400, 150);
        var signed = new Page();
        signed.Note(400, 150);
        // Its left upright and a thick slanting lower bar are black (one patch shaped like a flat); its right upright and upper bar are grey.
        int left = 366, right = 372;
        signed.Fill(left, left, 114, 170, 0);
        signed.Fill(right, right, 124, 176, Upright);
        signed.Fill(left - 2, right + 2, 139, 141, Upright);
        for (var x = left - 2; x <= right + 2; x++)
        {
            var y = 162 - (x - left) * 4 / 5;
            signed.Fill(x, x, y - 2, y + 2, 0);
        }
        Assert.Equal(plain.Read(out _).Notes.Single().Pitches[0] + 1, signed.Read(out _).Notes.Single().Pitches[0]);
    }

    [Fact]
    public void ARingLeftOfAHeadIsNoSign()
    {
        var plain = new Page();
        plain.Note(400, 150);
        var ringed = new Page();
        ringed.Note(400, 150);
        // A fingering's 0: two dark sides 2 spacings tall joined across the top and the foot, in the spaces clear of the lines.
        ringed.Fill(366, 367, 128, 172, 0);
        ringed.Fill(376, 377, 128, 172, 0);
        ringed.Fill(366, 377, 128, 129, 0);
        ringed.Fill(366, 377, 171, 172, 0);
        Assert.Equal(plain.Read(out _).Notes.Single().Pitches, ringed.Read(out _).Notes.Single().Pitches);
    }

    [Fact]
    public void AKeyOfGreySharpsIsRead()
    {
        var page = new Page();
        page.Sign(110, Top);   // F5, on the top line
        page.Note(300, 140);
        Assert.Equal(1, page.Read(out _).Key);
    }

    [Fact]
    public void AKeysBlackSharpIsNoRest()
    {
        var page = new Page();
        // A sharp on the top line just after the header: black uprights 2.6 spacings tall and two thick slanting bars, the upper one stopping
        // short of the right upright (so the patch holds no hole, as a rest does not).
        page.Fill(100, 101, 74, 126, 0);
        page.Fill(108, 109, 70, 122, 0);
        for (var x = 96; x <= 113; x++)
        {
            var y = 94 - (x - 96) / 3;
            if (x <= 105) page.Fill(x, x, y - 3, y + 3, 0);
            page.Fill(x, x, y + 17, y + 23, 0);
        }
        page.Note(400, 140);
        page.Read(out var notation);
        Assert.Empty(notation.Rests);
    }

    [Fact]
    public void AStemDrawnAsAPaleLineOverTwoColumnsMakesItsHeadANote()
    {
        var page = new Page();
        page.Note(300, 150, stem: 255);
        page.Fill(311, 312, 80, 150, 180);
        page.Read(out var notation);
        Assert.Single(notation.Notes);
    }
}
