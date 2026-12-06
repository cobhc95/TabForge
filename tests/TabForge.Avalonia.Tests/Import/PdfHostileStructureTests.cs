using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Services.Import;
using Xunit;
using static TabForge.Avalonia.Tests.HostilePdf;

namespace TabForge.Avalonia.Tests;

// Owns: the security review's PDF structure and budget findings, each with a hostile file built here: nested object loads (object-stream and
//   /Length chains) refused at the depth cap instead of overflowing the stack, the document-wide caps on path points and shown characters,
//   forms and text-coded pictures decoded once per object, the raw picture row cap, the one pixel budget every painted page shares, and only
//   JPEG, PNG and GIF bytes (of the kind a picture file's name says) reaching the native picture decoder.
// Does not own: font programs and the smaller decoders (PdfHostileFontTests) or the worker and the attached song (ImportSecurityReviewTests).
// Tests: PdfHostileStructureTests (this file).
public sealed class PdfHostileStructureTests
{
    private const string Standard = "This score file is invalid, truncated, or unsupported.";

    /// <summary>Above the cap of 32 nested loads, yet shallow enough that a regression shows as a wrong result, not a crashed test host.</summary>
    private const int ChainDepth = 200;

    private static string ImportMessage(byte[] pdf, ImportContext? context = null) =>
        Assert.Throws<InvalidDataException>(() => PdfScoreImport.Read(pdf, "hostile.pdf", context ?? new ImportContext())).Message;

    /// <summary>Counts the pictures handed to it and decodes none (returns a blank picture of <see cref="Size"/>, when set).</summary>
    private sealed class CountingDecoder : IPictureDecoder
    {
        public int Calls;
        public (int Width, int Height)? Size;

        public GreyImage? Decode(ReadOnlySpan<byte> data, long maxPixels, int maxLongSide)
        {
            Interlocked.Increment(ref Calls);
            return Size is { } s ? new GreyImage(s.Width, s.Height, Enumerable.Repeat((byte)255, s.Width * s.Height).ToArray()) : null;
        }
    }

    [Fact]
    public void AChainOfObjectStreamsIsRefusedNotFollowed()
    {
        // Object 5 lies in object stream 6, which lies in 7, and so on: the page's picture resource starts the chain.
        var objects = new List<byte[]?>(Page("/XObject << /X 5 0 R >>", Latin1("/X Do")));
        var inStream = new Dictionary<int, int>();
        for (var num = 5; num < 5 + ChainDepth; num++) { objects.Add(null); inStream[num] = num + 1; }
        objects.Add(Stream("/Type /ObjStm /N 0 /First 0", Array.Empty<byte>()));
        Assert.Equal(Standard, ImportMessage(WithXrefStream(objects, inStream)));
    }

    [Fact]
    public void AChainOfLengthReferencesIsRefusedAtTheDepthCap()
    {
        // Each stream's /Length is the next stream object, ChainDepth deep, ending in a number.
        var objects = Page("/XObject << /X 5 0 R >>", Latin1("/X Do"));
        for (var num = 5; num < 5 + ChainDepth; num++)
            objects.Add(Latin1($"<< /Length {num + 1} 0 R >>\nstream\nx\nendstream"));
        objects.Add(Latin1("1"));
        Assert.Equal(Standard, ImportMessage(Scanned(objects)));
    }

    [Fact]
    public void PathPointsOfAllPagesTogetherAreCapped()
    {
        // 3.6 million points a page (under every per-page cap), three pages: over the 10 million of the document.
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0 0 1 1 re n\n", 900_000)));
        Assert.Equal(Standard, ImportMessage(Scanned(Page("", content, pages: 3))));
    }

    [Fact]
    public void ShownCharactersOfAllPagesTogetherAreCapped()
    {
        // 1.1 million invisible characters a page, five pages: over the 5 million of the document.
        var content = Latin1("BT 3 Tr (" + new string('A', 1_100_000) + ") Tj ET");
        Assert.Equal(Standard, ImportMessage(Scanned(Page("", content, pages: 5))));
    }

    [Fact]
    public void AFormDrawnManyTimesIsDecodedOnce()
    {
        // 600 KB of white space packed into a few hundred bytes: one decode fits the file's budget (about 1 MB here), ten would not.
        var form = Stream("/Type /XObject /Subtype /Form /Filter /FlateDecode", Deflated(new byte[600_000].Select(_ => (byte)' ').ToArray()));
        var objects = Page("/XObject << /F 5 0 R >>", Latin1(string.Concat(Enumerable.Repeat("/F Do\n", 10))));
        objects.Add(form);
        Assert.Equal(PdfScoreImport.NoTabStaff, ImportMessage(Scanned(objects)));
    }

