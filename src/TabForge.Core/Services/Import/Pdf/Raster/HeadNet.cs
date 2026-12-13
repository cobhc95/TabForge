namespace TabForge.Services.Import;

// Owns: the trained note-head classifier: a small network (a 12 x 12 grid of ink over a square two staff spacings wide round a point; 32
//   hidden units; "no head", "filled head" (a filled, x or slash head) and "hollow head" (a half or whole note's ring) out) whose int8
//   weights are embedded in HeadNetWeights as text, and the grid it is given. The weights come from HeadNetTrainingTests (note heads drawn the
//   way TabForge draws them, and stems, beams, accidentals, letters and line pieces beside them, on staves warped like handwriting); to make
//   them again, with the fixed seed: set TABFORGE_TRAIN_HEAD_NET to an output file and run that test through the gate
//   (-Filter "FullyQualifiedName~HeadNetTrainingTests"), then paste the file's lines into HeadNetWeights.Text.
// Does not own: where heads are looked for or the shape tests a proposed head must pass (RasterRhythm), or pitches (RasterPitch).
// Tests: HeadNetTrainingTests, PdfHandwritingTests.
/// <summary>The trained note-head classifier. It holds no state between imports: <see cref="Load"/> decodes the embedded weights each time.</summary>
internal sealed class HeadNet
{
    public const int Side = 12, Inputs = Side * Side, Hidden = 32, Outputs = 3;
    public const int None = 0, Filled = 1, Hollow = 2;
    /// <summary>The square the grid covers, in staff spacings (a head is about 1.3 wide and 1 tall).</summary>
    public const double Window = 2.0;
    private const int Samples = 3;
    private const uint Magic = 0x484E4654;   // "TFNH"

    private readonly float[] _w1, _b1, _w2, _b2;

    public HeadNet(float[] w1, float[] b1, float[] w2, float[] b2) => (_w1, _b1, _w2, _b2) = (w1, b1, w2, b2);

    /// <summary>The embedded network, or null when no weights are embedded.</summary>
    public static HeadNet? Load() => Decode(HeadNetWeights.Text());

    /// <summary>The ink round (<paramref name="cx"/>, <paramref name="cy"/>) as the network is given it: a square <see cref="Window"/> spacings
    /// wide cut in 12 x 12 cells, each the mean of 3 x 3 samples of how dark the page is there (0 paper, 1 the page's ink, outside the page paper).</summary>
    public static float[] Patch(RasterPage page, double cx, double cy, double spacing, float[]? buffer = null)
    {
        var input = buffer ?? new float[Inputs];
        var cell = Window * spacing / Side;
        double left = cx - Window * spacing / 2, top = cy - Window * spacing / 2;
        var range = Math.Max(1, page.Paper - page.Ink);
        for (var j = 0; j < Side; j++)
            for (var i = 0; i < Side; i++)
            {
                var sum = 0.0;
                for (var b = 0; b < Samples; b++)
                    for (var a = 0; a < Samples; a++)
                    {
                        var x = (int)Math.Floor(left + (i + (a + 0.5) / Samples) * cell);
                        var y = (int)Math.Floor(top + (j + (b + 0.5) / Samples) * cell);
                        if (x < 0 || y < 0 || x >= page.Width || y >= page.Height) continue;
                        sum += Math.Clamp((page.Paper - page.At(x, y)) / (double)range, 0, 1);
                    }
                input[j * Side + i] = (float)(sum / (Samples * Samples));
            }
        return input;
    }

    /// <summary>The probability of no head, a filled head and a hollow head centred at the point the patch was cut round.</summary>
    public float[] Probabilities(float[] patch) => Forward(patch, new float[Hidden]);

    /// <summary>The output probabilities for <paramref name="input"/>; <paramref name="hidden"/> receives the hidden units (after ReLU).</summary>
    public float[] Forward(float[] input, float[] hidden, float[]? buffer = null)
    {
        for (var j = 0; j < Hidden; j++)
        {
            var sum = _b1[j];
            for (var i = 0; i < Inputs; i++) sum += _w1[j * Inputs + i] * input[i];
            hidden[j] = Math.Max(0, sum);
        }
        var output = buffer ?? new float[Outputs];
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
    public static HeadNet? Decode(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = Convert.FromBase64String(text);
        var sizes = new[] { Hidden * Inputs, Hidden, Outputs * Hidden, Outputs };
        if (bytes.Length != 4 + 16 + sizes.Sum()) return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadUInt32() != Magic) return null;
        var scales = Enumerable.Range(0, 4).Select(_ => reader.ReadSingle()).ToArray();
        var layers = sizes.Select((n, l) => Enumerable.Range(0, n).Select(_ => reader.ReadSByte() * scales[l]).ToArray()).ToArray();
        return new HeadNet(layers[0], layers[1], layers[2], layers[3]);
    }
}
