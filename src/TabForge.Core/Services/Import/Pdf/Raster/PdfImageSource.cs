using System.IO.Compression;
using TabForge.Services.Files;

namespace TabForge.Services.Import;

/// <summary>A decoded page picture: one grey byte per pixel (0 black, 255 white), rows top first.</summary>
internal sealed record GreyImage(int Width, int Height, byte[] Pixels);

/// <summary>
/// Decodes compressed pictures (JPEG inside a PDF, PNG and JPEG files) to grey for the picture reader. The app passes one through
/// <see cref="ImportContext.Pictures"/>; it must read the size from the header and refuse a picture over <c>maxPixels</c> before decoding.
/// </summary>
internal interface IPictureDecoder
{
    /// <summary>The picture scaled down so its long side is at most <paramref name="maxLongSide"/>, or null when it cannot be read or is too large.</summary>
    GreyImage? Decode(ReadOnlySpan<byte> data, long maxPixels, int maxLongSide);
}

// Owns: one page picture of a PDF (or a picture file): what its dictionary says (size, colours, filters), its decoding to grey with its
//   own pixel budget (FlateDecode rows converted as they inflate, exactly the declared size; DCT through the IPictureDecoder seam), and
//   turning it upright from its placement and the page's /Rotate.
// Does not own: finding pictures on a page (PdfContent) or reading them (RasterPageReader).
// Tests: PdfRasterImportTests.
/// <summary>A picture painted on a page. Its dictionary is read when the page is read (the document is not thread-safe); decoding needs only these values.</summary>
internal sealed class PdfImageRef
{
    /// <summary>Pictures whose long side is larger are scaled down (box average) before they are read.</summary>
    public const int MaxLongSide = 5_000;
    public const string Refused = "This PDF stores its page pictures in a format TabForge cannot read yet (JBIG2).";

    private enum Colour { Grey, Rgb, Cmyk }

    private byte[] _source = Array.Empty<byte>();
    private int _start, _length, _width, _height, _bits = 8, _components = 1;
    private Colour _colour;
    private byte[]? _table;   // grey per sample value for one-component pictures (palette, mask, Decode array folded in)
    private bool _flate, _dct, _png, _file, _jpx;
    private Func<GreyImage?>? _paint;
    private (int K, int Columns, int Rows, bool BlackIs1, bool Align)? _ccitt;   // CCITTFaxDecode parameters
    private PdfFilters? _budget;   // the document's byte budget the picture's inflated bytes count against (none for a picture file)
    private string? _fileKind;
    /// <summary>The most bytes the rows of one FlateDecode or uncompressed picture may hold.</summary>
    private const long MaxRawBytes = 512L * 1024 * 1024;

    private (bool Swap, bool FlipX, bool FlipY) _turn;

    /// <summary>The part of the page the picture covers, in square points.</summary>
    public double Area { get; private init; }
    /// <summary>Where the picture is drawn: the matrix that maps its unit square onto the page (identity for a picture file).</summary>
    public PdfContent.Matrix Where => _where;
    private PdfContent.Matrix _where = PdfContent.Matrix.Identity;
    /// <summary>Why the picture cannot be decoded (an unsupported filter, no decoder), or null.</summary>
    public string? Refusal { get; private set; }

    /// <summary>Image objects in a PDF's bytes ("/Image" as a whole name), at most <see cref="InputLimits.MaxPdfPages"/>: an estimate of its page pictures.</summary>
    public static int Count(ReadOnlySpan<byte> pdf)
    {
        var count = 0;
        for (var at = pdf.IndexOf("/Image"u8); at >= 0 && count < InputLimits.MaxPdfPages; at = pdf.IndexOf("/Image"u8))
        {
            pdf = pdf[(at + 6)..];
            if (pdf.Length == 0 || pdf[0] is (byte)' ' or (byte)'/' or (byte)'>' or (byte)'\r' or (byte)'\n' or (byte)'\t') count++;
        }
        return count;
    }

