namespace TabForge.Services.Import;

// Owns: the trained denoiser of grainy page pictures: a small network (each pixel's 7 x 7 neighbourhood of grey, the page's light already
//   evened; 24 hidden units; the clean grey out) whose int8 weights are embedded in DenoiseNetWeights as text, and running it over a page.
//   The weights come from the PDF round-trip harness (work\pdf-eval, "train-denoise"): pages TabForge draws of training songs, each scaled,
//   then blurred and grained, the network learning the same page scaled alone.
// Does not own: deciding a page is grainy (RasterCleanup.Quiet) or any later cleanup.
// Tests: none of its own; measured by the PDF round-trip harness.
/// <summary>The trained page denoiser. It holds no state between imports: <see cref="Load"/> decodes the embedded weights each time.</summary>
internal sealed class DenoiseNet
{
    public const int Size = 7, Inputs = Size * Size, Hidden = 24;
    private const uint Magic = 0x44544654;   // "TFTD"

    private readonly float[] _w1, _b1, _w2, _b2;

    public DenoiseNet(float[] w1, float[] b1, float[] w2, float[] b2) => (_w1, _b1, _w2, _b2) = (w1, b1, w2, b2);

    /// <summary>The embedded network, or null when no weights are embedded.</summary>
    public static DenoiseNet? Load() => Decode(DenoiseNetWeights.Text());

    /// <summary>The neighbourhood of (x, y) as the network is given it: each grey from -1 (black) to 1 (white), the edge repeated beyond the page.</summary>
    public static void Patch(byte[] pixels, int w, int h, int x, int y, float[] into)
    {
        var at = 0;
        for (var dy = -Size / 2; dy <= Size / 2; dy++)
        {
            var row = Math.Clamp(y + dy, 0, h - 1) * w;
            for (var dx = -Size / 2; dx <= Size / 2; dx++) into[at++] = pixels[row + Math.Clamp(x + dx, 0, w - 1)] / 127.5f - 1;
        }
    }

    /// <summary>The clean grey (0 to 1) the network makes of a neighbourhood; <paramref name="hidden"/> receives the hidden units (after ReLU).</summary>
    public float Forward(float[] input, float[] hidden)
    {
        var sum = _b2[0];
        for (var j = 0; j < Hidden; j++)
        {
            var h = _b1[j];
            for (var i = 0; i < Inputs; i++) h += _w1[j * Inputs + i] * input[i];
            hidden[j] = Math.Max(0, h);
            sum += _w2[j] * hidden[j];
        }
        return 1 / (1 + MathF.Exp(-sum));
    }

    /// <summary>The page with every pixel replaced by the network's clean grey (rows in parallel).</summary>
    public GreyImage Apply(GreyImage image, ImportContext context)
    {
        int w = image.Width, h = image.Height;
        var src = image.Pixels;
        var dst = new byte[src.Length];
        Parallel.For(0, h, new ParallelOptions { CancellationToken = context.Guard?.Token ?? CancellationToken.None },
            () => (new float[Inputs], new float[Hidden]), (y, _, buffers) =>
        {
            if (y % 64 == 0) context.Check();
            for (var x = 0; x < w; x++)
            {
                Patch(src, w, h, x, y, buffers.Item1);
                dst[y * w + x] = (byte)Math.Clamp(MathF.Round(255 * Forward(buffers.Item1, buffers.Item2)), 0, 255);
            }
            return buffers;
        }, _ => { });
        context.Check();
        return image with { Pixels = dst };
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
    public static DenoiseNet? Decode(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var bytes = Convert.FromBase64String(text);
        var sizes = new[] { Hidden * Inputs, Hidden, Hidden, 1 };
        if (bytes.Length != 4 + 16 + sizes.Sum()) return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        if (reader.ReadUInt32() != Magic) return null;
        var scales = Enumerable.Range(0, 4).Select(_ => reader.ReadSingle()).ToArray();
        var layers = sizes.Select((n, l) => Enumerable.Range(0, n).Select(_ => reader.ReadSByte() * scales[l]).ToArray()).ToArray();
        return new DenoiseNet(layers[0], layers[1], layers[2], layers[3]);
    }
}
