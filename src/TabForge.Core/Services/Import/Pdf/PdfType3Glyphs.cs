using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TabForge.Services.Import;

// Owns: the bitmap glyphs of a Type 3 font (as TeX and other bitmap-font programs write music and text): each CharProc's one inline
//   image (uncompressed, Flate or CCITT fax, an image mask or 1-bit grey) and the matrix that places it in glyph space, cached per code.
// Does not own: glyphs drawn with paths (not read), the font dictionary (PdfContent.Text) or painting (VectorPainter).
// Tests: VectorPainterTests.
/// <summary>The pictures a Type 3 font's glyphs are drawn with, for painting a page that sets its music in such a font.</summary>
internal sealed class PdfType3Glyphs
{
    private const int MaxSide = 2_000, MaxCached = 2_048;
    private readonly PdfDocument _doc;
    private readonly Dictionary<string, object?> _procs;
    private readonly PdfContent.Matrix _fontMatrix;
    private readonly Dictionary<int, (GreyImage Image, PdfContent.Matrix Place)?> _cache = new();

    private PdfType3Glyphs(PdfDocument doc, Dictionary<string, object?> procs, PdfContent.Matrix fontMatrix) =>
        (_doc, _procs, _fontMatrix) = (doc, procs, fontMatrix);

    /// <summary>The glyphs of a Type 3 font dictionary, or null when it has no CharProcs.</summary>
    public static PdfType3Glyphs? Read(PdfDocument doc, Dictionary<string, object?> font)
    {
        if (doc.Dict(font.GetValueOrDefault("CharProcs")) is not { } procs) return null;
        var matrix = new PdfContent.Matrix(0.001, 0, 0, 0.001, 0, 0);
        if (doc.Resolve(font.GetValueOrDefault("FontMatrix")) is List<object?> { Count: 6 } m)
            matrix = new PdfContent.Matrix(doc.Number(m[0]), doc.Number(m[1]), doc.Number(m[2]), doc.Number(m[3]), doc.Number(m[4]), doc.Number(m[5]));
        return new PdfType3Glyphs(doc, procs, matrix);
    }

