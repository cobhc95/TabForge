using System.IO.Compression;
using TabForge.Services.Files;

namespace TabForge.Services.Import;

// Owns: decoding PDF streams: FlateDecode inflated in chunks under a per-stream cap, a running cap for the whole file (inflated bytes,
//   unfiltered copies and the page pictures' bytes, see Charge) and a ratio cap against the file size, and the PNG predictors
//   cross-reference streams use. Any other filter is refused as an unsupported structure.
// Does not own: finding streams (PdfDocument).
// Tests: PdfImportTests.
/// <summary>The stream decoder of one PDF import; it counts every inflated byte of the file against its budget.</summary>
internal sealed class PdfFilters
{
    private long _left;

    public PdfFilters(long fileBytes) =>
        _left = Math.Min(InputLimits.MaxPdfInflatedBytes, fileBytes * InputLimits.MaxPdfInflateRatio + 1024 * 1024);

    /// <summary>Counts <paramref name="bytes"/> made from the file against its budget; throws the standard error once it is spent. Thread-safe
    /// (page pictures are decoded in parallel).</summary>
    public void Charge(long bytes)
    {
        if (Interlocked.Add(ref _left, -bytes) < 0) throw PdfDocument.Bad();
    }

    public byte[] Decode(PdfDocument doc, PdfStream stream)
    {
        var filters = doc.Resolve(stream.Dict.GetValueOrDefault("Filter")) switch
        {
            PdfName single => new List<object?> { single },
            List<object?> list => list,
            _ => new List<object?>(),
        };
        if (filters.Count == 0) Charge(stream.Length);   // an unfiltered copy costs as much as an inflated one
        var data = stream.Source.AsSpan(stream.Start, stream.Length).ToArray();
        var parms = doc.Resolve(stream.Dict.GetValueOrDefault("DecodeParms") ?? stream.Dict.GetValueOrDefault("DP"));
        for (var i = 0; i < filters.Count; i++)
        {
            if (doc.Resolve(filters[i]) is not PdfName { Value: "FlateDecode" or "Fl" }) throw new InvalidDataException(PdfDocument.Unsupported);
            data = Inflate(data);
            var parm = doc.Dict(parms is List<object?> perFilter ? (i < perFilter.Count ? perFilter[i] : null) : parms);
            var predictor = (int)doc.Number(parm?.GetValueOrDefault("Predictor"), 1);
            if (predictor >= 10 && parm is not null)
                data = Png(data, (int)doc.Number(parm.GetValueOrDefault("Columns"), 1), (int)doc.Number(parm.GetValueOrDefault("Colors"), 1),
                    (int)doc.Number(parm.GetValueOrDefault("BitsPerComponent"), 8));
            else if (predictor != 1) throw new InvalidDataException(PdfDocument.Unsupported);
        }
        return data;
    }

    /// <summary>zlib or raw deflate; a damaged tail keeps what was inflated before it, as PDF readers do.</summary>
    private byte[] Inflate(byte[] data)
    {
        var zlib = data.Length >= 2 && (data[0] & 0x0F) == 8 && ((data[0] << 8) | data[1]) % 31 == 0;
        using var source = new MemoryStream(data, writable: false);
        using Stream inflater = zlib ? new ZLibStream(source, CompressionMode.Decompress) : new DeflateStream(source, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            int read;
            try { read = inflater.Read(chunk, 0, chunk.Length); }
            catch (InvalidDataException) when (output.Length > 0) { break; }
            catch (InvalidDataException ex) { throw new InvalidDataException(PdfDocument.Standard, ex); }
            if (read == 0) break;
            if (output.Length + read > InputLimits.MaxPdfStreamBytes) throw PdfDocument.Bad();
            Charge(read);
            output.Write(chunk, 0, read);
        }
        return output.ToArray();
    }

    private static byte[] Png(byte[] data, int columns, int colors, int bits)
    {
        if (columns is < 1 or > 1 << 20 || colors is < 1 or > 32 || bits is not (1 or 2 or 4 or 8 or 16)) throw PdfDocument.Bad();
        var rowLength = (columns * colors * bits + 7) / 8;
        var bpp = Math.Max(1, colors * bits / 8);
        var rows = data.Length / (rowLength + 1);
        var output = new byte[rows * rowLength];
        for (var r = 0; r < rows; r++)
        {
            var type = data[r * (rowLength + 1)];
            var src = r * (rowLength + 1) + 1;
            var dst = r * rowLength;
            for (var i = 0; i < rowLength; i++)
            {
                int left = i >= bpp ? output[dst + i - bpp] : 0;
                int up = r > 0 ? output[dst - rowLength + i] : 0;
                int upLeft = r > 0 && i >= bpp ? output[dst - rowLength + i - bpp] : 0;
                var raw = data[src + i];
                output[dst + i] = type switch
                {
                    1 => (byte)(raw + left),
                    2 => (byte)(raw + up),
                    3 => (byte)(raw + (left + up) / 2),
                    4 => (byte)(raw + Paeth(left, up, upLeft)),
                    _ => raw,
                };
            }
        }
        return output;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
