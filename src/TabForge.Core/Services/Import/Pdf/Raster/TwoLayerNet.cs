namespace TabForge.Services.Import;

// Owns: the arithmetic the small PDF classifiers share: one hidden layer (ReLU), then a probability per class (softmax).
// Does not own: the weights, the patch each network looks at and what its classes mean (DigitNet, HeadNet, LegatoNet, RhythmNet).
// Tests: none of its own; measured by the PDF round-trip harness.
/// <summary>One forward pass of a network with one hidden layer.</summary>
internal static class TwoLayerNet
{
    /// <summary>Fills <paramref name="hidden"/> (its length is the layer's size) and <paramref name="output"/> (one probability per class) for <paramref name="input"/>.</summary>
    public static float[] Forward(float[] input, int inputs, float[] w1, float[] b1, float[] w2, float[] b2, float[] hidden, float[] output)
    {
        for (var j = 0; j < b1.Length; j++)
        {
            var sum = b1[j];
            for (var i = 0; i < inputs; i++) sum += w1[j * inputs + i] * input[i];
            hidden[j] = Math.Max(0, sum);
        }
        var most = float.MinValue;
        for (var k = 0; k < b2.Length; k++)
        {
            var sum = b2[k];
            for (var j = 0; j < b1.Length; j++) sum += w2[k * b1.Length + j] * hidden[j];
            output[k] = sum;
            most = Math.Max(most, sum);
        }
        var total = 0f;
        for (var k = 0; k < b2.Length; k++) total += output[k] = MathF.Exp(output[k] - most);
        for (var k = 0; k < b2.Length; k++) output[k] /= total;
        return output;
    }
}
