using System.Text;

namespace TabForge.Services.Import;

/// <summary>An indirect reference (<c>12 0 R</c>).</summary>
internal readonly record struct PdfRef(int Num, int Gen);
/// <summary>A name (<c>/Font</c>), its #xx escapes decoded, without the slash.</summary>
internal readonly record struct PdfName(string Value);
/// <summary>A bare keyword: a content operator, <c>obj</c>, <c>stream</c>, or the closing <c>]</c> / <c>&gt;&gt;</c> of an array or dictionary.</summary>
internal readonly record struct PdfOp(string Name);

// Owns: reading PDF tokens and objects (numbers, strings, names, arrays, dictionaries, references) from a byte range, with a nesting cap.
// Does not own: where objects live in the file (PdfDocument) or what content operators do (PdfContent).
// Tests: PdfImportTests.
/// <summary>The PDF tokenizer and object parser shared by the file structure and the content streams. Malformed input throws <see cref="PdfDocument.Bad"/>.</summary>
internal sealed class PdfLexer
{
    private const int MaxDepth = 64;
    private const int MaxArray = 1_000_000;
    private readonly byte[] _data;
    private readonly int _end;
    private readonly bool _refs;

    public PdfLexer(byte[] data, int start, int end, bool refs)
    {
        _data = data;
        Pos = start;
        _end = end;
        _refs = refs;
    }

    public int Pos { get; set; }

