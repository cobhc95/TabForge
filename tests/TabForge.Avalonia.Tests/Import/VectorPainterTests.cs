using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TabForge.Services.Import;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: painting a drawn page for the picture reader: staff lines painted grey and found again as a staff at the painted spacing, glyph
//   ink black, the stand-in digits of a font with no program, and an SVG page read into lines, fills and text (a light background left out).
// Does not own: the font programs' outlines or Type 3 glyphs (read on the sample sheets, PdfSheetSampleTests), the CCITT decoder
//   (CcittFaxTests) or the picture reader (PdfRasterImportTests).
// Tests: VectorPainterTests (this file).
public sealed class VectorPainterTests
{
    private static ImportContext Context() => new(new ImportGuard(CancellationToken.None, TimeSpan.FromMinutes(1)));

    /// <summary>A page with one 5-line staff 6 points a space and a filled note head on its middle line.</summary>
    private static (PdfPage Page, PdfPageSet Set) StaffPage()
    {
        var set = new PdfPageSet();
        var page = new PdfPage { Area = 600 * 800 };
        set.Pages.Add(page);
        for (var i = 0; i < 5; i++) page.Lines.Add(new PdfLine(50, 700 - 6 * i, 550, 700 - 6 * i, 0.5));
        var head = Enumerable.Range(0, 16).SelectMany(k => new[] { 300 + 4 * Math.Cos(k * Math.PI / 8), 688 + 3 * Math.Sin(k * Math.PI / 8) }).ToArray();
        page.Fills.Add(new PdfFill(296, 685, 304, 691, null, true) { Outline = new[] { head } });
        return (page, set);
    }

    [Fact]
    public void StaffLinesArePaintedGreyAndGlyphsBlack()
    {
        var (page, set) = StaffPage();
        var image = VectorPainter.Paint(page, set, Context());
        Assert.NotNull(image);
        var scale = VectorPainter.TargetSpacing / 6;
        Assert.InRange(VectorPainter.StaffSpacing(page), 5.9, 6.1);
        // The darkest pixel of a line row away from the head is grey, and the head's centre is black.
        var rows = Enumerable.Range(0, image!.Height).Select(y => image.Pixels[y * image.Width + image.Width / 8]).ToList();
        Assert.Contains(rows, v => v is > 100 and < 200);
        Assert.DoesNotContain(rows, v => v < 100);
        Assert.True(image.Pixels.Count(p => p < 50) > 0.5 * Math.PI * 4 * 3 * scale * scale);
    }

    [Fact]
    public void ThePaintedStaffIsFoundAtThePaintedSpacing()
    {
        var (page, set) = StaffPage();
        var measured = RasterPage.Analyse(VectorPainter.Paint(page, set, Context())!, Context());
        var staff = Assert.Single(measured.Staves);
        Assert.False(staff.IsTab);
        Assert.InRange(staff.Spacing, VectorPainter.TargetSpacing - 1, VectorPainter.TargetSpacing + 1);
    }

    [Fact]
    public void AFontWithNoProgramStillPaintsItsDigits()
    {
        for (var c = '0'; c <= '9'; c++) Assert.NotEmpty(VectorDigits.Outline(c)!);
        Assert.Null(VectorDigits.Outline('a'));
        var (page, set) = StaffPage();
        set.Fonts.Add(new PdfFontInfo("Helvetica", Array.Empty<double>(), 0, 556, false, 0.001));
        var before = VectorPainter.Paint(page, set, Context())!.Pixels.Count(p => p < 50);
        page.Glyphs.Add(new PdfGlyph(0, '7', 400, 690, 8));
        var after = VectorPainter.Paint(page, set, Context())!.Pixels.Count(p => p < 50);
        Assert.True(after > before + 50, $"{before} -> {after}");
    }

    [Fact]
    public void AnSvgPageGivesLinesFillsAndText()
    {
        const string svg = """
            <?xml version="1.0"?>
            <svg xmlns="http://www.w3.org/2000/svg" width="300" height="100">
              <g style="stroke:#000000;fill:none" transform="translate(10,10)">
                <polyline points="0,0 250,0"/><polyline points="0,8 250,8"/><polyline points="0,16 250,16"/>
                <polyline points="0,24 250,24"/><polyline points="0,32 250,32"/><polyline points="0,40 250,40"/>
              </g>
              <rect x="40" y="5" width="12" height="10" style="fill:#eeeedd"/>
              <path d="M 100,20 c 0,-3 6,-3 6,0 s -6,3 -6,0 z" style="fill:#000"/>
              <text x="46" y="14" style="text-anchor:middle"><tspan>12</tspan></text>
            </svg>
            """;
        var set = SvgPage.Read(Encoding.UTF8.GetBytes(svg), Context());
        var page = Assert.Single(set.Pages);
        Assert.Equal(6, page.Lines.Count(l => l.IsHorizontal && l.MaxX - l.MinX > 200));
        Assert.Single(page.Fills);   // the light background box is paper; the head is ink
        Assert.Equal(new[] { (int)'1', '2' }, page.Glyphs.Select(g => g.Code).ToArray());
        Assert.True(page.Glyphs[0].Y < page.Lines.Max(l => l.Y1), "y runs up the page");
    }

    [Fact]
    public void AnSvgWithADoctypeIsRefusedPlainly() =>
        Assert.Throws<InvalidDataException>(() => SvgPage.Read(Encoding.UTF8.GetBytes("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg>&x;</svg>"), Context()));
}
