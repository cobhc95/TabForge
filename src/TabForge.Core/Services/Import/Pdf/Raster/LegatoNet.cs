namespace TabForge.Services.Import;

// Owns: the trained legato-mark classifier: a small network (the gap between two neighbouring fret numbers of one string, the string line
//   across its middle: 16 x 12 cells of ink from just inside the first number to just inside the second and 0.9 spacings above and below the
//   line, and the gap's width in spacings; 32 hidden units; none, hammer-on/pull-off, shift slide and legato slide out) whose int8 weights are
//   embedded in LegatoNetWeights as text, and the patch it is given. The weights come from the PDF round-trip harness (work\pdf-eval,
//   "train-legato"): pages TabForge draws of training songs, varied in size, blur, grain and skew, labelled from the songs' own techniques.
// Does not own: which neighbours are looked at (RasterPageReader.Legatos) or putting the marks on frets.
// Tests: none of its own; measured by the PDF round-trip harness.
/// <summary>The trained legato-mark classifier. It holds no state between imports: <see cref="Load"/> decodes the embedded weights each time.</summary>
internal sealed class LegatoNet
{
    public const int Columns = 16, Rows = 12, Inputs = Columns * Rows + 1, Hidden = 32, Outputs = 4;
    public const int None = 0, Hopo = 1, ShiftSlide = 2, LegatoSlide = 3;
    private const int Samples = 3;
    private const uint Magic = 0x4C4E4654;   // "TFNL"

    private readonly float[] _w1, _b1, _w2, _b2;

    public LegatoNet(float[] w1, float[] b1, float[] w2, float[] b2) => (_w1, _b1, _w2, _b2) = (w1, b1, w2, b2);

    /// <summary>The embedded network, or null when no weights are embedded.</summary>
    public static LegatoNet? Load() => Decode(LegatoNetWeights.Text());

    /// <summary>The gap from <paramref name="left"/> (the first number's right edge) to <paramref name="right"/> (the second's left edge) on
    /// the string line at <paramref name="y"/>, as the network is given it: each cell the mean of 3 x 3 samples of how dark the page is
    /// (0 paper, 1 the page's ink, outside the page paper), then the gap's width in spacings over 5.</summary>
    public static float[] Patch(RasterPage page, int left, int right, double y, double spacing)
    {
        var input = new float[Inputs];
        double x0 = left - 0.15 * spacing, width = right - left + 0.3 * spacing, top = y - 0.9 * spacing, height = 1.8 * spacing;
        var range = Math.Max(1, page.Paper - page.Ink);
        for (var j = 0; j < Rows; j++)
            for (var i = 0; i < Columns; i++)
            {
                var sum = 0.0;
                for (var b = 0; b < Samples; b++)
                    for (var a = 0; a < Samples; a++)
                    {
                        var x = (int)Math.Floor(x0 + (i + (a + 0.5) / Samples) * width / Columns);
                        var yy = (int)Math.Floor(top + (j + (b + 0.5) / Samples) * height / Rows);
                        if (x < 0 || yy < 0 || x >= page.Width || yy >= page.Height) continue;
                        sum += Math.Clamp((page.Paper - page.At(x, yy)) / (double)range, 0, 1);
                    }
                input[j * Columns + i] = (float)(sum / (Samples * Samples));
            }
        input[^1] = (float)Math.Min(1, (right - left) / spacing / 5);
        return input;
    }

    /// <summary>The probability of each kind (<see cref="None"/> .. <see cref="LegatoSlide"/>) for a patch.</summary>
    public float[] Probabilities(float[] patch) => Forward(patch, new float[Hidden]);

    /// <summary>The output probabilities for <paramref name="input"/>; <paramref name="hidden"/> receives the hidden units (after ReLU).</summary>
    public float[] Forward(float[] input, float[] hidden)
    {
        for (var j = 0; j < Hidden; j++)
        {
            var sum = _b1[j];
            for (var i = 0; i < Inputs; i++) sum += _w1[j * Inputs + i] * input[i];
            hidden[j] = Math.Max(0, sum);
        }
        var output = new float[Outputs];
        var most = float.MinValue;
        for (var k = 0; k < Outputs; k++)
        {
            var sum = _b2[k];
            for (var j = 0; j < Hidden; j++) sum += _w2[k * Hidden + j] * hidden[j];
            output[k] = sum;
            most = Math.Max(most, sum);
        }
        var total = 0f;
        for (var k = 0; k < Outputs; k++) total += output[k] = MathF.Exp(output[k] - most);
        for (var k = 0; k < Outputs; k++) output[k] /= total;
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
    public static LegatoNet? Decode(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = Convert.FromBase64String(text);
        var sizes = new[] { Hidden * Inputs, Hidden, Outputs * Hidden, Outputs };
        if (bytes.Length != 4 + 16 + sizes.Sum()) return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadUInt32() != Magic) return null;
        var scales = Enumerable.Range(0, 4).Select(_ => reader.ReadSingle()).ToArray();
        var layers = sizes.Select((n, l) => Enumerable.Range(0, n).Select(_ => reader.ReadSByte() * scales[l]).ToArray()).ToArray();
        return new LegatoNet(layers[0], layers[1], layers[2], layers[3]);
    }
}
