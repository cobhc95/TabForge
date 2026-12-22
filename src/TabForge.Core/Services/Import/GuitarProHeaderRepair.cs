using System.Buffers.Binary;

namespace TabForge.Services.Import;

// Owns: the score-information strings at the top of a Guitar Pro 3-5 file (title ... instructions, then the notice lines), rewritten
// before alphaTab reads them when alphaTab would misread them.
// Does not own: the header signature check (GuitarProPreParse).
// Tests: no dedicated test class.
/// <summary>
/// Guitar Pro 3-5 store each header string as a 4-byte block size, then a length byte, then the text. Guitar Pro reads the block size and
/// the length separately, so files exist whose two disagree: a line longer than 255 characters (the length byte has wrapped) or a block
/// padded past its text. alphaTab reads only as far as the length byte says and is then out of step with the file, which ends in an error
/// much later in the file. alphaTab also refuses a notice of more than 1,000 lines, which Guitar Pro has written (tens of thousands of
/// repeated or empty lines). This rewrites the header so each block holds exactly its text, cut to 255 characters where it was longer, and
/// keeps the first 1,000 notice lines. Everything after the header is copied unchanged. A file that does not need it is returned as is.
/// </summary>
internal static class GuitarProHeaderRepair
{
    private const int MaxLineBytes = 255;
    /// <summary>alphaTab's limit on notice lines.</summary>
    private const int MaxNoticeLines = 1_000;
    private const int HeaderStart = 31;   // the length byte and the 30-byte "FICHIER GUITAR PRO vX.YY" field

    /// <summary>The repaired bytes, or <paramref name="data"/> itself when nothing needs repair or the header cannot be followed (then alphaTab gives its own answer).</summary>
    internal static byte[] Repair(byte[] data, out string? notice)
    {
        notice = null;
        if (data.Length < HeaderStart + 4 || !data.AsSpan(1, 20).SequenceEqual("FICHIER GUITAR PRO v"u8) || data[21] is < (byte)'3' or > (byte)'5')
            return data;
        var strings = data[21] == (byte)'5' ? 9 : 8;   // Guitar Pro 5 adds the music author

        var at = HeaderStart;
        var fields = new List<(int Start, int Length)>();
        var needed = false;
        var shortened = 0;
        for (var i = 0; i < strings; i++)
            if (!ReadString(ref at)) return data;
        if (at + 4 > data.Length) return data;
        var lines = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at, 4));
        at += 4;
        if (lines < 0 || lines > (data.Length - at) / 5) return data;   // each line takes at least 5 bytes
        var keptLines = Math.Min(lines, MaxNoticeLines);
        var noticeStart = fields.Count;
        for (var i = 0; i < lines; i++)
            if (!ReadString(ref at, i < keptLines)) return data;
        if (lines > keptLines) needed = true;
        if (!needed) return data;

        using var output = new MemoryStream(data.Length);
        output.Write(data, 0, HeaderStart);
        for (var i = 0; i < noticeStart; i++) Write(fields[i]);
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(count, keptLines);
        output.Write(count);
        for (var i = 0; i < keptLines; i++) Write(fields[noticeStart + i]);
        output.Write(data, at, data.Length - at);

        var parts = new List<string>();
        if (shortened > 0) parts.Add($"{shortened:N0} header {(shortened == 1 ? "line" : "lines")} longer than 255 characters {(shortened == 1 ? "was" : "were")} cut to 255");
        if (lines > keptLines) parts.Add($"the notice was cut from {lines:N0} to {keptLines:N0} lines");
        notice = parts.Count == 0 ? null : string.Join("; ", parts);
        return output.ToArray();

        // One block: its size, a length byte, then the text. The text is the length byte's count, or the whole block when the text is longer than a byte can say.
        bool ReadString(ref int position, bool keep = true)
        {
            if (position + 4 > data.Length) return false;
            var block = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position, 4));
            if (block < 1 || block > data.Length - position - 4) return false;
            var lengthByte = data[position + 4];
            var length = block - 1 > MaxLineBytes ? block - 1 : Math.Min(lengthByte, block - 1);
            if (length != block - 1 || lengthByte != length) needed = true;
            if (!keep) { position += 4 + block; return true; }   // a notice line past the kept ones: checked, not stored
            if (length > MaxLineBytes) { shortened++; length = MaxLineBytes; }
            fields.Add((position + 5, length));
            position += 4 + block;
            return true;
        }

        void Write((int Start, int Length) field)
        {
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, field.Length + 1);
            output.Write(size);
            output.WriteByte((byte)field.Length);
            output.Write(data, field.Start, field.Length);
        }
    }
}
