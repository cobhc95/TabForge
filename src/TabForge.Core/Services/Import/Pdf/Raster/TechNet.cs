using System.Collections.Immutable;

namespace TabForge.Services.Import;

// Owns: the trained note-technique reader: a small network given two patches of a page round one fret glyph of a tab staff (the glyph
//   itself, 1.5 spacings either side and a spacing over and under its string, where harmonic brackets, slides into and out of the note,
//   a bend's start and a tie's arc are; and the beat's column from 12 spacings over the tab to a spacing under it, where accents, staccato
//   dots, vibrato waves and brush arrows are), 48 hidden units, and one probability per technique of <see cref="Names"/>; its int8 weights
//   are embedded in TechNetWeights as text. The weights come from the PDF round-trip harness (work\pdf-eval, "train-tech"): pages TabForge
//   draws of training songs, varied in size, blur and grain, each glyph labelled with the techniques of the note the score drew there.
// Does not own: finding the glyphs (RasterGlyphs) or putting the techniques on notes (PdfSongBuilder).
// Tests: none of its own; measured by the PDF round-trip harness.
/// <summary>The trained note-technique reader. It holds no state between imports: <see cref="Load"/> decodes the embedded weights each time.</summary>
internal sealed class TechNet
{
    /// <summary>The techniques read, in output order.</summary>
    public static readonly ImmutableArray<string> Names =
        ["Accent", "Staccato", "Vibrato", "Harmonic", "BrushDown", "BrushUp", "SlideIn", "SlideOut", "Bend", "Tied"];
    public const int NoteColumns = 16, NoteRows = 10, BeatColumns = 8, BeatRows = 48;
    public const int Inputs = NoteColumns * NoteRows + BeatColumns * BeatRows, Hidden = 48;
    public static int Outputs => Names.Length;
    private const int Samples = 2;
    private const uint Magic = 0x54544654;   // "TFTT"

    /// <summary>The probability each technique must reach to stand, chosen on the training songs: vibrato, harmonics and slides into a note
    /// only, as the others (accents, staccato, brushes, slides out of a note) added more false marks than they found; bends and ties are left
    /// to the rules.</summary>
    private static readonly ImmutableArray<float> Sure = [2, 2, 0.97f, 0.95f, 2, 2, 0.9f, 2, 2, 2];

    private readonly float[] _w1, _b1, _w2, _b2;

    public TechNet(float[] w1, float[] b1, float[] w2, float[] b2) => (_w1, _b1, _w2, _b2) = (w1, b1, w2, b2);

    /// <summary>The embedded network, or null when no weights are embedded.</summary>
    public static TechNet? Load() => Decode(TechNetWeights.Text());

    /// <summary>The two patches round the glyph centred at <paramref name="x"/> on the string at <paramref name="y"/> of <paramref name="tab"/>,
    /// as the network is given them: each cell the mean of 2 x 2 samples of how dark the page is (0 paper, 1 the page's ink).</summary>
    public static float[] Patch(RasterPage page, RasterStaff tab, double x, double y)
    {
        var input = new float[Inputs];
        var s = tab.Spacing;
        Fill(page, input, 0, NoteColumns, NoteRows, x - 1.5 * s, y - s, 3 * s, 2 * s);
        Fill(page, input, NoteColumns * NoteRows, BeatColumns, BeatRows, x - 0.8 * s, tab.Top - 12 * s, 1.6 * s, tab.Bottom - tab.Top + 13 * s);
        return input;
    }

    private static void Fill(RasterPage page, float[] input, int at, int columns, int rows, double x0, double y0, double width, double height)
    {
        var range = Math.Max(1, page.Paper - page.Ink);
        for (var j = 0; j < rows; j++)
            for (var i = 0; i < columns; i++)
            {
                var sum = 0.0;
                for (var b = 0; b < Samples; b++)
                    for (var a = 0; a < Samples; a++)
                    {
                        var px = (int)Math.Floor(x0 + (i + (a + 0.5) / Samples) * width / columns);
                        var py = (int)Math.Floor(y0 + (j + (b + 0.5) / Samples) * height / rows);
                        if (px < 0 || py < 0 || px >= page.Width || py >= page.Height) continue;
                        sum += Math.Clamp((page.Paper - page.At(px, py)) / (double)range, 0, 1);
                    }
                input[at + j * columns + i] = (float)(sum / (Samples * Samples));
            }
    }

