using System.Buffers.Binary;

namespace TabForge.Services.Import;

// Owns: the GPX (Guitar Pro 6) container: BCFZ decompression and the BCFS sector table, checked and, when needed, rebuilt before alphaTab reads it.
// Does not own: the declared-size cap (GuitarProPreParse) and the score parse itself (AlphaTabBoundary).
// Tests: none of its own.
/// <summary>
/// alphaTab walks a GPX's BCFS sector table with one cursor that it also uses as the data pointer: after reading a file it continues
/// from the sector after that file's last data block. A file whose data block lies before its own header sends the cursor back to that
/// header, and alphaTab loops on it forever (one CPU core, no exception). Guitar Pro itself does not care where the blocks lie, so such
/// files exist (seen: misc.xml's header in sector 26, its data in sector 25). This reads the table the same way but never lets the cursor
/// move backward; when alphaTab's own walk would not finish, the container is rebuilt as a plain BCFS with every file's blocks in order.
/// </summary>
internal static class GpxContainer
{
    private const int SectorSize = 0x1000;
    private const int FileEntry = 2;
    private const int SizeOffset = 0x8C, BlocksOffset = 0x94;
    private const int MaxBlocksPerHeader = (SectorSize - BlocksOffset) / 4 - 1;   // the list ends with a 0

    private sealed record Entry(byte[] Header, byte[] Content);

    /// <summary>True when <paramref name="data"/> opens with a BCFZ or BCFS signature.</summary>
    internal static bool IsGpx(byte[] data) =>
        data.Length >= 4 && data[0] == (byte)'B' && data[1] == (byte)'C' && data[2] == (byte)'F' && (data[3] == (byte)'Z' || data[3] == (byte)'S');

    /// <summary>
    /// <paramref name="data"/> unchanged when alphaTab can read its sector table, otherwise the same files in a rebuilt BCFS container.
    /// Throws <see cref="InvalidDataException"/> for a container that cannot be read at all.
    /// </summary>
    /// <remarks>The score (score.gpif) also goes through <see cref="GpifRepair"/>; when that changes it, the container is rebuilt with the
    /// repaired score and <paramref name="repairNotice"/> says what changed.</remarks>
    internal static byte[] Prepare(byte[] data, long maxUnpackedBytes, out string? repairNotice)
    {
        repairNotice = null;
        if (!IsGpx(data)) return data;
        var sectors = data[3] == (byte)'Z' ? Decompress(data, maxUnpackedBytes) : data.AsSpan(4).ToArray();
        var entries = ReadEntries(sectors, out var alphaTabFinishes);
        var repaired = false;
        for (var i = 0; i < entries.Count; i++)
        {
            if (!NameOf(entries[i]).Equals("score.gpif", StringComparison.OrdinalIgnoreCase)) continue;
            if (GpifRepair.RepairGpif(entries[i].Content, out var dropped, out var clamped, out var trimmed) is { } score)
            {
                entries[i] = entries[i] with { Content = score };
                repairNotice = GpifRepair.Notice(dropped, clamped, trimmed);
                repaired = true;
            }
            break;
        }
        return alphaTabFinishes && !repaired ? data : Rebuild(entries);
    }

    /// <summary>The file name in a header sector (after the 4-byte type, NUL-terminated within 128 bytes).</summary>
    private static string NameOf(Entry entry)
    {
        var name = entry.Header.AsSpan(4, 0x80);
        var end = name.IndexOf((byte)0);
        return System.Text.Encoding.ASCII.GetString(end < 0 ? name : name[..end]);
    }

    /// <summary>BCFZ: a little-endian unpacked length, then a bit stream of literal runs and back references. Returns the bytes after "BCFS".</summary>
    private static byte[] Decompress(byte[] data, long maxUnpackedBytes)
    {
        if (data.Length < 8) throw new InvalidDataException("This .gpx file is truncated.");
        var expected = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
        if (expected < 0 || expected > maxUnpackedBytes) throw new InvalidDataException("This .gpx file declares an invalid unpacked size, so it was not opened.");
        var output = new byte[expected];
        var length = 0;
        long bit = 8 * 8;
        var totalBits = (long)data.Length * 8;
        // Every step consumes at least one bit, so the loop ends with the input even when the stream is damaged.
        while (length < expected && bit < totalBits)
        {
            if (!TryBits(1, false, out var flag)) break;
            if (flag == 1)
            {
                if (!TryBits(4, false, out var wordSize) || !TryBits(wordSize, true, out var offset) || !TryBits(wordSize, true, out var size)) break;
                var from = length - offset;
                if (from < 0) throw new InvalidDataException("This .gpx file is damaged (a reference before the start of its data).");
                var count = Math.Min(Math.Min(offset, size), expected - length);
                Array.Copy(output, from, output, length, count);   // offset >= count, so source and target never overlap
                length += count;
            }
            else
            {
                if (!TryBits(2, true, out var size)) break;
                for (var i = 0; i < size && length < expected; i++)
                {
                    if (!TryBits(8, false, out var value)) break;
                    output[length++] = (byte)value;
                }
            }
        }
        if (length < 4 || output[0] != (byte)'B' || output[1] != (byte)'C' || output[2] != (byte)'F' || output[3] != (byte)'S')
            throw new InvalidDataException("This .gpx file is damaged (its packed data does not hold a Guitar Pro 6 container).");
        return output.AsSpan(4, length - 4).ToArray();

        bool TryBits(int count, bool reversed, out int value)
        {
            value = 0;
            if (bit + count > totalBits) { bit = totalBits; return false; }
            for (var i = 0; i < count; i++, bit++)
            {
                var b = (data[bit >> 3] >> (7 - (int)(bit & 7))) & 1;
                value = reversed ? value | (b << i) : (value << 1) | b;
            }
            return true;
        }
    }

