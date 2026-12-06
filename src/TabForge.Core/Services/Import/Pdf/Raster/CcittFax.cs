namespace TabForge.Services.Import;

// Owns: decoding CCITT fax data (a PDF's CCITTFaxDecode filter, as scanners and bitmap fonts store black-and-white pictures): Group 3
//   one-dimensional (K = 0), Group 3 mixed (K > 0) and Group 4 (K < 0) rows, with EOL and fill bits skipped, byte-aligned rows and the
//   end-of-block mark; a damaged row ends the picture, keeping the rows read so far. Bounded by the declared size.
// Does not own: what the bits mean on the page (PdfImageRef: BlackIs1, Decode, masks) or reading the picture (RasterPageReader).
// Tests: CcittFaxTests.
/// <summary>A CCITT Group 3 or Group 4 decoder: each pixel comes out 1 for black, 0 for white.</summary>
internal sealed class CcittFax
{
    private readonly byte[] _data;
    private readonly int _columns, _k;
    private readonly bool _align;
    private long _bit;
    private readonly long _bits;
    private readonly Dictionary<int, int> _white, _black;

    private CcittFax(byte[] data, int columns, int k, bool align)
    {
        (_data, _columns, _k, _align) = (data, columns, k, align);
        _bits = 8L * data.Length;
        _white = Table(WhiteCodes());
        _black = Table(BlackCodes());
        foreach (var (key, run) in Table(SharedMakeup())) { _white[key] = run; _black[key] = run; }
    }

    /// <summary>The pixels (1 black, 0 white, row by row) of <paramref name="columns"/> by at most <paramref name="rows"/> (0: until the data or
    /// its end-of-block mark ends, at most <paramref name="maxRows"/>); null when not one row could be read or the size is over
    /// <paramref name="maxPixels"/>. <paramref name="check"/> (the import's budget) runs every 256 rows.</summary>
    public static byte[]? Decode(byte[] data, int columns, int rows, int k, bool byteAlign, int maxRows, out int rowsRead, long maxPixels = MaxPixels,
        Action? check = null)
    {
        rowsRead = 0;
        if (columns is < 1 or > 65_536 || data.Length == 0) return null;
        var limit = rows > 0 ? Math.Min(rows, maxRows) : maxRows;
        if (limit < 1 || (long)limit * columns > Math.Min(maxPixels, MaxPixels)) return null;
        var decoder = new CcittFax(data, columns, k, byteAlign);
        var pixels = new byte[(long)limit * columns];
        var reference = new byte[columns];
        var row = new byte[columns];
        for (; rowsRead < limit; rowsRead++)
        {
            if ((rowsRead & 255) == 0) check?.Invoke();
            Array.Clear(row);
            if (!decoder.Row(reference, row)) break;
            Array.Copy(row, 0, pixels, (long)rowsRead * columns, columns);
            (reference, row) = (row, reference);
        }
        if (rowsRead == 0) return null;
        if (rowsRead < limit) Array.Resize(ref pixels, rowsRead * columns);
        return pixels;
    }

    private const long MaxPixels = 100_000_000;

    /// <summary>Decodes one row into <paramref name="row"/>; false at the end of the data, an end-of-block mark or a code that is not valid.</summary>
    private bool Row(byte[] reference, byte[] row)
    {
        if (_align && _k < 0) _bit = (_bit + 7) & ~7L;
        bool twoDimensional;
        if (_k < 0) twoDimensional = true;
        else
        {
            SkipEndOfLine();
            if (_bit >= _bits) return false;
            twoDimensional = _k > 0 && Bit() == 0;
        }
        try { return twoDimensional ? TwoDimensional(reference, row) : OneDimensional(row); }
        catch (InvalidDataException ex)
        {
            Log.Trace.Error(Log.Trace.Import, "CCITT picture: " + ex.Message);
            return false;
        }
    }

    /// <summary>Skips fill bits and an EOL (at least eleven zeros and a one) if one comes next.</summary>
    private void SkipEndOfLine()
    {
        if (_align) _bit = (_bit + 7) & ~7L;
        var at = _bit;
        var zeros = 0;
        while (at < _bits && BitAt(at) == 0) { zeros++; at++; }
        if (zeros >= 11 && at < _bits) _bit = at + 1;
    }

