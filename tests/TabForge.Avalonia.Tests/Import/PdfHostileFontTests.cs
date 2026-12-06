using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TabForge.Services.Import;
using Xunit;
using static TabForge.Avalonia.Tests.HostilePdf;

namespace TabForge.Avalonia.Tests;

// Owns: the security review's font and small-decoder findings, each with a hostile program built here: TrueType composites that fan out or
//   name themselves (refused within one bounded walk), a CFF string INDEX with negative offsets, a Type 3 glyph procedure that times its
//   regex out, the CCITT pixel cap and budget checks, the SVG path point cap and a /FirstChar that would overflow the width lookup.
// Does not own: document structure and budgets (PdfHostileStructureTests) or the worker and the attached song (ImportSecurityReviewTests).
// Tests: PdfHostileFontTests (this file).
public sealed class PdfHostileFontTests
{
    private static void U16(List<byte> to, int v) { to.Add((byte)(v >> 8)); to.Add((byte)v); }

    private static void U32(List<byte> to, long v) { U16(to, (int)(v >> 16 & 0xFFFF)); U16(to, (int)(v & 0xFFFF)); }

    /// <summary>A simple triangle (glyph 1).</summary>
    private static byte[] Triangle()
    {
        var g = new List<byte>();
        U16(g, 1); for (var i = 0; i < 4; i++) U16(g, 0);   // one contour, no bounds
        U16(g, 2);                                          // its last point
        U16(g, 0);                                          // no instructions
        g.AddRange(new byte[] { 1, 1, 1 });                 // three on-curve points with 16-bit deltas
        U16(g, 0); U16(g, 500); U16(g, 0);
        U16(g, 0); U16(g, 0); U16(g, 500);
        return g.ToArray();
    }

    /// <summary>A composite of <paramref name="count"/> parts, each naming <paramref name="part"/>.</summary>
    private static byte[] Composite(int part, int count)
    {
        var g = new List<byte>();
        U16(g, 0xFFFF); for (var i = 0; i < 4; i++) U16(g, 0);
        for (var i = 0; i < count; i++)
        {
            U16(g, (i + 1 < count ? 0x20 : 0) | 0x02);   // more parts follow; byte offsets
            U16(g, part);
            g.Add(0); g.Add(0);
        }
        return g.ToArray();
    }

    /// <summary>A TrueType program (head, loca, glyf) holding <paramref name="glyphs"/> (glyph 0 empty).</summary>
    private static byte[] TrueType(params byte[][] glyphs)
    {
        var glyf = new List<byte>();
        var loca = new List<byte>();
        U32(loca, 0);
        U32(loca, 0);   // glyph 0: empty
        foreach (var glyph in glyphs)
        {
            glyf.AddRange(glyph);
            if (glyf.Count % 2 == 1) glyf.Add(0);
            U32(loca, glyf.Count);
        }
        var head = new byte[54];
        head[18] = 1000 >> 8; head[19] = 1000 & 0xFF;   // units per em
        head[51] = 1;                                   // long loca
        var tables = new (string Tag, byte[] Data)[] { ("glyf", glyf.ToArray()), ("head", head), ("loca", loca.ToArray()) };
        var font = new List<byte>();
        U32(font, 0x00010000); U16(font, tables.Length); U16(font, 0); U16(font, 0); U16(font, 0);
        var offset = 12 + 16 * tables.Length;
        foreach (var (tag, data) in tables)
        {
            font.AddRange(Encoding.ASCII.GetBytes(tag)); U32(font, 0); U32(font, offset); U32(font, data.Length);
            offset += data.Length;
        }
        foreach (var (_, data) in tables) font.AddRange(data);
        return font.ToArray();
    }

    [Fact]
    public void ATrueTypeCompositeThatFansOutIsRefusedWithinOneBoundedWalk()
    {
        // Glyph 2 holds 64 of glyph 3, which holds 64 of glyph 4, which holds 64 triangles: 262,144 parts if followed.
        var font = TrueTypeOutlines.Read(TrueType(Triangle(), Composite(3, 64), Composite(4, 64), Composite(1, 64)))!;
        Assert.NotNull(font.Outline(1));
        Assert.Equal(64, font.Outline(4)!.Count);   // one level of 64 parts is an ordinary composite
        var checks = 0;
        Assert.Null(font.Outline(2, () => checks++));
        Assert.True(checks >= 1);
    }