    [Fact]
    public void ATextCodedPictureIsDecodedOncePerStream()
    {
        var objects = Page("", Latin1(""));
        objects.Add(Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /Filter [/ASCIIHexDecode /DCTDecode]", Latin1("FFD8FF>")));
        var doc = PdfDocument.Open(Scanned(objects), new ImportContext());
        var stream = Assert.IsType<PdfStream>(doc.Resolve(new PdfRef(5, 0)));
        var first = doc.TextPicture(stream, ascii85: false);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, first);
        Assert.Same(first, doc.TextPicture(stream, ascii85: false));
    }

    [Fact]
    public void ARawPictureWhoseRowsWouldInflatePastTheCapIsRefused()
    {
        // 100 megapixels of 16-bit CMYK is 800 MB of rows, over the 512 MB a picture may inflate.
        var objects = Page("/XObject << /Im 5 0 R >>", Latin1("q 600 0 0 800 0 0 cm /Im Do Q"));
        objects.Add(Stream("/Type /XObject /Subtype /Image /Width 10000 /Height 10000 /BitsPerComponent 16 /ColorSpace /DeviceCMYK", new byte[16]));
        Assert.Equal(PdfScoreImport.TooManyPixels, ImportMessage(Scanned(objects)));
    }

    [Fact]
    public void PaintedPagesShareOnePixelBudget()
    {
        var decoder = new CountingDecoder { Size = (100, 100) };
        var context = new ImportContext { Pictures = decoder };
        context.PicturePixelsLeft = 15_000;   // one 10,000-pixel picture fits, a second does not
        var set = new PdfPageSet();
        var pictures = new[] { PdfImageRef.ForFile(Png, ".png") };
        Assert.NotNull(VectorPainter.Paint(new PdfPage { Area = 1 }, set, context, pictures));
        Assert.Equal(PdfScoreImport.TooManyPixels, Assert.Throws<InvalidDataException>(() => VectorPainter.Paint(new PdfPage { Area = 1 }, set, context, pictures)).Message);
    }

    /// <summary>A PNG signature and nothing else: enough for the kind check (the decoders here are fakes).</summary>
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };

    /// <summary>A 1x1 24-bit BMP, a format SKCodec would sniff and decode.</summary>
    private static byte[] Bmp()
    {
        var bmp = new byte[58];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(58).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(1).CopyTo(bmp, 18);
        BitConverter.GetBytes(1).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
        return bmp;
    }

    [Fact]
    public void TheNativeDecoderReadsOnlyJpegPngAndGif()
    {
        Assert.Null(PdfImageRef.KindOf(Bmp()));
        Assert.Equal("png", PdfImageRef.KindOf(Png));
        Assert.Equal("jpeg", PdfImageRef.KindOf(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
        Assert.Equal("gif", PdfImageRef.KindOf("GIF89a"u8));
        Assert.Null(new SkiaPictureDecoder().Decode(Bmp(), 1_000, 5_000));
    }

    [Fact]
    public void APictureFileMustHoldTheKindItsNameSays()
    {
        var decoder = new CountingDecoder();
        var ex = Assert.Throws<InvalidDataException>(() => PdfScoreImport.ReadPicture(Png, "scan.jpg", new ImportContext { Pictures = decoder }));
        Assert.Equal(PdfImageRef.WrongKind, ex.Message);
        Assert.Equal(0, decoder.Calls);
    }

    [Fact]
    public void ADctStreamThatIsNoJpegNeverReachesTheDecoder()
    {
        var decoder = new CountingDecoder();
        var objects = Page("/XObject << /Im 5 0 R >>", Latin1("q 600 0 0 800 0 0 cm /Im Do Q"));
        objects.Add(Stream("/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace /DeviceGray /Filter /DCTDecode", Bmp()));
        ImportMessage(Scanned(objects), new ImportContext { Pictures = decoder });
        Assert.Equal(0, decoder.Calls);
    }

    [Fact]
    public void AVeryWidePictureShrinksToAtLeastOneRow()
    {
        var decoder = new CountingDecoder { Size = (20_000, 3) };
        long budget = 1_000_000_000;
        var image = PdfImageRef.ForFile(Png, ".png").Unturned(decoder, ref budget, new ImportContext());
        Assert.NotNull(image);
        Assert.Equal((5_000, 1), (image!.Width, image.Height));
    }
}
