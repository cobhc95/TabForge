namespace TabForge.Services.Import;

// Owns: the trained note-value classifier: a small network (a column of a notation staff round one note: 12 x 40 cells of ink from 1.2
//   spacings left to 1.2 right of the heads' centre and 5 spacings over to 5 under the staff's middle line, whether the stem goes up and
//   where it ends; 48 hidden units; out the written value, whole to 32nd, each plain or dotted) whose int8 weights are embedded in
//   RhythmNetWeights as text, and the patch it is given. The weights come from the PDF round-trip harness (work\pdf-eval, "train-rhythm"):
//   pages TabForge draws of training songs, varied in size, blur and grain, each note read by RasterRhythm labelled by the beat the score
//   drew at its place.
// Does not own: finding the notes (RasterRhythm) or tuplets.
// Tests: none of its own; measured by the PDF round-trip harness.
/// <summary>The trained note-value classifier. It holds no state between imports: <see cref="Load"/> decodes the embedded weights each time.</summary>
internal sealed class RhythmNet
{
    public const int Columns = 12, Rows = 40, Inputs = Columns * Rows + 2, Hidden = 96, Outputs = 12;
    private const int Samples = 3;
    private const uint Magic = 0x52484654;   // "TFHR"

    private readonly float[] _w1, _b1, _w2, _b2;

    public RhythmNet(float[] w1, float[] b1, float[] w2, float[] b2) => (_w1, _b1, _w2, _b2) = (w1, b1, w2, b2);

    /// <summary>The embedded network, or null when no weights are embedded.</summary>
    public static RhythmNet? Load() => Decode(RhythmNetWeights.Text());

    /// <summary>The class of a written value (1, 2, 4 ... 32) and dot count (none or one): value index times two plus the dot.</summary>
    public static int Class(int denominator, int dots) => 2 * (int)Math.Round(Math.Log2(Math.Clamp(denominator, 1, 32))) + Math.Min(dots, 1);

    /// <summary>The written value and dots of a class.</summary>
    public static (int Denominator, int Dots) Value(int k) => (1 << (k / 2), k % 2);

    /// <summary>The column round the note at <paramref name="x"/> on <paramref name="staff"/> as the network is given it: each cell the mean of
    /// 3 x 3 samples of how dark the page is (0 paper, 1 the page's ink, outside the page paper), then the stem's direction and its far end's
    /// height over the middle line in 5 spacings.</summary>
    public static float[] Patch(RasterPage page, RasterStaff staff, double x, bool up, double far)
    {
        var input = new float[Inputs];
        var s = staff.Spacing;
        var middle = (staff.Top + staff.Bottom) / 2;
        double x0 = x - 1.2 * s, width = 2.4 * s, top = middle - 5 * s, height = 10 * s;
        var range = Math.Max(1, page.Paper - page.Ink);
        for (var j = 0; j < Rows; j++)
            for (var i = 0; i < Columns; i++)
            {
                var sum = 0.0;
                for (var b = 0; b < Samples; b++)
                    for (var a = 0; a < Samples; a++)
                    {
                        var px = (int)Math.Floor(x0 + (i + (a + 0.5) / Samples) * width / Columns);
                        var py = (int)Math.Floor(top + (j + (b + 0.5) / Samples) * height / Rows);
                        if (px < 0 || py < 0 || px >= page.Width || py >= page.Height) continue;
                        sum += Math.Clamp((page.Paper - page.At(px, py)) / (double)range, 0, 1);
                    }
                input[j * Columns + i] = (float)(sum / (Samples * Samples));
            }
        input[^2] = up ? 1 : 0;
        input[^1] = (float)Math.Clamp((middle - far) / (5 * s), -1.5, 1.5);
        return input;
    }

    /// <summary>The probability of each class (see <see cref="Class"/>) for a patch.</summary>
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
    public static RhythmNet? Decode(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = Convert.FromBase64String(text);
        var sizes = new[] { Hidden * Inputs, Hidden, Outputs * Hidden, Outputs };
        if (bytes.Length != 4 + 16 + sizes.Sum()) return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadUInt32() != Magic) return null;
        var scales = Enumerable.Range(0, 4).Select(_ => reader.ReadSingle()).ToArray();
        var layers = sizes.Select((n, l) => Enumerable.Range(0, n).Select(_ => reader.ReadSByte() * scales[l]).ToArray()).ToArray();
        return new RhythmNet(layers[0], layers[1], layers[2], layers[3]);
    }
}
