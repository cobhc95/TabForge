namespace TabForge.Services.Import;

// Owns: the trained fret-glyph classifiers: a one-hidden-layer network (the 12 x 16 ink grid, the aspect and the hole count in; 0-9, X, the
//   ghost brackets and "not a fret glyph" out; its hidden width read from its weights) whose int8 weights are embedded as text: the fret
//   network (256 hidden units, DigitNetWeights.Text), the first, 32-unit network kept for the digits of notation (time signatures, tuplets,
//   tempos; DigitNetWeights.MarkText), and the same shape for the letters of old tablature (32 units; a-p without j, and "not a letter";
//   LetterNetWeights); and the probabilities each gives one glyph. The fret weights come from DigitNetTrainingTests (TabForge's own open fonts
//   drawn on tab staves, degraded, read by the real page reader); to make them again, with the fixed seed: set TABFORGE_TRAIN_DIGIT_NET to an
//   output file and run that test through the gate (-Filter "FullyQualifiedName~DigitNetTrainingTests"), then paste the file's lines into
//   DigitNetWeights.Text; the letter weights likewise from LetterNetTrainingTests with TABFORGE_TRAIN_LETTER_NET, into LetterNetWeights.Text.
// Does not own: the templates, or how the two readings are combined (DigitClassifier); finding glyphs (RasterGlyphs).
// Tests: DigitNetTrainingTests, LetterNetTrainingTests, PdfPictureRobustnessTests.
/// <summary>The trained classifier of fret glyphs. It holds no state between imports: <see cref="Load"/> decodes the embedded weights each time.</summary>
internal sealed class DigitNet
{
    /// <summary>The classes out, in order; the last one ('?') is anything that is not a fret glyph (a letter, a piece of a digit, a smudge).</summary>
    public const string Classes = DigitClassifier.Classes + "?";
    /// <summary>The letters of French, Italian and Spanish lute and guitar tablature, in fret order (a open, b first fret; no j), then '?'.</summary>
    public const string LetterClasses = "abcdefghiklmnop?";
    /// <summary>Hidden units: the letter network's (and the old digit network's) 32, the digit network's <see cref="DigitHidden"/>.</summary>
    public const int Inputs = DigitFeatures.Size + 4, Hidden = 32, DigitHidden = 256;
    public const char Reject = '?';
    private const uint Magic = 0x4E444654;   // "TFDN"

    private readonly float[] _w1, _b1, _w2, _b2;
    private readonly int _hidden;

    public DigitNet(float[] w1, float[] b1, float[] w2, float[] b2, string names = Classes) => (_w1, _b1, _w2, _b2, Names, _hidden) = (w1, b1, w2, b2, names, b1.Length);

    /// <summary>The weights (first layer, its biases, second layer, its biases), for training on from them.</summary>
    internal (float[] W1, float[] B1, float[] W2, float[] B2) Weights => (_w1, _b1, _w2, _b2);

    /// <summary>The classes out, in order (<see cref="Classes"/> or <see cref="LetterClasses"/>).</summary>
    public string Names { get; }
    public int Outputs => Names.Length;

    /// <summary>The embedded fret-digit network, or null when no weights are embedded.</summary>
    public static DigitNet? Load() => Decode(DigitNetWeights.Text());

    /// <summary>The embedded network for the digits of notation (time signatures, tuplets, tempos), or null when none is embedded.</summary>
    public static DigitNet? LoadMarks() => Decode(DigitNetWeights.MarkText());

    /// <summary>The embedded tablature-letter network, or null when no weights are embedded.</summary>
    public static DigitNet? LoadLetters() => Decode(LetterNetWeights.Text(), LetterClasses);

    /// <summary>What the network is given: the grid, the log aspect, and the hole count as none, one, two or more.</summary>
    public static float[] Input(DigitFeatures f)
    {
        var input = new float[Inputs];
        Array.Copy(f.Grid, input, DigitFeatures.Size);
        input[DigitFeatures.Size] = Math.Clamp(MathF.Log(Math.Max(0.05f, f.Aspect)), -3, 3);
        input[DigitFeatures.Size + 1 + Math.Min(f.Holes, 2)] = 1;
        return input;
    }

    /// <summary>The probability of each of <see cref="Classes"/> for one glyph.</summary>
    public float[] Probabilities(DigitFeatures f) => Forward(Input(f), new float[_hidden]);

    /// <summary>The output probabilities for <paramref name="input"/>; <paramref name="hidden"/> receives the hidden units (after ReLU).</summary>
    public float[] Forward(float[] input, float[] hidden)
    {
        for (var j = 0; j < _hidden; j++)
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
            for (var j = 0; j < _hidden; j++) sum += _w2[k * _hidden + j] * hidden[j];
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

    /// <summary>The network from its embedded text, its hidden width told by its length (null when it is empty or not a network of this shape).</summary>
    public static DigitNet? Decode(string text, string names = Classes)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = Convert.FromBase64String(text);
        var outputs = names.Length;
        var hidden = (bytes.Length - 20 - outputs) / (Inputs + 1 + outputs);
        var sizes = new[] { hidden * Inputs, hidden, outputs * hidden, outputs };
        if (hidden <= 0 || bytes.Length != 4 + 16 + sizes.Sum()) return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadUInt32() != Magic) return null;
        var scales = Enumerable.Range(0, 4).Select(_ => reader.ReadSingle()).ToArray();
        var layers = sizes.Select((n, l) => Enumerable.Range(0, n).Select(_ => reader.ReadSByte() * scales[l]).ToArray()).ToArray();
        return new DigitNet(layers[0], layers[1], layers[2], layers[3], names);
    }
}