    [Fact]
    public void ATrueTypeCompositeThatNamesItselfIsRefused()
    {
        var font = TrueTypeOutlines.Read(TrueType(Triangle(), Composite(2, 1)))!;
        Assert.Null(font.Outline(2));
    }

    [Fact]
    public void ACffStringIndexWithNegativeOffsetsIsRefused()
    {
        var cff = new List<byte> { 1, 0, 4, 1 };                                       // header
        cff.AddRange(new byte[] { 0, 1, 1, 1, 2, (byte)'a' });                          // Name INDEX (4..10)
        cff.AddRange(new byte[] { 0, 1, 1, 1, 13, 29, 0, 0, 0, 44, 17, 29, 0, 0, 0, 52, 15 });   // Top DICT INDEX: CharStrings 44, charset 52
        cff.AddRange(new byte[] { 0, 2, 4 });                                           // String INDEX at 27: offsets -1000, -998, 1
        U32(cff, 0xFFFFFC18); U32(cff, 0xFFFFFC1A); U32(cff, 1);
        cff.AddRange(new byte[] { 0, 0 });                                              // global subrs at 42
        cff.AddRange(new byte[] { 0, 2, 1, 1, 2, 3, 14, 14 });                          // CharStrings at 44: two endchar glyphs
        cff.AddRange(new byte[] { 0, 1, 0x87 });                                        // charset at 52: glyph 1 is string 0 (SID 391)
        Assert.Equal(55, cff.Count);
        Assert.Null(CffOutlines.Read(cff.ToArray()));
        Assert.Null(PdfFontProgram.From(cff.ToArray(), cid: false, cidToGlyph: null)?.Outline(65, "ab"));
    }

    [Fact]
    public void AType3GlyphWhoseRegexTimesOutIsSkipped()
    {
        // A million digits before BI: the matrix pattern backtracks over them until its one-second timeout.
        var proc = Latin1(new string('1', 1_000_000) + "\nBI /W 1 /H 1 /BPC 1 ID x EI");
        var objects = Page("", Latin1(""));
        objects.Add(Latin1("<< /Type /Font /Subtype /Type3 /CharProcs << /a 6 0 R >> >>"));
        objects.Add(Stream("", proc));
        var doc = PdfDocument.Open(Scanned(objects), new ImportContext());
        var glyphs = PdfType3Glyphs.Read(doc, doc.Dict(new PdfRef(5, 0))!)!;
        Assert.Null(glyphs.Glyph(97, "a"));
    }

    [Fact]
    public void ACcittPictureIsCappedAndChecksTheBudget()
    {
        // Each 1 bit is a vertical-0 code: one white row of a two-dimensional (K < 0) picture.
        var data = Enumerable.Repeat((byte)0xFF, 128).ToArray();
        Assert.Null(CcittFax.Decode(data, 100, 100, -1, false, 100, out _, maxPixels: 9_999));
        Assert.NotNull(CcittFax.Decode(data, 100, 100, -1, false, 100, out _, maxPixels: 10_000));
        var checks = 0;
        Assert.NotNull(CcittFax.Decode(data, 8, 1000, -1, false, 1000, out var rows, check: () => checks++));
        Assert.True(rows > 512);
        Assert.Equal((rows + 255) / 256, checks);
    }

    [Fact]
    public void SvgPathPointsOfAllPathsTogetherAreCapped()
    {
        // 100,000 curves a path, 8 points each when flattened, three paths: over the 2 million of a file.
        var d = "M0 0" + string.Concat(Enumerable.Repeat(" C1 1 2 2 3 3", 100_000));
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\">" + string.Concat(Enumerable.Repeat($"<path d=\"{d}\" stroke=\"black\"/>", 3)) + "</svg>";
        var ex = Assert.Throws<InvalidDataException>(() => SvgPage.Read(Encoding.UTF8.GetBytes(svg), new ImportContext()));
        Assert.Equal("The SVG file has too many path points.", ex.Message);
    }

    [Fact]
    public void AFirstCharFarBelowZeroGivesTheMissingWidth()
    {
        var font = new PdfFontInfo("Hostile", new double[] { 500 }, int.MinValue, 250, false, 0.001);
        Assert.Equal(0.25, font.Width(5), 6);
        Assert.Equal(0.25, font.Width(int.MaxValue), 6);
    }
}