    public static bool IsWhite(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;
    public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    /// <summary>Skips white space and comments; false at the end of the range.</summary>
    public bool More()
    {
        while (Pos < _end)
        {
            var b = _data[Pos];
            if (IsWhite(b)) Pos++;
            else if (b == '%') { while (Pos < _end && _data[Pos] is not (10 or 13)) Pos++; }
            else return true;
        }
        return false;
    }

    /// <summary>The next object, or a <see cref="PdfOp"/> for a keyword (true, false and null become their values).</summary>
    public object? Read(int depth = 0)
    {
        if (!More()) throw PdfDocument.Bad();
        var b = _data[Pos];
        switch (b)
        {
            case (byte)'/': return ReadName();
            case (byte)'(': return ReadLiteral();
            case (byte)'[': Pos++; return ReadArray(depth + 1);
            case (byte)']': Pos++; return new PdfOp("]");
            case (byte)'<':
                if (Pos + 1 < _end && _data[Pos + 1] == '<') { Pos += 2; return ReadDictionary(depth + 1); }
                return ReadHex();
            case (byte)'>':
                if (Pos + 1 < _end && _data[Pos + 1] == '>') { Pos += 2; return new PdfOp(">>"); }
                throw PdfDocument.Bad();
            case (byte)'{' or (byte)'}' or (byte)')': Pos++; return new PdfOp(((char)b).ToString());
        }
        if (b is (byte)'+' or (byte)'-' or (byte)'.' || b is >= (byte)'0' and <= (byte)'9') return ReadNumber();
        var start = Pos;
        while (Pos < _end && !IsWhite(_data[Pos]) && !IsDelimiter(_data[Pos])) Pos++;
        var word = Encoding.Latin1.GetString(_data, start, Math.Min(Pos - start, 64));
        return word switch { "true" => true, "false" => false, "null" => null, _ => new PdfOp(word) };
    }

    /// <summary>True when the bytes at the position spell <paramref name="word"/> followed by a delimiter, white space or the end.</summary>
    public bool At(string word)
    {
        if (Pos + word.Length > _end) return false;
        for (var i = 0; i < word.Length; i++) if (_data[Pos + i] != word[i]) return false;
        return Pos + word.Length == _end || IsWhite(_data[Pos + word.Length]) || IsDelimiter(_data[Pos + word.Length]);
    }

    private List<object?> ReadArray(int depth)
    {
        if (depth > MaxDepth) throw PdfDocument.Bad();
        var list = new List<object?>();
        while (true)
        {
            var item = Read(depth);
            if (item is PdfOp { Name: "]" }) return list;
            if (item is PdfOp { Name: ">>" } || list.Count >= MaxArray) throw PdfDocument.Bad();
            list.Add(item);
        }
    }

    private Dictionary<string, object?> ReadDictionary(int depth)
    {
        if (depth > MaxDepth) throw PdfDocument.Bad();
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        while (true)
        {
            var key = Read(depth);
            if (key is PdfOp { Name: ">>" }) return dict;
            if (key is not PdfName name || dict.Count >= MaxArray) throw PdfDocument.Bad();
            var value = Read(depth);
            if (value is PdfOp { Name: ">>" }) return dict;   // a key without a value ends a sloppy dictionary
            dict[name.Value] = value;
        }
    }

    private object ReadNumber()
    {
        var start = Pos;
        var integral = true;
        if (_data[Pos] is (byte)'+' or (byte)'-') Pos++;
        while (Pos < _end && (_data[Pos] is >= (byte)'0' and <= (byte)'9' || _data[Pos] == '.'))
        {
            if (_data[Pos] == '.') integral = false;
            Pos++;
        }
        var text = Encoding.Latin1.GetString(_data, start, Math.Min(Pos - start, 40));
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
            value = 0;   // "-" or "." alone: readers treat it as zero
        if (_refs && integral && value is >= 0 and <= int.MaxValue && TryReference((int)value) is { } reference) return reference;
        return value;
    }

    /// <summary>After an integer: "G R" makes it a reference; otherwise the position is left unchanged.</summary>
    private PdfRef? TryReference(int number)
    {
        var save = Pos;
        if (More() && _data[Pos] is >= (byte)'0' and <= (byte)'9')
        {
            var start = Pos;
            while (Pos < _end && _data[Pos] is >= (byte)'0' and <= (byte)'9' && Pos - start < 9) Pos++;
            var gen = int.Parse(Encoding.Latin1.GetString(_data, start, Pos - start), System.Globalization.CultureInfo.InvariantCulture);
            if (Pos < _end && IsWhite(_data[Pos]) && More() && _data[Pos] == 'R' && (Pos + 1 == _end || IsWhite(_data[Pos + 1]) || IsDelimiter(_data[Pos + 1])))
            {
                Pos++;
                return new PdfRef(number, gen);
            }
        }
        Pos = save;
        return null;
    }

    private PdfName ReadName()
    {
        Pos++;
        var bytes = new List<byte>(16);
        while (Pos < _end && !IsWhite(_data[Pos]) && !IsDelimiter(_data[Pos]))
        {
            var b = _data[Pos++];
            if (b == '#' && Pos + 1 < _end && Hex(_data[Pos]) >= 0 && Hex(_data[Pos + 1]) >= 0)
            {
                b = (byte)(Hex(_data[Pos]) * 16 + Hex(_data[Pos + 1]));
                Pos += 2;
            }
            if (bytes.Count < 256) bytes.Add(b);
        }
        return new PdfName(Encoding.Latin1.GetString(bytes.ToArray()));
    }

    private static int Hex(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };

    private byte[] ReadHex()
    {
        Pos++;
        var bytes = new List<byte>();
        var high = -1;
        while (true)
        {
            if (Pos >= _end) throw PdfDocument.Bad();
            var b = _data[Pos++];
            if (b == '>') break;
            var v = Hex(b);
            if (v < 0) { if (IsWhite(b)) continue; throw PdfDocument.Bad(); }
            if (high < 0) high = v;
            else { bytes.Add((byte)(high * 16 + v)); high = -1; }
        }
        if (high >= 0) bytes.Add((byte)(high * 16));
        return bytes.ToArray();
    }

    private byte[] ReadLiteral()
    {
        Pos++;
        var bytes = new List<byte>();
        var nesting = 1;
        while (true)
        {
            if (Pos >= _end) throw PdfDocument.Bad();
            var b = _data[Pos++];
            if (b == '(') nesting++;
            else if (b == ')' && --nesting == 0) return bytes.ToArray();
            else if (b == '\\')
            {
                if (Pos >= _end) throw PdfDocument.Bad();
                b = _data[Pos++];
                switch (b)
                {
                    case (byte)'n': b = 10; break;
                    case (byte)'r': b = 13; break;
                    case (byte)'t': b = 9; break;
                    case (byte)'b': b = 8; break;
                    case (byte)'f': b = 12; break;
                    case 13: if (Pos < _end && _data[Pos] == 10) Pos++; continue;   // a line continuation adds nothing
                    case 10: continue;
                    case >= (byte)'0' and <= (byte)'7':
                        var value = b - '0';
                        for (var i = 0; i < 2 && Pos < _end && _data[Pos] is >= (byte)'0' and <= (byte)'7'; i++) value = value * 8 + (_data[Pos++] - '0');
                        b = (byte)value;
                        break;
                }
            }
            bytes.Add(b);
        }
    }

    /// <summary>Inline image data (after its ID operator): skipped up to the EI that ends it.</summary>
    public void SkipInlineImage()
    {
        Pos++;   // the one white-space byte after ID
        while (Pos + 1 < _end)
        {
            if (_data[Pos] == 'E' && _data[Pos + 1] == 'I' && IsWhite(_data[Pos - 1]) && (Pos + 2 == _end || IsWhite(_data[Pos + 2])))
            {
                Pos += 2;
                return;
            }
            Pos++;
        }
        Pos = _end;
    }
}
