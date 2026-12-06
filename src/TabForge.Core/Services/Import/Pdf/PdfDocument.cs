using System.Text;
using TabForge.Services.Files;

namespace TabForge.Services.Import;

/// <summary>A stream object: its dictionary and where its raw bytes lie in the file (or in a decoded object stream).</summary>
internal sealed record PdfStream(Dictionary<string, object?> Dict, byte[] Source, int Start, int Length);

// Owns: the PDF file structure: the cross-reference table or stream (with its /Prev chain), the scan for "N G obj" when that is broken,
//   object streams, reference resolution with a cycle guard, encryption refusal and the bounded stream decoding (PdfFilters).
// Does not own: page content (PdfContent) or the score reading (PdfTabLayout, PdfScoreImport).
// Tests: PdfImportTests.
/// <summary>Random access to the objects of one PDF held in memory. Never follows actions, links or external files: it only resolves objects on request.</summary>
internal sealed class PdfDocument
{
    public const string Standard = "This score file is invalid, truncated, or unsupported.";
    public const string Unsupported = "This PDF uses a structure TabForge cannot read yet (unsupported PDF structure).";
    public const string PasswordProtected = "This PDF is password-protected.";

    private readonly byte[] _data;
    private readonly ImportContext _context;
    private readonly Dictionary<int, (byte Type, int A, int B)> _xref = new();
    private readonly Dictionary<int, object?> _cache = new();
    private readonly HashSet<int> _loading = new();
    private readonly Dictionary<int, (PdfLexer Lexer, Dictionary<int, int> Offsets)> _objectStreams = new();
    private Dictionary<int, int>? _scanned;
    private readonly Dictionary<PdfStream, byte[]?> _textPictures = new(ReferenceEqualityComparer.Instance);
    /// <summary>Object loads nested in one another (an object stream or a stream's /Length loads another object); a hostile chain stops at MaxDepth.</summary>
    private int _depth;
    /// <summary>Set once a chain went too deep: that refusal is passed on, never taken for a mere unreadable /Length.</summary>
    private bool _hostile;
    private const int MaxDepth = 32;

    private PdfDocument(byte[] data, ImportContext context)
    {
        _data = data;
        _context = context;
        Filters = new PdfFilters(data.LongLength);
    }

    public static InvalidDataException Bad() => new(Standard);

    public Dictionary<string, object?> Trailer { get; private set; } = new(StringComparer.Ordinal);
    public PdfFilters Filters { get; }
    /// <summary>The lock held by work that reads the document while pages are painted in parallel (Type 3 glyphs).</summary>
    public object Sync { get; } = new();

    /// <summary>Reads the structure of <paramref name="data"/>; throws the standard message when it is not a PDF, and refuses encrypted files.</summary>
    public static PdfDocument Open(byte[] data, ImportContext context)
    {
        if (data.AsSpan(0, Math.Min(data.Length, 1024)).IndexOf("%PDF-"u8) < 0) throw Bad();
        var doc = new PdfDocument(data, context);
        try { doc.ReadXrefChain(); }
        catch (InvalidDataException) { doc._xref.Clear(); doc.Trailer = new(StringComparer.Ordinal); }
        if (doc._xref.Count == 0 || doc.Trailer.GetValueOrDefault("Root") is not PdfRef) doc.ScanAll();
        if (doc.Trailer.ContainsKey("Encrypt")) throw new InvalidDataException(PasswordProtected);
        return doc;
    }

    /// <summary>The object an indirect reference points to (direct values come back unchanged); a reference cycle is refused.</summary>
    public object? Resolve(object? value)
    {
        for (var hops = 0; value is PdfRef reference; hops++)
        {
            if (hops > 32) throw Bad();
            value = Get(reference.Num);
        }
        return value;
    }

    public Dictionary<string, object?>? Dict(object? value) => Resolve(value) switch
    {
        Dictionary<string, object?> d => d,
        PdfStream s => s.Dict,
        _ => null,
    };

    public double Number(object? value, double fallback = 0) => Resolve(value) is double d && double.IsFinite(d) ? d : fallback;

    /// <summary>The decoded bytes of a stream (bounded; see <see cref="PdfFilters"/>).</summary>
    public byte[] Decode(PdfStream stream) => Filters.Decode(this, stream);