    /// <summary>The techniques read round each glyph of <paramref name="digits"/> on <paramref name="staff"/> (glyphs with none left out).</summary>
    public static List<(int String, double X, int Marks)> Read(TechNet net, RasterPage page, RasterStaff staff, List<RasterDigit> digits)
    {
        var found = new List<(int, double, int)>();
        foreach (var d in digits.Where(d => d.String < staff.Ys.Length))
        {
            var p = net.Probabilities(Patch(page, staff, d.Blob.CentreX, staff.Ys[d.String]));
            var marks = 0;
            for (var i = 0; i < p.Length; i++) if (p[i] >= Sure[i]) marks |= 1 << i;
            if (marks != 0) found.Add((d.String, d.Blob.CentreX, marks));
        }
        return found;
    }

    /// <summary><paramref name="frets"/> (x at page scale <paramref name="k"/>) with the techniques read round their glyphs.</summary>
    public static List<PdfFret> Marked(List<(int String, double X, int Marks)> marks, List<PdfFret> frets, double spacing, double k) =>
        frets.Select(f => f with { Marks = marks.Where(m => m.String == f.String && Math.Abs(m.X * k - f.X) < 0.6 * spacing).Aggregate(0, (a, m) => a | m.Marks) }).ToList();

    /// <summary>The probability of each technique of <see cref="Names"/> (each on its own: a note can have several).</summary>
    public float[] Probabilities(float[] input) => Forward(input, new float[Hidden]);

    /// <summary>The probabilities for <paramref name="input"/>; <paramref name="hidden"/> receives the hidden units (after ReLU).</summary>
    public float[] Forward(float[] input, float[] hidden)
    {
        for (var j = 0; j < Hidden; j++)
        {
            var sum = _b1[j];
            for (var i = 0; i < Inputs; i++) sum += _w1[j * Inputs + i] * input[i];
            hidden[j] = Math.Max(0, sum);
        }
        var output = new float[Outputs];
        for (var k = 0; k < Outputs; k++)
        {
            var sum = _b2[k];
            for (var j = 0; j < Hidden; j++) sum += _w2[k * Hidden + j] * hidden[j];
            output[k] = 1 / (1 + MathF.Exp(-sum));
        }
        return output;
    }

    /// <summary>The weights as embedded text: base64 of the magic, four layer scales, then every weight and bias as a signed byte of its
    /// layer's scale; cut into lines of 160 characters.</summary>
    public static IEnumerable<string> Encode(float[] w1, float[] b1, float[] w2, float[] b2)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            var layers = new[] { w1, b1, w2, b2 };
            var scales = layers.Select(l => Math.Max(1e-6f, l.Max(MathF.Abs) / 127)).ToArray();
            writer.Write(Magic);
            foreach (var s in scales) writer.Write(s);
            for (var l = 0; l < layers.Length; l++)
                foreach (var v in layers[l]) writer.Write((sbyte)Math.Clamp(MathF.Round(v / scales[l]), -127, 127));
        }
        var text = Convert.ToBase64String(stream.ToArray());
        for (var i = 0; i < text.Length; i += 160) yield return text.Substring(i, Math.Min(160, text.Length - i));
    }

    /// <summary>The network from its embedded text (null when it is empty or not a network of this shape).</summary>
    public static TechNet? Decode(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = Convert.FromBase64String(text);
        var sizes = new[] { Hidden * Inputs, Hidden, Outputs * Hidden, Outputs };
        if (bytes.Length != 4 + 16 + sizes.Sum()) return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadUInt32() != Magic) return null;
        var scales = Enumerable.Range(0, 4).Select(_ => reader.ReadSingle()).ToArray();
        var layers = sizes.Select((n, l) => Enumerable.Range(0, n).Select(_ => reader.ReadSByte() * scales[l]).ToArray()).ToArray();
        return new TechNet(layers[0], layers[1], layers[2], layers[3]);
    }
}