    /// <summary>
    /// The file entries in table order. <paramref name="alphaTabFinishes"/> is false when alphaTab's walk would revisit a sector
    /// (a data block at or before its header), the case it never leaves.
    /// </summary>
    private static List<Entry> ReadEntries(byte[] sectors, out bool alphaTabFinishes)
    {
        alphaTabFinishes = true;
        var entries = new List<Entry>();
        long copied = 0;   // all entries together can hold no more than the container itself: a crafted table cannot make this grow
        var sectorCount = sectors.Length / SectorSize + (sectors.Length % SectorSize == 0 ? 0 : 1);
        var offset = SectorSize;
        while (offset + 3 < sectors.Length)
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(sectors.AsSpan(offset, 4)) == FileEntry)
            {
                if (offset + SectorSize > sectors.Length) throw Damaged();
                var size = BinaryPrimitives.ReadInt32LittleEndian(sectors.AsSpan(offset + SizeOffset, 4));
                if (size < 0 || size > sectors.Length) throw Damaged();
                var blocks = 0;
                while (blocks <= MaxBlocksPerHeader && BinaryPrimitives.ReadInt32LittleEndian(sectors.AsSpan(offset + BlocksOffset + 4 * blocks, 4)) != 0) blocks++;
                var content = new byte[Math.Min(size, blocks * SectorSize)];
                var written = 0;
                var next = offset + SectorSize;
                for (var i = 0; ; i++)
                {
                    if (i > MaxBlocksPerHeader) throw Damaged();
                    var block = BinaryPrimitives.ReadInt32LittleEndian(sectors.AsSpan(offset + BlocksOffset + 4 * i, 4));
                    if (block == 0) break;
                    if (block < 0 || block >= sectorCount) throw Damaged();
                    var start = block * SectorSize;
                    if (start <= offset) alphaTabFinishes = false;   // alphaTab would continue from here and come back to this header
                    var take = Math.Min(Math.Min(SectorSize, sectors.Length - start), content.Length - written);
                    if (take > 0) { sectors.AsSpan(start, take).CopyTo(content.AsSpan(written)); written += take; }
                    next = Math.Max(next, start + SectorSize);
                }
                copied += written;
                if (copied > sectors.Length) throw Damaged();
                entries.Add(new Entry(sectors.AsSpan(offset, SectorSize).ToArray(), written == size ? content : content.AsSpan(0, written).ToArray()));
                offset = next;   // never backward: the step alphaTab lacks
            }
            else offset += SectorSize;
        }
        return entries;

        static InvalidDataException Damaged() => new("This .gpx file has a damaged file table, so it was not opened.");
    }

    /// <summary>A plain BCFS: an empty sector 0, then each file's header sector followed by its data sectors in order.</summary>
    private static byte[] Rebuild(List<Entry> entries)
    {
        var sectorTotal = 1 + entries.Sum(e => 1 + (e.Content.Length + SectorSize - 1) / SectorSize);
        var output = new byte[4 + (long)sectorTotal * SectorSize];
        "BCFS"u8.CopyTo(output);
        var body = output.AsSpan(4);
        var sector = 1;
        foreach (var entry in entries)
        {
            var blocks = (entry.Content.Length + SectorSize - 1) / SectorSize;
            if (blocks > MaxBlocksPerHeader) throw new InvalidDataException("This .gpx file holds a part too large to read, so it was not opened.");
            var header = body.Slice(sector * SectorSize, SectorSize);
            entry.Header.AsSpan(0, BlocksOffset).CopyTo(header);   // type, name and size as they were
            BinaryPrimitives.WriteInt32LittleEndian(header.Slice(SizeOffset, 4), entry.Content.Length);
            for (var i = 0; i < blocks; i++)
                BinaryPrimitives.WriteInt32LittleEndian(header.Slice(BlocksOffset + 4 * i, 4), sector + 1 + i);
            entry.Content.CopyTo(body.Slice((sector + 1) * SectorSize));
            sector += 1 + blocks;
        }
        return output;
    }
}