    /// <summary>A picture stored as ASCII85 or hex text turned back into bytes, once per stream (pages may draw it again) and counted against
    /// the document's budget; null when the text holds other characters.</summary>
    public byte[]? TextPicture(PdfStream stream, bool ascii85)
    {
        if (_textPictures.TryGetValue(stream, out var known)) return known;
        var text = stream.Source.AsSpan(stream.Start, stream.Length);
        var bytes = ascii85 ? PdfImageRef.Ascii85(text) : PdfImageRef.Hex(text);
        if (bytes is not null) Filters.Charge(bytes.Length);
        return _textPictures[stream] = bytes;
    }

    private object? Get(int num)
    {
        if (_cache.TryGetValue(num, out var cached)) return cached;
        if (_depth >= MaxDepth) { _hostile = true; throw Bad(); }
        if (!_loading.Add(num)) throw Bad();   // a stream length that refers back to its own object
        _depth++;
        try
        {
            object? value = null;
            if (_xref.TryGetValue(num, out var entry) && entry.Type == 2) value = FromObjectStream(entry.A, entry.B, num);
            else if (entry.Type == 1 && TryParseAt(entry.A, num, out var direct)) value = direct;
            else if (Scanned().TryGetValue(num, out var offset) && TryParseAt(offset, num, out var found)) value = found;
            if (_cache.Count >= InputLimits.MaxPdfObjects) throw Bad();
            _cache[num] = value;
            return value;
        }
        finally { _loading.Remove(num); _depth--; }
    }

    /// <summary>"N G obj value [stream ... endstream]" at <paramref name="offset"/>; false when another object (or none) is there.</summary>
    private bool TryParseAt(int offset, int num, out object? value)
    {
        value = null;
        if (offset < 0 || offset >= _data.Length) return false;
        var lexer = new PdfLexer(_data, offset, _data.Length, refs: false);
        if (!IsObjectHeader(lexer, num)) return false;
        lexer = new PdfLexer(_data, lexer.Pos, _data.Length, refs: true);
        value = lexer.Read();
        if (value is Dictionary<string, object?> dict && lexer.More() && lexer.At("stream")) value = StreamAt(dict, lexer.Pos + 6);
        return true;
    }

    /// <summary>True when "num G obj" is at the lexer; a wrong cross-reference offset can point anywhere, so a token error there is just a miss.</summary>
    private static bool IsObjectHeader(PdfLexer lexer, int num)
    {
        try { return lexer.Read() is double n && (int)n == num && lexer.Read() is double && lexer.Read() is PdfOp { Name: "obj" }; }
        catch (InvalidDataException) { return false; }
    }

    /// <summary>The stream body after the "stream" keyword: /Length is used only when "endstream" really follows it, else the data decides.</summary>
    private PdfStream StreamAt(Dictionary<string, object?> dict, int pos)
    {
        if (pos < _data.Length && _data[pos] == 13) pos++;
        if (pos < _data.Length && _data[pos] == 10) pos++;
        double declared;
        try { declared = Number(dict.GetValueOrDefault("Length"), -1); }
        catch (InvalidDataException) when (!_hostile) { declared = -1; }   // a length that refers back to its own object: the data decides
        if (declared >= 0 && pos + declared <= _data.Length)
        {
            var after = new PdfLexer(_data, pos + (int)declared, _data.Length, refs: false);
            if (after.More() && after.At("endstream")) return new PdfStream(dict, _data, pos, (int)declared);
        }
        var end = _data.AsSpan(pos).IndexOf("endstream"u8);
        if (end < 0) throw Bad();   // truncated inside a stream
        var length = end;
        if (length > 0 && _data[pos + length - 1] == 10) length--;
        if (length > 0 && _data[pos + length - 1] == 13) length--;
        return new PdfStream(dict, _data, pos, length);
    }

    private object? FromObjectStream(int streamNum, int index, int num)
    {
        if (!_objectStreams.TryGetValue(streamNum, out var objects))
        {
            // An object stream never lies inside another one: a chain of them is hostile nesting.
            if (_xref.TryGetValue(streamNum, out var own) && own.Type == 2) { _hostile = true; throw Bad(); }
            if (Get(streamNum) is not PdfStream stream || stream.Source != _data) return null;
            var bytes = Decode(stream);
            var count = (int)Math.Clamp(Number(stream.Dict.GetValueOrDefault("N")), 0, InputLimits.MaxPdfObjects);
            var first = (int)Math.Clamp(Number(stream.Dict.GetValueOrDefault("First")), 0, bytes.Length);
            var header = new PdfLexer(bytes, 0, first, refs: false);
            var offsets = new Dictionary<int, int>();
            for (var i = 0; i < count && header.More(); i++)
            {
                if (header.Read() is not double n || header.Read() is not double o) throw Bad();
                offsets.TryAdd((int)n, first + (int)Math.Clamp(o, 0, bytes.Length - first));
            }
            objects = (new PdfLexer(bytes, 0, bytes.Length, refs: true), offsets);
            _objectStreams[streamNum] = objects;
        }
        _ = index;   // the header names each object, which is more robust than the index
        if (!objects.Offsets.TryGetValue(num, out var at)) return null;
        objects.Lexer.Pos = at;
        return objects.Lexer.Read();
    }