    private int BitAt(long at) => _data[at >> 3] >> (7 - (int)(at & 7)) & 1;

    private int Bit()
    {
        if (_bit >= _bits) throw new InvalidDataException("data ends inside a row");
        return BitAt(_bit++);
    }

    private bool OneDimensional(byte[] row)
    {
        int x = 0, colour = 0;
        while (x < _columns)
        {
            var run = Run(colour);
            Fill(row, x, x + run, colour);
            x += run;
            colour ^= 1;
        }
        return true;
    }

    private bool TwoDimensional(byte[] reference, byte[] row)
    {
        int a0 = -1, colour = 0;
        while (a0 < _columns)
        {
            var mode = Mode();
            if (mode == EndOfBlock) return false;
            var (b1, b2) = Changes(reference, a0, colour);
            switch (mode)
            {
                case Pass:
                    Fill(row, Math.Max(a0, 0), b2, colour);
                    a0 = b2;
                    break;
                case Horizontal:
                    {
                        var start = Math.Max(a0, 0);
                        var a1 = Math.Min(_columns, start + Run(colour));
                        var a2 = Math.Min(_columns, a1 + Run(colour ^ 1));
                        Fill(row, start, a1, colour);
                        Fill(row, a1, a2, colour ^ 1);
                        a0 = a2;
                        if (a0 >= _columns) return true;
                        break;
                    }
                default:
                    {
                        var a1 = Math.Clamp(b1 + mode, 0, _columns);
                        if (a1 < Math.Max(a0, 0)) throw new InvalidDataException("vertical code runs backwards");
                        Fill(row, Math.Max(a0, 0), a1, colour);
                        a0 = a1;
                        colour ^= 1;
                        break;
                    }
            }
        }
        return true;
    }

    private const int Pass = 100, Horizontal = 101, EndOfBlock = 102;

    /// <summary>The next two-dimensional mode: a vertical offset (-3 to 3), <see cref="Pass"/>, <see cref="Horizontal"/> or <see cref="EndOfBlock"/>.</summary>
    private int Mode()
    {
        if (Bit() == 1) return 0;                                   // 1
        if (Bit() == 1) return Bit() == 1 ? 1 : -1;                  // 011, 010
        if (Bit() == 1) return Horizontal;                           // 001
        if (Bit() == 1) return Pass;                                 // 0001
        if (Bit() == 1) return Bit() == 1 ? 2 : -2;                  // 000011, 000010
        if (Bit() == 1) return Bit() == 1 ? 3 : -3;                  // 0000011, 0000010
        if (Bit() == 1) throw new InvalidDataException("uncompressed mode is not supported");
        return EndOfBlock;                                           // 0000000: an EOL or the end-of-block mark
    }

    /// <summary>b1 (the first change on the reference row right of a0 to the colour opposite a0's) and b2 (the change after it).</summary>
    private (int B1, int B2) Changes(byte[] reference, int a0, int colour)
    {
        var x = a0 + 1;
        // Move to a change into the opposite colour: a pixel of that colour whose left neighbour differs (the row starts after white).
        while (x < _columns && !(reference[x] != colour && (x == 0 ? 0 : reference[x - 1]) == colour)) x++;
        var b1 = x;
        var c = colour ^ 1;
        x = b1 + 1;
        while (x < _columns && reference[x] == c) x++;
        return (b1, Math.Min(x, _columns));
    }

    private void Fill(byte[] row, int from, int to, int colour)
    {
        if (colour == 0) return;
        for (var x = Math.Max(0, from); x < Math.Min(to, _columns); x++) row[x] = 1;
    }

    /// <summary>A run length of one colour: makeup codes, then a terminating code.</summary>
    private int Run(int colour)
    {
        var table = colour == 0 ? _white : _black;
        var total = 0;
        while (true)
        {
            var code = 0;
            var found = -1;
            for (var length = 1; length <= 13 && found < 0; length++)
            {
                code = code << 1 | Bit();
                if (length >= 2 && table.TryGetValue(length << 16 | code, out var run)) found = run;
            }
            if (found < 0) throw new InvalidDataException("not a run code");
            total += found;
            if (total > _columns) throw new InvalidDataException("run past the row");
            if (found < 64) return total;
        }
    }

