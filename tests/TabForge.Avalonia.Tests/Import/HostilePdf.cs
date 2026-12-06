using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace TabForge.Avalonia.Tests;

// Owns: hand-built hostile PDFs for the import security tests: numbered objects written in order with or without a cross-reference stream
//   (type 2 entries for objects said to lie in object streams), streams with raw or deflated bytes, and a one-page document frame.
// Does not own: the tests (PdfHostileStructureTests, PdfHostileFontTests, ImportSecurityReviewTests).
// Tests: those classes.
internal static class HostilePdf
{
    public static byte[] Latin1(string text) => Encoding.Latin1.GetBytes(text);

    /// <summary>A stream object's body: the dictionary entries (without &lt;&lt; &gt;&gt;), its /Length and the bytes.</summary>
    public static byte[] Stream(string dict, byte[] data) =>
        Latin1($"<< {dict} /Length {data.Length} >>\nstream\n").Concat(data).Concat(Latin1("\nendstream")).ToArray();

    public static byte[] Deflated(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(data);
        return output.ToArray();
    }

    /// <summary>The first objects of a document: catalogue (1), page tree (2), one content stream (3) and <paramref name="pages"/> pages from
    /// object 4 on, each with <paramref name="resources"/> and that same content.</summary>
    public static List<byte[]> Page(string resources, byte[] content, int pages = 1)
    {
        var kids = string.Join(" ", Enumerable.Range(4, pages).Select(n => $"{n} 0 R"));
        var objects = new List<byte[]>
        {
            Latin1("<< /Type /Catalog /Pages 2 0 R >>"),
            Latin1($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>"),
            Stream("", content),
        };
        for (var i = 0; i < pages; i++) objects.Add(Latin1($"<< /Type /Page /MediaBox [0 0 600 800] /Resources << {resources} >> /Contents 3 0 R >>"));
        return objects;
    }

    /// <summary>Objects 1..n in order, no cross-reference table (the reader scans for them) and a trailer naming object 1 as the catalogue.</summary>
    public static byte[] Scanned(IReadOnlyList<byte[]> objects)
    {
        using var file = new MemoryStream();
        file.Write(Latin1("%PDF-1.7\n"));
        for (var i = 0; i < objects.Count; i++)
        {
            file.Write(Latin1($"{i + 1} 0 obj\n"));
            file.Write(objects[i]);
            file.Write(Latin1("\nendobj\n"));
        }
        file.Write(Latin1("trailer\n<< /Root 1 0 R >>\n%%EOF\n"));
        return file.ToArray();
    }

    /// <summary>
    /// Objects 1..n written in order (a null body is not written: <paramref name="inStream"/> says which object stream holds it), then a
    /// cross-reference stream listing every object (type 1 with its offset, or type 2 with its object stream).
    /// </summary>
    public static byte[] WithXrefStream(IReadOnlyList<byte[]?> objects, IReadOnlyDictionary<int, int> inStream)
    {
        using var file = new MemoryStream();
        file.Write(Latin1("%PDF-1.7\n"));
        var offsets = new long[objects.Count + 1];
        for (var i = 0; i < objects.Count; i++)
        {
            if (objects[i] is not { } body) continue;
            offsets[i + 1] = file.Position;
            file.Write(Latin1($"{i + 1} 0 obj\n"));
            file.Write(body);
            file.Write(Latin1("\nendobj\n"));
        }
        var xrefNum = objects.Count + 1;
        var rows = new MemoryStream();
        for (var num = 0; num <= xrefNum; num++)
        {
            if (num == xrefNum) Row(1, file.Position, 0);
            else if (num > 0 && inStream.TryGetValue(num, out var holder)) Row(2, holder, 0);
            else if (num > 0 && objects[num - 1] is not null) Row(1, offsets[num], 0);
            else Row(0, 0, 0);
        }
        var start = file.Position;
        file.Write(Latin1($"{xrefNum} 0 obj\n"));
        file.Write(Stream($"/Type /XRef /Size {xrefNum + 1} /W [1 4 2] /Root 1 0 R", rows.ToArray()));
        file.Write(Latin1($"\nendobj\nstartxref\n{start}\n%%EOF\n"));
        return file.ToArray();

        void Row(int type, long a, int b)
        {
            rows.WriteByte((byte)type);
            for (var shift = 24; shift >= 0; shift -= 8) rows.WriteByte((byte)(a >> shift));
            rows.WriteByte((byte)(b >> 8));
            rows.WriteByte((byte)b);
        }
    }
}