    /// <summary>The picture of the glyph named <paramref name="name"/> and the matrix mapping its unit square into text space (one unit = the font
    /// size), or null when the glyph is not a single picture.</summary>
    public (GreyImage Image, PdfContent.Matrix Place)? Glyph(int code, string? name)
    {
        if (name is null) return null;
        lock (_doc.Sync)   // the document is not thread-safe: every Type 3 font of it reads its glyphs under this one lock
        {
            if (_cache.TryGetValue(code, out var known)) return known;
            (GreyImage, PdfContent.Matrix)? glyph = null;
            try { glyph = _doc.Resolve(_procs.GetValueOrDefault(name)) is PdfStream stream ? Picture(_doc.Decode(stream)) : null; }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or IndexOutOfRangeException or ArgumentException or RegexMatchTimeoutException)
            {
                Log.Trace.Error(Log.Trace.Import, "PDF Type 3 glyph: " + ex.Message);
            }
            if (_cache.Count < MaxCached) _cache[code] = glyph;
            return glyph;
        }
    }

    /// <summary>The one inline image of a glyph procedure ("w 0 llx lly urx ury d1  a b c d e f cm  BI ... ID data EI") placed by its cm.</summary>
    private (GreyImage, PdfContent.Matrix)? Picture(byte[] proc)
    {
        var begin = IndexOf(proc, "BI", 0);
        var id = begin < 0 ? -1 : IndexOf(proc, "ID", begin + 2);
        if (id < 0) return null;
        var head = Encoding.Latin1.GetString(proc, 0, begin);
        var dict = Encoding.Latin1.GetString(proc, begin + 2, id - begin - 2);
        var dataStart = id + 3;
        var end = LastIndexOf(proc, "EI");
        if (end <= dataStart) return null;
        var dataEnd = end;
        while (dataEnd > dataStart && proc[dataEnd - 1] is (byte)'\n' or (byte)'\r' or (byte)' ') dataEnd--;
        var data = proc.AsSpan(dataStart, dataEnd - dataStart).ToArray();

        var cm = Regex.Match(head, @"(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+cm", RegexOptions.None, TimeSpan.FromSeconds(1));
        var place = cm.Success
            ? new PdfContent.Matrix(Num(cm.Groups[1].Value), Num(cm.Groups[2].Value), Num(cm.Groups[3].Value), Num(cm.Groups[4].Value), Num(cm.Groups[5].Value), Num(cm.Groups[6].Value))
            : PdfContent.Matrix.Identity;
        int width = Int(dict, "W|Width"), height = Int(dict, "H|Height"), bits = Int(dict, "BPC|BitsPerComponent", 1);
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide || bits != 1) return null;
        var invert = Regex.IsMatch(dict, @"/(D|Decode)\s*\[\s*1\s+0\s*\]", RegexOptions.None, TimeSpan.FromSeconds(1));
        var filter = Regex.Match(dict, @"/(F|Filter)\s*/(\w+)", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[2].Value;
        byte[] samples;   // one per pixel: the sample value 0 or 1
        if (filter is "CCF" or "CCITTFaxDecode")
        {
            var blackIs1 = Regex.IsMatch(dict, @"/BlackIs1\s+true", RegexOptions.None, TimeSpan.FromSeconds(1));
            var k = Int(dict, "K", 0);
            // A glyph is at most MaxSide square: a /Columns far wider is refused before anything is allocated.
            var bitsOut = CcittFax.Decode(data, Int(dict, "Columns", 1728), Int(dict, "Rows", height), k, false, height, out var rows, (long)MaxSide * MaxSide);
            if (bitsOut is null) return null;
            var columns = Int(dict, "Columns", 1728);
            samples = new byte[width * height];
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < Math.Min(width, columns); x++) samples[y * width + x] = (byte)(bitsOut[y * columns + x] == 1 == blackIs1 ? 1 : 0);
            for (var i = rows * width; i < samples.Length; i++) samples[i] = (byte)(blackIs1 ? 0 : 1);   // rows not reached are white
        }
        else if (filter.Length == 0) samples = Unpacked(data, width, height);
        else return null;
        var pixels = new byte[width * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var sample = samples[i] ^ (invert ? 1 : 0);
            // A mask paints where the sample is 0; a 1-bit grey picture is black where it is 0.
            pixels[i] = (byte)(sample == 0 ? 0 : 255);
        }
        return (new GreyImage(width, height, pixels), place.Times(_fontMatrix));
    }

    private static byte[] Unpacked(byte[] data, int width, int height)
    {
        var rowBytes = (width + 7) / 8;
        var samples = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = y * rowBytes + x / 8;
                samples[y * width + x] = (byte)(at < data.Length ? data[at] >> (7 - x % 8) & 1 : 1);
            }
        return samples;
    }

    private static double Num(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static int Int(string dict, string keys, int fallback = 0)
    {
        var match = Regex.Match(dict, @"/(" + keys + @")\s+(-?\d+)", RegexOptions.None, TimeSpan.FromSeconds(1));
        return match.Success && int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static int IndexOf(byte[] data, string word, int from)
    {
        for (var i = Math.Max(0, from); i + word.Length <= data.Length; i++)
            if (data[i] == word[0] && data[i + 1] == word[1] && (i == 0 || IsSpace(data[i - 1])) && (i + 2 >= data.Length || IsSpace(data[i + 2]))) return i;
        return -1;
    }

    private static int LastIndexOf(byte[] data, string word)
    {
        for (var i = data.Length - 2; i > 0; i--)
            if (data[i] == word[0] && data[i + 1] == word[1] && IsSpace(data[i - 1]) && (i + 2 >= data.Length || IsSpace(data[i + 2]))) return i;
        return -1;
    }

    private static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t' or (byte)'\f' or 0;
}
