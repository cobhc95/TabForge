using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace TabForge;

// Owns: a small generated vector tab PDF with the measured geometry of a Guitar Pro 5 export (one system, two bars), for the PDF import tests and fuzz seeds.
// Does not own: reading it (Core Services/Import/Pdf).
// Tests: PdfImportTests (its users).

/// <summary>
/// Writes a one-page PDF laid out like a Guitar Pro 5 export (probe of 2026-12-05): a notation staff 4.406 pt apart over a six-line tab
/// staff 6.797 pt apart, fret digits in the "Guitar Pro 5" font (code 33 + fret) 3.5 pt under their line, note heads, flags, beams and
/// rests above, 4/4, "= 100", a tuning legend for standard tuning and a section name. Bar 1: quarter (strings 6+5: 0, 2), eighth (3: 9),
/// eighth (2: 7), half (1: 0). Bar 2: sixteenth (6: 3), sixteenth (6: 5) beamed, eighth rest, quarter (4: <see cref="Options.SecondBarFret"/>), half rest.
/// </summary>
internal static class SyntheticTabPdf
{
    internal sealed record Options
    {
        public bool Compress { get; init; }
        public bool TextArrays { get; init; }
        public double Scale { get; init; } = 1;
        public bool SplitContents { get; init; }
        public bool BreakXref { get; init; }
        public bool Encrypt { get; init; }
        public bool PicturesOnly { get; init; }
        public bool NoTab { get; init; }
        public bool PageTreeCycle { get; init; }
        public int BombBytes { get; init; }
        public int SecondBarFret { get; init; } = 2;
        /// <summary>Bar 1 ends in two quarters (1: 0) tied, the second with a note head and no fret, as Guitar Pro draws a tied-over note.</summary>
        public bool TieOver { get; init; }
    }

    private const double StdTop = 612.547, StdGap = 4.406, TabTop = 554.422, TabGap = 6.797, Left = 28.5, Bar2 = 160, Right = 300;

    internal static byte[] Write(Options? options = null)
    {
        var o = options ?? new Options();
        var content = o.PicturesOnly ? "q 595 0 0 842 0 0 cm /Im1 Do Q\n" : Content(o);
        var split = content.IndexOf("BT", content.Length / 2, StringComparison.Ordinal);
        var parts = o.SplitContents ? new[] { content[..split], content[split..] } : new[] { content };
        var objects = new List<byte[]>
        {
            Ascii("<< /Type /Catalog /Pages 2 0 R >>"),
            Ascii(o.PageTreeCycle ? "<< /Type /Pages /Kids [3 0 R 2 0 R] /Count 2 >>" : "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Ascii("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /TT1 4 0 R /TT2 5 0 R /TT3 6 0 R >> /XObject << /Im1 8 0 R >> >> /Contents "
                + (o.SplitContents ? "[7 0 R 9 0 R]" : "7 0 R") + " >>"),
            Ascii("<< /Type /Font /Subtype /TrueType /BaseFont /Times#20New#20Roman >>"),
            Ascii("<< /Type /Font /Subtype /TrueType /BaseFont /Guitar#20Pro#205 >>"),
            Ascii("<< /Type /Font /Subtype /TrueType /BaseFont /Times#20New#20Roman#20Bold >>"),
            Stream(o.BombBytes > 0 ? new byte[o.BombBytes] : Ascii(parts[0]), o.Compress || o.BombBytes > 0),
            Stream(new byte[] { 0 }, false, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"),
            Stream(Ascii(parts.Length > 1 ? parts[1] : ""), o.Compress),
            Ascii("<< /Filter /Standard /V 1 /R 2 /O <00> /U <00> /P -4 >>"),
        };
        var file = new MemoryStream();
        file.Write(Ascii("%PDF-1.4\n%âãÏÓ\n"));
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(file.Position);
            file.Write(Ascii($"{i + 1} 0 obj\n"));
            file.Write(objects[i]);
            file.Write(Ascii("\nendobj\n"));
        }
        var xref = file.Position;
        var table = new StringBuilder($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) table.Append(CultureInfo.InvariantCulture, $"{offset + (o.BreakXref ? 7 : 0):0000000000} 00000 n \n");
        table.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R{(o.Encrypt ? " /Encrypt 10 0 R" : "")} >>\nstartxref\n{xref}\n%%EOF\n");
        file.Write(Ascii(table.ToString()));
        return file.ToArray();
    }

    private static byte[] Ascii(string text) => Encoding.Latin1.GetBytes(text);

