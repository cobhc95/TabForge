namespace TabForge.Features.DrumsToTab;

// Owns: a small two-layer network (inputs standardised, one ReLU hidden layer, sigmoid outputs) decoded from the packed base64 text the
//   training tool (work/drum-eval) writes: mean, scale, W1, B1, W2, B2 as little-endian floats.
internal sealed record TinyNet(float[] Mean, float[] Scale, float[] W1, float[] B1, float[] W2, float[] B2, int Inputs, int Hidden, int Outputs)
{
    /// <summary>The network packed in <paramref name="packed"/> for <paramref name="inputs"/> inputs and <paramref name="outputs"/>
    /// outputs, or null when there is none or it was trained for another layout.</summary>
    public static TinyNet? Load(string packed, int inputs, int outputs)
    {
        if (string.IsNullOrEmpty(packed)) return null;
        var bytes = Convert.FromBase64String(packed);
        var all = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, all, 0, bytes.Length);
        var hidden = (all.Length - 2 * inputs - outputs) / (inputs + 1 + outputs);
        if (hidden <= 0 || 2 * inputs + hidden * (inputs + 1 + outputs) + outputs != all.Length) return null;
        var o = 0;
        float[] Take(int count) { var a = all.AsSpan(o, count).ToArray(); o += count; return a; }
        return new TinyNet(Take(inputs), Take(inputs), Take(hidden * inputs), Take(hidden), Take(outputs * hidden), Take(outputs), inputs, hidden, outputs);
    }

    public float[] Run(ReadOnlySpan<float> features)
    {
        var x = new float[Inputs];
        for (var i = 0; i < Inputs; i++) x[i] = (features[i] - Mean[i]) * Scale[i];
        var h = new float[Hidden];
        for (var j = 0; j < Hidden; j++)
        {
            var s = B1[j];
            var row = j * Inputs;
            for (var i = 0; i < Inputs; i++) s += W1[row + i] * x[i];
            h[j] = s > 0 ? s : 0;
        }
        var result = new float[Outputs];
        for (var c = 0; c < Outputs; c++)
        {
            var s = B2[c];
            var row = c * Hidden;
            for (var j = 0; j < Hidden; j++) s += W2[row + j] * h[j];
            result[c] = 1 / (1 + MathF.Exp(-s));
        }
        return result;
    }
}