    // ---------- cross-reference ----------

    private void ReadXrefChain()
    {
        var tail = _data.AsSpan(Math.Max(0, _data.Length - 2048));
        var at = tail.LastIndexOf("startxref"u8);
        if (at < 0) throw Bad();
        var lexer = new PdfLexer(_data, _data.Length - tail.Length + at + 9, _data.Length, refs: false);
        var offset = lexer.Read() is double o ? (int)o : -1;
        var seen = new HashSet<int>();
        var first = true;
        while (offset >= 0 && offset < _data.Length && seen.Add(offset) && seen.Count <= 64)
        {
            _context.Check();
            var trailer = ReadXrefSection(offset);
            if (first) { Trailer = trailer; first = false; }
            else if (trailer.ContainsKey("Encrypt")) Trailer["Encrypt"] = trailer["Encrypt"];
            if (trailer.GetValueOrDefault("XRefStm") is double hybrid && seen.Add((int)hybrid)) ReadXrefSection((int)hybrid);
            offset = trailer.GetValueOrDefault("Prev") is double prev ? (int)prev : -1;
        }
    }

    /// <summary>One section: a classic table plus its trailer, or a cross-reference stream (its dictionary is the trailer). Newer sections win.</summary>
    private Dictionary<string, object?> ReadXrefSection(int offset)
    {
        var lexer = new PdfLexer(_data, offset, _data.Length, refs: true);
        if (!lexer.More()) throw Bad();
        if (lexer.At("xref"))
        {
            lexer.Pos += 4;
            while (lexer.More() && !lexer.At("trailer"))
            {
                if (lexer.Read() is not double start || lexer.Read() is not double count || start < 0 || count < 0) throw Bad();
                if (_xref.Count + count > InputLimits.MaxPdfObjects) throw Bad();
                for (var i = 0; i < (int)count; i++)
                {
                    if (lexer.Read() is not double entryOffset || lexer.Read() is not double gen || lexer.Read() is not PdfOp kind) throw Bad();
                    _xref.TryAdd((int)start + i, kind.Name == "n" ? ((byte)1, (int)entryOffset, (int)gen) : ((byte)0, 0, 0));
                }
            }
            lexer.Pos += 7;
            return lexer.Read() as Dictionary<string, object?> ?? throw Bad();
        }
        var num = lexer.Read() is double n ? (int)n : -1;
        if (num < 0 || !TryParseAt(offset, num, out var value) || value is not PdfStream stream) throw Bad();
        ReadXrefStream(stream);
        return stream.Dict;
    }

    private void ReadXrefStream(PdfStream stream)
    {
        var widths = (Resolve(stream.Dict.GetValueOrDefault("W")) as List<object?>)?.Select(w => (int)Number(w)).ToArray();
        if (widths is not { Length: 3 } || widths.Any(w => w is < 0 or > 8)) throw Bad();
        var size = (int)Number(stream.Dict.GetValueOrDefault("Size"));
        var index = (Resolve(stream.Dict.GetValueOrDefault("Index")) as List<object?>)?.Select(v => (int)Number(v)).ToArray() ?? new[] { 0, size };
        var bytes = Decode(stream);
        var row = widths.Sum();
        if (row == 0) throw Bad();
        var pos = 0;
        for (var pair = 0; pair + 1 < index.Length; pair += 2)
        {
            if (index[pair + 1] < 0 || _xref.Count + index[pair + 1] > InputLimits.MaxPdfObjects) throw Bad();
            for (var i = 0; i < index[pair + 1] && pos + row <= bytes.Length; i++, pos += row)
            {
                var type = widths[0] == 0 ? 1 : Field(bytes, pos, widths[0]);
                var a = Field(bytes, pos + widths[0], widths[1]);
                var b = Field(bytes, pos + widths[0] + widths[1], widths[2]);
                _xref.TryAdd(index[pair] + i, type is 1 or 2 ? ((byte)type, (int)Math.Min(a, int.MaxValue), (int)Math.Min(b, int.MaxValue)) : ((byte)0, 0, 0));
            }
        }
    }