    /// <summary>A picture file (PNG, JPEG or GIF) read whole through the decoder; its bytes must be of the kind its <paramref name="extension"/> names
    /// (null: any of the three).</summary>
    public static PdfImageRef ForFile(byte[] raw, string? extension = null) =>
        new() { _source = raw, _length = raw.Length, _file = true, Area = 1, _fileKind = extension is null ? null : KindOfExtension(extension) };

    /// <summary>The picture kind (jpeg, png or gif) the bytes start with, or null: the only formats handed to the native decoder.</summary>
    internal static string? KindOf(ReadOnlySpan<byte> data) =>
        data.StartsWith(Jpeg) ? "jpeg" : data.StartsWith(Png) ? "png" : data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8) ? "gif" : null;

    private static string KindOfExtension(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "png",
        ".gif" => "gif",
        ".jpg" or ".jpeg" => "jpeg",
        _ => "none",
    };

    private static ReadOnlySpan<byte> Jpeg => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    public const string WrongKind = "This picture file's contents do not match its name (a .png, .jpg or .gif file must hold that kind of picture).";

    /// <summary>A picture made when it is decoded (a vector page painted by VectorPainter), covering <paramref name="area"/> square points.</summary>
    public static PdfImageRef ForPainting(Func<GreyImage?> paint, double area) => new() { _paint = paint, Area = area };

    /// <summary>The picture of an image XObject drawn under <paramref name="ctm"/> on a page turned by <paramref name="rotate"/> degrees, or null when its dictionary is unusable.</summary>
    public static PdfImageRef? Describe(PdfDocument doc, PdfStream stream, PdfContent.Matrix ctm, int rotate)
    {
        var d = stream.Dict;
        var image = new PdfImageRef
        {
            _source = stream.Source, _start = stream.Start, _length = stream.Length, Area = Math.Abs(ctm.A * ctm.D - ctm.B * ctm.C), _where = ctm, _budget = doc.Filters,
            _width = (int)doc.Number(d.GetValueOrDefault("Width") ?? d.GetValueOrDefault("W")),
            _height = (int)doc.Number(d.GetValueOrDefault("Height") ?? d.GetValueOrDefault("H")),
        };
        if (image._width < 1 || image._height < 1) return null;
        if ((long)image._width * image._height > InputLimits.MaxPdfImagePixels) { image.Refusal = PdfScoreImport.TooManyPixels; return image; }
        var filters = doc.Resolve(d.GetValueOrDefault("Filter") ?? d.GetValueOrDefault("F")) switch
        {
            PdfName one => new List<object?> { one },
            List<object?> many => new List<object?>(many),   // a copy: the first filter is taken off below, the document's array stays
            _ => new List<object?>(),
        };
        // A picture written as text first (ASCII85 or hex, as Photoshop saves a JPEG): turned back into bytes, then read as usual.
        var text = filters.Count > 1 ? (doc.Resolve(filters[0]) as PdfName?)?.Value : null;
        if (text is "ASCII85Decode" or "A85" or "ASCIIHexDecode" or "AHx")
        {
            var bytes = doc.TextPicture(stream, text is "ASCII85Decode" or "A85");
            if (bytes is null) { image.Refusal = Refused; return image; }
            (image._source, image._start, image._length) = (bytes, 0, bytes.Length);
            filters.RemoveAt(0);
        }
        for (var i = 0; i < filters.Count; i++)
        {
            var name = (doc.Resolve(filters[i]) as PdfName?)?.Value;
            if (name is "FlateDecode" or "Fl" && i == 0) image._flate = true;
            else if (name is "DCTDecode" or "DCT" && i == filters.Count - 1) image._dct = true;
            else if (name is "JPXDecode" && i == filters.Count - 1) image._jpx = true;
            else if (name is "CCITTFaxDecode" or "CCF" && i == filters.Count - 1) image._ccitt = (0, 1728, 0, false, false);
            else { image.Refusal = Refused; return image; }
        }
        var parms = doc.Dict(doc.Resolve(d.GetValueOrDefault("DecodeParms") ?? d.GetValueOrDefault("DP")) is List<object?> { Count: > 0 } list ? list[0] : d.GetValueOrDefault("DecodeParms"));
        var predictor = (int)doc.Number(parms?.GetValueOrDefault("Predictor"), 1);
        image._png = image._flate && predictor >= 10 && image._ccitt is null;
        if (image._flate && image._ccitt is null && predictor is not (1 or >= 10)) { image.Refusal = Refused; return image; }
        image._turn = Turn(ctm, rotate);
        if (image._dct || image._jpx) return image;
        if (image._ccitt is not null)
            image._ccitt = ((int)doc.Number(parms?.GetValueOrDefault("K")), (int)doc.Number(parms?.GetValueOrDefault("Columns"), 1728),
                (int)doc.Number(parms?.GetValueOrDefault("Rows")), doc.Resolve(parms?.GetValueOrDefault("BlackIs1")) is true,
                doc.Resolve(parms?.GetValueOrDefault("EncodedByteAlign")) is true);
        var mask = doc.Resolve(d.GetValueOrDefault("ImageMask") ?? d.GetValueOrDefault("IM")) is true;
        image._bits = mask ? 1 : (int)doc.Number(d.GetValueOrDefault("BitsPerComponent") ?? d.GetValueOrDefault("BPC"), 8);
        if (image._bits is not (1 or 2 or 4 or 8 or 16)) return null;
        var decode = doc.Resolve(d.GetValueOrDefault("Decode") ?? d.GetValueOrDefault("D")) is List<object?> { Count: >= 2 } dec && doc.Number(dec[0]) > doc.Number(dec[1]);
        if (mask) { image._table = Table(1, v => v == (decode ? 1 : 0) ? 0 : 255); return image; }
        return ColourSpace(doc, image, doc.Resolve(d.GetValueOrDefault("ColorSpace") ?? d.GetValueOrDefault("CS")), decode) ? image : null;
    }

    /// <summary>Reads the colour space: grey, RGB, CMYK (directly or as ICCBased by its component count), Indexed over one of those, or a Separation.</summary>
    private static bool ColourSpace(PdfDocument doc, PdfImageRef image, object? space, bool invert)
    {
        var levels = 1 << Math.Min(image._bits, 8);
        int Scale(int v) => image._bits == 16 ? v : v * 255 / (levels - 1);
        switch (Base(doc, space))
        {
            case 1: image._table = Table(image._bits, v => invert ? 255 - Scale(v) : Scale(v)); return true;
            case 3 when image._bits >= 8: image._colour = Colour.Rgb; image._components = 3; return true;
            case 4 when image._bits >= 8: image._colour = Colour.Cmyk; image._components = 4; return true;
            case -1 when doc.Resolve(space) is List<object?> { Count: >= 2 } separation && separation[0] is PdfName { Value: "Separation" or "DeviceN" }:
                image._table = Table(image._bits, v => invert ? Scale(v) : 255 - Scale(v));   // tint 1 is full ink
                return true;
            case -1 when doc.Resolve(space) is List<object?> { Count: 4 } indexed && indexed[0] is PdfName { Value: "Indexed" or "I" }:
                var baseComponents = Base(doc, indexed[1]);
                var lookup = doc.Resolve(indexed[3]) switch { byte[] bytes => bytes, PdfStream s => doc.Decode(s), _ => null };
                if (baseComponents is not (1 or 3 or 4) || lookup is null || image._bits > 8) return false;
                image._table = Table(image._bits, v =>
                {
                    var at = v * baseComponents;
                    if (at + baseComponents > lookup.Length) return 255;
                    return baseComponents switch
                    {
                        1 => lookup[at],
                        3 => Grey(lookup[at], lookup[at + 1], lookup[at + 2]),
                        _ => Grey(255 - Math.Min(255, lookup[at] + lookup[at + 3]), 255 - Math.Min(255, lookup[at + 1] + lookup[at + 3]), 255 - Math.Min(255, lookup[at + 2] + lookup[at + 3])),
                    };
                });
                return true;
            default: return false;
        }
    }

    /// <summary>Components of a device, calibrated or ICC colour space; -1 for any other (array) space.</summary>
    private static int Base(PdfDocument doc, object? space) => doc.Resolve(space) switch
    {
        PdfName { Value: "DeviceGray" or "G" or "CalGray" } => 1,
        PdfName { Value: "DeviceRGB" or "RGB" or "CalRGB" } => 3,
        PdfName { Value: "DeviceCMYK" or "CMYK" } => 4,
        null => 1,
        List<object?> { Count: >= 2 } icc when icc[0] is PdfName { Value: "ICCBased" } => (int)doc.Number(doc.Dict(icc[1])?.GetValueOrDefault("N"), 3),
        List<object?> { Count: >= 1 } cal when cal[0] is PdfName { Value: "CalGray" or "CalRGB" } => cal[0] is PdfName { Value: "CalGray" } ? 1 : 3,
        _ => -1,
    };

    private static byte[] Table(int bits, Func<int, int> grey)
    {
        var table = new byte[1 << Math.Min(bits, 8)];
        for (var v = 0; v < table.Length; v++) table[v] = (byte)Math.Clamp(grey(v), 0, 255);
        return table;
    }

    /// <summary>Grey of a colour: coloured ink counts as dark (the minimum of luma and the inverted saturation), so blue tempo text and
    /// coloured anti-aliasing stay ink while grey staff lines keep their level.</summary>
    public static byte Grey(int r, int g, int b)
    {
        var luma = (r * 77 + g * 150 + b * 29) >> 8;
        var saturation = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        return (byte)Math.Min(luma, 255 - saturation);
    }

    /// <summary>Which way the picture lies on the displayed page: its rows run along the page's x axis (Swap) and either axis runs backwards.</summary>
    private static (bool, bool, bool) Turn(PdfContent.Matrix ctm, int rotate)
    {
        (double X, double Y) across = (ctm.A, ctm.B), up = (ctm.C, ctm.D);
        for (var turns = ((rotate / 90 % 4) + 4) % 4; turns > 0; turns--) { across = (across.Y, -across.X); up = (up.Y, -up.X); }
        if (Math.Abs(across.X) >= Math.Abs(across.Y)) return (false, across.X < 0, up.Y < 0);
        return (true, up.X > 0, across.Y > 0);
    }

    /// <summary>ASCII85 text back to bytes (to its "~>" end; 'z' is four zero bytes); null when it holds other characters.</summary>
    internal static byte[]? Ascii85(ReadOnlySpan<byte> text)
    {
        var output = new List<byte>(text.Length * 4 / 5 + 4);
        var group = new int[5];
        var count = 0;
        foreach (var c in text)
        {
            if (c == '~') break;
            if (c is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or (byte)'\f' or 0) continue;
            if (c == 'z' && count == 0) { output.AddRange(new byte[4]); continue; }
            if (c < '!' || c > 'u') return null;
            group[count++] = c - '!';
            if (count < 5) continue;
            Flush(5);
            count = 0;
        }
        if (count > 1)
        {
            for (var k = count; k < 5; k++) group[k] = 84;
            Flush(count);
        }
        return output.ToArray();

        void Flush(int n)
        {
            long value = 0;
            for (var k = 0; k < 5; k++) value = value * 85 + group[k];
            for (var k = 0; k < n - 1; k++) output.Add((byte)(value >> (24 - 8 * k)));
        }
    }

    /// <summary>Hex text back to bytes (to its '>' end, white space skipped, an odd last digit padded with 0); null on another character.</summary>
    internal static byte[]? Hex(ReadOnlySpan<byte> text)
    {
        var output = new List<byte>(text.Length / 2 + 1);
        var high = -1;
        foreach (var c in text)
        {
            if (c == '>') break;
            int v = c is >= (byte)'0' and <= (byte)'9' ? c - '0' : c is >= (byte)'a' and <= (byte)'f' ? c - 'a' + 10 : c is >= (byte)'A' and <= (byte)'F' ? c - 'A' + 10 : -1;
            if (v < 0)
            {
                if (c is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t' or (byte)'\f' or 0) continue;
                return null;
            }
            if (high < 0) high = v;
            else { output.Add((byte)(high << 4 | v)); high = -1; }
        }
        if (high >= 0) output.Add((byte)(high << 4));
        return output.ToArray();
    }

    /// <summary>The upright grey picture, or null (with <see cref="Refusal"/> set when the format is the reason). Counts its pixels against <paramref name="pixelsLeft"/>.</summary>
    public GreyImage? Decode(IPictureDecoder? decoder, ref long pixelsLeft, ImportContext context)
    {
        if (Refusal is not null) return null;
        if (_paint is not null)
        {
            if (_paint() is not { } painted) return null;
            if (Interlocked.Add(ref pixelsLeft, -(long)painted.Width * painted.Height) < 0) throw new InvalidDataException(PdfScoreImport.TooManyPixels);
            return painted;
        }
        return Unturned(decoder, ref pixelsLeft, context) is { } image ? Upright(image) : null;
    }

    /// <summary>The grey picture as stored (row 0 is the top of its unit square, before the page turns it), or null; counted like <see cref="Decode"/>.</summary>
    public GreyImage? Unturned(IPictureDecoder? decoder, ref long pixelsLeft, ImportContext context)
    {
        if (Refusal is not null || _paint is not null) return null;
        GreyImage? image;
        if (_jpx)
        {
            // JPEG 2000 is decoded here in managed code (JpxDecoder), bounded by the same pixel budget as every other picture.
            ReadOnlySpan<byte> data = _flate ? Inflate(_source.AsSpan(_start, _length).ToArray()) : _source.AsSpan(_start, _length);
            image = JpxDecoder.Decode(data, Math.Min(InputLimits.MaxPdfImagePixels, Volatile.Read(ref pixelsLeft)), MaxLongSide, context.Check);
            if (Interlocked.Add(ref pixelsLeft, -(long)image.Width * image.Height) < 0) throw new InvalidDataException(PdfScoreImport.TooManyPixels);
        }
        else if (_file || _dct)
        {
            if (decoder is null) { Refusal = PdfScoreImport.NoPictureDecoder; return null; }
            ReadOnlySpan<byte> data = _flate ? Inflate(_source.AsSpan(_start, _length).ToArray()) : _source.AsSpan(_start, _length);
            // Only JPEG, PNG and GIF reach the native decoder: a DCT stream must be a JPEG, a picture file the kind its name says.
            var kind = KindOf(data);
            if (_dct ? kind != "jpeg" : kind is null || _fileKind is not null && kind != _fileKind)
            {
                if (_file) Refusal = WrongKind;
                return null;
            }
            image = decoder.Decode(data, Math.Min(InputLimits.MaxPdfImagePixels, Volatile.Read(ref pixelsLeft)), MaxLongSide);
            if (image is null || image.Width < 1 || image.Height < 1 || image.Pixels.Length != image.Width * image.Height) return null;
            if (Interlocked.Add(ref pixelsLeft, -(long)image.Width * image.Height) < 0) throw new InvalidDataException(PdfScoreImport.TooManyPixels);
        }
        else
        {
            // Counted before the pixels are allocated: the declared size is all a FlateDecode picture can become.
            if (Interlocked.Add(ref pixelsLeft, -(long)_width * _height) < 0) throw new InvalidDataException(PdfScoreImport.TooManyPixels);
            image = _ccitt is { } fax ? Fax(fax, context) : Raw(context);
            if (image is null) return null;
        }
        return Shrink(image);
    }

    /// <summary>A CCITT fax picture: black pixels take sample 1 when BlackIs1 is set (else 0), and the sample goes through the grey table
    /// (which holds the mask or the Decode array); rows the data does not reach stay white. Null when no row decodes.</summary>
    private GreyImage? Fax((int K, int Columns, int Rows, bool BlackIs1, bool Align) fax, ImportContext context)
    {
        context.Check();
        var data = _flate ? Inflate(_source.AsSpan(_start, _length).ToArray()) : _source.AsSpan(_start, _length).ToArray();
        var columns = fax.Columns > 0 ? fax.Columns : _width;
        // The pixel budget counted /Width x /Height: rows far wider than that (a hostile /Columns) are refused, the fax default width allowed.
        if (columns > Math.Max(2 * _width, 1728)) return null;
        if (CcittFax.Decode(data, columns, fax.Rows > 0 ? fax.Rows : _height, fax.K, fax.Align, _height, out var rows, check: context.Check) is not { } bits)
            return null;
        var table = _table ?? Table(1, v => v * 255);
        var pixels = new byte[_width * _height];
        Array.Fill(pixels, (byte)255);
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < Math.Min(_width, columns); x++)
                pixels[y * _width + x] = table[bits[(long)y * columns + x] == 1 == fax.BlackIs1 ? 1 : 0];
        return new GreyImage(_width, _height, pixels);
    }

    /// <summary>A FlateDecode (or uncompressed) picture inflated row by row to exactly its declared size; a damaged tail stays white.</summary>
    private GreyImage Raw(ImportContext context)
    {
        var rowLength = ((long)_width * _components * _bits + 7) / 8;
        // Its pixels are already counted against the pixel budget; the rows it inflates are capped here, not against the stream budget
        // (a 52-page picture PDF of TabForge's own export inflates about 1.6 GB of RGB rows, legitimately).
        if (rowLength * _height > MaxRawBytes) throw new InvalidDataException(PdfScoreImport.TooManyPixels);
        var rowBytes = (int)rowLength;
        var pixels = new byte[_width * _height];
        Array.Fill(pixels, (byte)255);
        using var source = new MemoryStream(_source, _start, _length, writable: false);
        var zlib = _length >= 2 && (_source[_start] & 0x0F) == 8 && ((_source[_start] << 8) | _source[_start + 1]) % 31 == 0;
        using Stream input = !_flate ? source : zlib ? new ZLibStream(source, CompressionMode.Decompress) : new DeflateStream(source, CompressionMode.Decompress);
        var row = new byte[rowBytes + (_png ? 1 : 0)];
        var previous = new byte[rowBytes];
        var bpp = Math.Max(1, _components * _bits / 8);
        for (var y = 0; y < _height; y++)
        {
            if ((y & 255) == 0) context.Check();
            if (!Fill(input, row)) break;
            var data = row.AsSpan(_png ? 1 : 0);
            if (_png) Unfilter(row[0], data, previous, bpp);
            GreyRow(data, pixels.AsSpan(y * _width, _width));
            data.CopyTo(previous);
        }
        return new GreyImage(_width, _height, pixels);
    }

    private static bool Fill(Stream input, byte[] row)
    {
        var read = 0;
        try
        {
            while (read < row.Length && input.Read(row, read, row.Length - read) is var n and > 0) read += n;
        }
        catch (InvalidDataException) { return false; }
        return read == row.Length;
    }

    private static void Unfilter(byte type, Span<byte> data, byte[] up, int bpp)
    {
        for (var i = 0; i < data.Length; i++)
        {
            int left = i >= bpp ? data[i - bpp] : 0, above = up[i], corner = i >= bpp ? up[i - bpp] : 0;
            data[i] = type switch
            {
                1 => (byte)(data[i] + left),
                2 => (byte)(data[i] + above),
                3 => (byte)(data[i] + (left + above) / 2),
                4 => (byte)(data[i] + Paeth(left, above, corner)),
                _ => data[i],
            };
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private void GreyRow(ReadOnlySpan<byte> data, Span<byte> grey)
    {
        if (_table is { } table)
        {
            for (var x = 0; x < grey.Length; x++) grey[x] = table[Sample(data, x)];
            return;
        }
        var step = _components * _bits / 8;
        var high = _bits == 16 ? 2 : 1;   // a 16-bit sample keeps its high byte
        for (var x = 0; x < grey.Length; x++)
        {
            var at = x * step;
            int c0 = data[at], c1 = data[at + high], c2 = data[at + 2 * high];
            grey[x] = _colour == Colour.Rgb ? Grey(c0, c1, c2)
                : Grey(255 - Math.Min(255, c0 + data[at + 3 * high]), 255 - Math.Min(255, c1 + data[at + 3 * high]), 255 - Math.Min(255, c2 + data[at + 3 * high]));
        }
    }

    private int Sample(ReadOnlySpan<byte> data, int x) => _bits switch
    {
        8 => data[x],
        16 => data[2 * x],
        _ => (data[x * _bits / 8] >> (8 - _bits - x * _bits % 8)) & ((1 << _bits) - 1),
    };

    /// <summary>The inflated bytes, counted against the document's budget; a damaged tail keeps what came before it.</summary>
    private byte[] Inflate(byte[] data)
    {
        using var source = new MemoryStream(data, writable: false);
        var zlib = data.Length >= 2 && (data[0] & 0x0F) == 8 && ((data[0] << 8) | data[1]) % 31 == 0;
        using Stream inflater = zlib ? new ZLibStream(source, CompressionMode.Decompress) : new DeflateStream(source, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            int read;
            try { read = inflater.Read(chunk, 0, chunk.Length); }
            catch (InvalidDataException) when (output.Length > 0) { break; }   // a damaged tail: the decoder reads what came before it
            if (read == 0) break;
            if (output.Length + read > InputLimits.MaxPdfStreamBytes) throw PdfDocument.Bad();
            _budget?.Charge(read);
            output.Write(chunk, 0, read);
        }
        return output.ToArray();
    }

    /// <summary>A box-averaged copy when the long side is over <see cref="MaxLongSide"/> (very fine scans gain nothing above it); a side shorter
    /// than the factor keeps one pixel, the average of the rows or columns there are.</summary>
    private static GreyImage Shrink(GreyImage image)
    {
        var factor = (Math.Max(image.Width, image.Height) + MaxLongSide - 1) / MaxLongSide;
        if (factor <= 1) return image;
        int w = Math.Max(1, image.Width / factor), h = Math.Max(1, image.Height / factor);
        int high = Math.Min(factor, image.Height), wide = Math.Min(factor, image.Width);
        var pixels = new byte[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < high; dy++)
                    for (var dx = 0; dx < wide; dx++) sum += image.Pixels[(y * factor + dy) * image.Width + x * factor + dx];
                pixels[y * w + x] = (byte)(sum / (high * wide));
            }
        return new GreyImage(w, h, pixels);
    }

    private GreyImage Upright(GreyImage image)
    {
        var (swap, flipX, flipY) = _file ? (false, false, false) : _turn;
        if (!swap && !flipX && !flipY) return image;
        int w = swap ? image.Height : image.Width, h = swap ? image.Width : image.Height;
        var pixels = new byte[w * h];
        for (var sy = 0; sy < image.Height; sy++)
            for (var sx = 0; sx < image.Width; sx++)
            {
                int ox = swap ? sy : sx, oy = swap ? sx : sy;
                if (flipX) ox = w - 1 - ox;
                if (flipY) oy = h - 1 - oy;
                pixels[oy * w + ox] = image.Pixels[sy * image.Width + sx];
            }
        return new GreyImage(w, h, pixels);
    }
}