    private static byte[] Stream(byte[] data, bool compress, string extra = "")
    {
        if (compress)
        {
            var packed = new MemoryStream();
            using (var z = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(data);
            data = packed.ToArray();
        }
        var head = Ascii($"<< /Length {data.Length}{(compress ? " /Filter /FlateDecode" : "")} {extra} >>\nstream\n");
        var all = new byte[head.Length + data.Length + 10];
        head.CopyTo(all, 0);
        data.CopyTo(all, head.Length);
        Ascii("\nendstream").CopyTo(all, head.Length + data.Length);
        return all;
    }

    private static string Content(Options o)
    {
        var s = o.Scale;
        var c = new StringBuilder();
        string N(double v) => (v * s).ToString("0.####", CultureInfo.InvariantCulture);
        if (s != 1) c.Append(CultureInfo.InvariantCulture, $"{1 / s:0.######} 0 0 {1 / s:0.######} 0 0 cm\n");
        void Line(double x1, double y1, double x2, double y2, double w = 0.75, bool white = false) =>
            c.Append($"{(white ? "1 1 1" : "0 0 0")} RG {N(w)} w n {N(x1)} {N(y1)} m {N(x2)} {N(y2)} l S 0 0 0 RG\n");
        void Glyph(string font, string text, double x, double y, double size)
        {
            var escaped = text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            c.Append($"0 0 0 rg BT {N(size)} 0 0 {N(size)} {N(x)} {N(y)} Tm /{font} 1 Tf ");
            c.Append(o.TextArrays ? $"[({escaped})] TJ" : $"({escaped}) Tj").Append(" ET\n");
        }
        void Fill(double x, double y, double w, double h) => c.Append($"0 0 0 rg n {N(x)} {N(y)} m {N(x + w)} {N(y)} l {N(x + w)} {N(y + h)} l {N(x)} {N(y + h)} l h f*\n");

        Glyph("TT1", "Synthetic Song", 200, 775.25, 27);
        if (o.NoTab) return c.ToString();
        string[] names = { "E", "B", "G", "D", "A", "E" };
        for (var k = 0; k < 6; k++)
        {
            double cx = k < 3 ? 30.75 : 62.25, cy = 686 - k % 3 * 9.75;
            Glyph("TT2", ((char)('n' + k)).ToString(), cx, cy, 34);
            Glyph("TT1", "= " + names[k], cx + 10.5, cy + 2.25, 8);
        }
        Glyph("TT3", "= 100", 133.5, 641, 9);
        Glyph("TT3", "Intro", 30, StdTop + 15.7, 9);
        for (var k = 0; k < 5; k++) Line(Left, StdTop - k * StdGap, Right, StdTop - k * StdGap);
        for (var k = 0; k < 6; k++) Line(Left, TabTop - k * TabGap, Right, TabTop - k * TabGap);
        Line(Left, StdTop, Left, TabTop - 5 * TabGap);
        foreach (var x in new[] { Bar2, Right })
        {
            Line(x, TabTop, x, TabTop - 5 * TabGap);
            Line(x, StdTop, x, StdTop - 4 * StdGap);
        }
        Glyph("TT2", ":", 34.5, 599, 18);
        Glyph("TT2", "4", 51.75, 608, 18);
        Glyph("TT2", "4", 51.75, 599.75, 18);
        Glyph("TT2", "c", 36, 536.75, 11);
        var head = StdTop - 2 * StdGap;
        void Fret(double x, int stringNumber, string digits)
        {
            var y = TabTop - (stringNumber - 1) * TabGap;
            Line(x - 0.9, y - 0.375, x + 4.8, y - 0.375, 6, white: true);   // Guitar Pro's white knockout under the digit
            var text = new StringBuilder();
            foreach (var d in digits) text.Append((char)(33 + d - '0'));
            Glyph("TT2", text.ToString(), x, y - 3.5, 8);
        }
        void Head(double x, char kind) => Glyph("TT2", kind.ToString(), x - 0.75, head, 23);
        void Stem(double x) => Line(x - 0.75 + 5.2, head, x - 0.75 + 5.2, head + 15);

        // Bar 1: quarter, eighth (flag), eighth (flag), half.
        Fret(72.75, 6, "0"); Fret(72.75, 5, "2"); Head(72.75, 'B'); Stem(72.75);
        Fret(100, 3, "9"); Head(100, 'B'); Stem(100); Glyph("TT2", "H", 100 - 0.75 + 5.2, head + 15, 19);
        Fret(115, 2, "7"); Head(115, 'B'); Stem(115); Glyph("TT2", "H", 115 - 0.75 + 5.2, head + 15, 19);
        Fret(130, 1, "0"); Head(130, o.TieOver ? 'B' : 'A'); Stem(130);
        if (o.TieOver) { Head(145, 'B'); Stem(145); }
        // Bar 2: two beamed sixteenths, eighth rest, quarter, half rest.
        Fret(180, 6, "3"); Head(180, 'B'); Stem(180);
        Fret(195, 6, "5"); Head(195, 'B'); Stem(195);
        Fill(180 + 4.45, head + 15 - 1.65, 15, 1.65);
        Fill(180 + 4.45, head + 15 - 1.65 - 3.1, 15, 1.65);
        Glyph("TT2", "Q", 210, StdTop - 2 * StdGap, 20);
        Fret(230, 4, o.SecondBarFret.ToString(CultureInfo.InvariantCulture)); Head(230, 'B'); Stem(230);
        Fill(265, StdTop - 2 * StdGap, 4.92, 2.2);
        return c.ToString();
    }
}