    private static long Field(byte[] bytes, int pos, int width)
    {
        long value = 0;
        for (var i = 0; i < width; i++) value = (value << 8) | bytes[pos + i];
        return value;
    }

    // ---------- fallback scan ----------

    /// <summary>Object number to offset of every "N G obj" in the file (the last one of a number wins, as an incremental update would).</summary>
    private Dictionary<int, int> Scanned()
    {
        if (_scanned is not null) return _scanned;
        _scanned = new Dictionary<int, int>();
        var span = _data.AsSpan();
        var hits = 0;
        for (var at = span.IndexOf("obj"u8); at >= 0; )
        {
            if ((++hits & 4095) == 0) _context.Check();
            if (ObjectStart(at) is { } start && _scanned.Count < InputLimits.MaxPdfObjects) _scanned[start.Num] = start.Offset;
            var next = span[(at + 3)..].IndexOf("obj"u8);
            at = next < 0 ? -1 : at + 3 + next;
        }
        return _scanned;
    }

    /// <summary>The "N G" before an "obj" keyword at <paramref name="at"/>, or null.</summary>
    private (int Num, int Offset)? ObjectStart(int at)
    {
        if (at + 3 < _data.Length && !PdfLexer.IsWhite(_data[at + 3]) && !PdfLexer.IsDelimiter(_data[at + 3])) return null;
        var p = at - 1;
        if (p < 0 || !PdfLexer.IsWhite(_data[p])) return null;
        while (p >= 0 && PdfLexer.IsWhite(_data[p])) p--;
        var genEnd = p;
        while (p >= 0 && _data[p] is >= (byte)'0' and <= (byte)'9') p--;
        if (p == genEnd || p < 0 || !PdfLexer.IsWhite(_data[p])) return null;
        while (p >= 0 && PdfLexer.IsWhite(_data[p])) p--;
        var numEnd = p;
        while (p >= 0 && _data[p] is >= (byte)'0' and <= (byte)'9' && numEnd - p < 9) p--;
        if (p == numEnd) return null;
        var num = int.Parse(Encoding.Latin1.GetString(_data, p + 1, numEnd - p), System.Globalization.CultureInfo.InvariantCulture);
        return (num, p + 1);
    }

    /// <summary>Rebuilds the object table from a scan; the trailer is the last "trailer" dictionary, else the catalogue is looked up.</summary>
    private void ScanAll()
    {
        _xref.Clear();
        foreach (var (num, offset) in Scanned()) _xref[num] = (1, offset, 0);
        for (var at = _data.AsSpan().LastIndexOf("trailer"u8); at >= 0; at = _data.AsSpan(0, at).LastIndexOf("trailer"u8))
        {
            var lexer = new PdfLexer(_data, at + 7, _data.Length, refs: true);
            if (lexer.More() && lexer.Read() is Dictionary<string, object?> trailer && trailer.GetValueOrDefault("Root") is PdfRef)
            {
                Trailer = trailer;
                return;
            }
        }
        // No trailer: the catalogue (also one inside an object stream) names the pages.
        foreach (var num in _xref.Keys.ToList())
        {
            _context.Check();
            if (Get(num) is PdfStream { } objStm && objStm.Dict.GetValueOrDefault("Type") is PdfName { Value: "ObjStm" })
                foreach (var inner in ObjectStreamNumbers(num)) _xref.TryAdd(inner, (2, num, 0));
        }
        foreach (var num in _xref.Keys.ToList())
        {
            if (Dict(Get(num)) is not { } dict) continue;
            if (dict.GetValueOrDefault("Type") is PdfName { Value: "Catalog" }) Trailer.TryAdd("Root", new PdfRef(num, 0));
            if (dict.ContainsKey("Encrypt")) Trailer["Encrypt"] = dict["Encrypt"];
        }
        if (!Trailer.ContainsKey("Root")) throw Bad();
    }

    private IEnumerable<int> ObjectStreamNumbers(int streamNum)
    {
        _ = FromObjectStream(streamNum, 0, -1);
        return _objectStreams.TryGetValue(streamNum, out var objects) ? objects.Offsets.Keys.ToList() : Enumerable.Empty<int>();
    }
}