    private static Dictionary<int, int> Table(string codes)
    {
        var table = new Dictionary<int, int>();
        foreach (var entry in codes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':');
            var bits = parts[1];
            table[bits.Length << 16 | Convert.ToInt32(bits, 2)] = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        }
        return table;
    }

    // The ITU-T T.4 run-length codes, "run:bits": terminating codes 0-63, then makeup codes.
    private static string WhiteCodes() =>
        "0:00110101 1:000111 2:0111 3:1000 4:1011 5:1100 6:1110 7:1111 8:10011 9:10100 10:00111 11:01000 12:001000 13:000011 14:110100 "
        + "15:110101 16:101010 17:101011 18:0100111 19:0001100 20:0001000 21:0010111 22:0000011 23:0000100 24:0101000 25:0101011 26:0010011 "
        + "27:0100100 28:0011000 29:00000010 30:00000011 31:00011010 32:00011011 33:00010010 34:00010011 35:00010100 36:00010101 37:00010110 "
        + "38:00010111 39:00101000 40:00101001 41:00101010 42:00101011 43:00101100 44:00101101 45:00000100 46:00000101 47:00001010 48:00001011 "
        + "49:01010010 50:01010011 51:01010100 52:01010101 53:00100100 54:00100101 55:01011000 56:01011001 57:01011010 58:01011011 59:01001010 "
        + "60:01001011 61:00110010 62:00110011 63:00110100 "
        + "64:11011 128:10010 192:010111 256:0110111 320:00110110 384:00110111 448:01100100 512:01100101 576:01101000 640:01100111 704:011001100 "
        + "768:011001101 832:011010010 896:011010011 960:011010100 1024:011010101 1088:011010110 1152:011010111 1216:011011000 1280:011011001 "
        + "1344:011011010 1408:011011011 1472:010011000 1536:010011001 1600:010011010 1664:011000 1728:010011011";

    private static string BlackCodes() =>
        "0:0000110111 1:010 2:11 3:10 4:011 5:0011 6:0010 7:00011 8:000101 9:000100 10:0000100 11:0000101 12:0000111 13:00000100 14:00000111 "
        + "15:000011000 16:0000010111 17:0000011000 18:0000001000 19:00001100111 20:00001101000 21:00001101100 22:00000110111 23:00000101000 "
        + "24:00000010111 25:00000011000 26:000011001010 27:000011001011 28:000011001100 29:000011001101 30:000001101000 31:000001101001 "
        + "32:000001101010 33:000001101011 34:000011010010 35:000011010011 36:000011010100 37:000011010101 38:000011010110 39:000011010111 "
        + "40:000001101100 41:000001101101 42:000011011010 43:000011011011 44:000001010100 45:000001010101 46:000001010110 47:000001010111 "
        + "48:000001100100 49:000001100101 50:000001010010 51:000001010011 52:000000100100 53:000000110111 54:000000111000 55:000000100111 "
        + "56:000000101000 57:000001011000 58:000001011001 59:000000101011 60:000000101100 61:000001011010 62:000001100110 63:000001100111 "
        + "64:0000001111 128:000011001000 192:000011001001 256:000001011011 320:000000110011 384:000000110100 448:000000110101 512:0000001101100 "
        + "576:0000001101101 640:0000001001010 704:0000001001011 768:0000001001100 832:0000001001101 896:0000001110010 960:0000001110011 "
        + "1024:0000001110100 1088:0000001110101 1152:0000001110110 1216:0000001110111 1280:0000001010010 1344:0000001010011 1408:0000001010100 "
        + "1472:0000001010101 1536:0000001011010 1600:0000001011011 1664:0000001100100 1728:0000001100101";

    private static string SharedMakeup() =>
        "1792:00000001000 1856:00000001100 1920:00000001101 1984:000000010010 2048:000000010011 2112:000000010100 2176:000000010101 "
        + "2240:000000010110 2304:000000010111 2368:000000011100 2432:000000011101 2496:000000011110 2560:000000011111";
}
