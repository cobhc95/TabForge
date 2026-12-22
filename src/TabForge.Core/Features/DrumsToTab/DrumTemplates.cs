using System.Collections.Immutable;

namespace TabForge.Features.DrumsToTab;

// Owns: the transcriber's tuned numbers: the starting spectrum of each piece, the onset thresholds and the strength-to-velocity curve. Tuned against
//   rendered drum tracks (General MIDI and sampled kits).
// Does not own: reading a recording against them (DrumHitDetector).
// Tests: none of its own.
internal static class DrumTemplates
{
    public const float RiseFloor = 0.3f;
    public const int LookBack = 5;
    public const float OnsetFloor = 0.015f;
    public const float Adaptation = 0.3f;
    public const int AdaptPasses = 6;
    public const double Whitening = 1.0;

    // Each piece's attack spectrum over the standard 40 bands (30 Hz to 16 kHz, log spaced), measured from General MIDI single hits.
    // Several per piece where General MIDI has several sounds for it (two kicks; snare, electric snare and side stick; closed and pedal
    // hat; crash, crash 2, china and splash; ride and bell; the six toms), so a kit's own sound starts near one of them.
    public static readonly ImmutableArray<(DrumPiece Piece, ImmutableArray<float> Spectrum)> Measured =
    [
        (DrumPiece.Kick, [0.153f, 0.153f, 0.153f, 0.295f, 0.295f, 0.391f, 0.391f, 0.392f, 0.392f, 0.304f, 0.186f, 0.091f, 0.040f, 0.032f,
            0.038f, 0.026f, 0.011f, 0.008f, 0.006f, 0.002f, 0.004f, 0.004f, 0.004f, 0.004f, 0.004f, 0.007f, 0.004f, 0.005f, 0.005f, 0.008f, 0.012f,
            0.016f, 0.009f, 0.003f, 0.003f, 0.002f, 0.001f, 0.002f, 0.001f, 0.001f]),   // GM 36
        (DrumPiece.Kick, [0.281f, 0.281f, 0.281f, 0.356f, 0.356f, 0.361f, 0.361f, 0.301f, 0.301f, 0.209f, 0.128f, 0.063f, 0.033f, 0.024f,
            0.010f, 0.002f, 0.002f, 0.005f, 0.007f, 0.009f, 0.011f, 0.011f, 0.012f, 0.010f, 0.008f, 0.004f, 0.003f, 0.007f, 0.009f, 0.013f, 0.010f,
            0.005f, 0.006f, 0.006f, 0.002f, 0.001f, 0.001f, 0.001f, 0.000f, 0.000f]),   // GM 35
        (DrumPiece.Snare, [0.025f, 0.025f, 0.025f, 0.063f, 0.063f, 0.187f, 0.187f, 0.351f, 0.351f, 0.464f, 0.482f, 0.342f, 0.210f,
            0.147f, 0.113f, 0.091f, 0.101f, 0.056f, 0.036f, 0.017f, 0.018f, 0.017f, 0.021f, 0.030f, 0.036f, 0.018f, 0.017f, 0.016f, 0.011f, 0.017f,
            0.034f, 0.014f, 0.020f, 0.013f, 0.011f, 0.011f, 0.007f, 0.004f, 0.004f, 0.004f]),   // GM 38
        (DrumPiece.Snare, [0.023f, 0.023f, 0.023f, 0.040f, 0.040f, 0.076f, 0.076f, 0.126f, 0.126f, 0.208f, 0.324f, 0.491f, 0.554f,
            0.342f, 0.131f, 0.132f, 0.109f, 0.207f, 0.162f, 0.029f, 0.068f, 0.071f, 0.033f, 0.032f, 0.039f, 0.017f, 0.053f, 0.039f, 0.021f, 0.025f,
            0.018f, 0.022f, 0.017f, 0.013f, 0.014f, 0.009f, 0.009f, 0.007f, 0.005f, 0.004f]),   // GM 40
        (DrumPiece.Snare, [0.047f, 0.047f, 0.047f, 0.059f, 0.059f, 0.064f, 0.064f, 0.091f, 0.091f, 0.150f, 0.260f, 0.434f, 0.447f,
            0.326f, 0.164f, 0.077f, 0.089f, 0.177f, 0.142f, 0.140f, 0.069f, 0.215f, 0.159f, 0.069f, 0.093f, 0.110f, 0.309f, 0.112f, 0.097f, 0.135f,
            0.070f, 0.057f, 0.104f, 0.050f, 0.050f, 0.045f, 0.025f, 0.011f, 0.013f, 0.015f]),   // GM 37
        (DrumPiece.HatClosed, [0.066f, 0.066f, 0.066f, 0.063f, 0.063f, 0.055f, 0.055f, 0.044f, 0.044f, 0.035f, 0.031f, 0.033f, 0.038f,
            0.053f, 0.130f, 0.243f, 0.238f, 0.271f, 0.265f, 0.326f, 0.115f, 0.107f, 0.143f, 0.100f, 0.142f, 0.046f, 0.079f, 0.072f, 0.092f, 0.061f,
            0.211f, 0.100f, 0.183f, 0.180f, 0.240f, 0.163f, 0.257f, 0.405f, 0.195f, 0.061f]),   // GM 42
        (DrumPiece.HatClosed, [0.016f, 0.016f, 0.016f, 0.017f, 0.017f, 0.021f, 0.021f, 0.023f, 0.023f, 0.022f, 0.020f, 0.018f, 0.021f,
            0.063f, 0.152f, 0.254f, 0.161f, 0.162f, 0.291f, 0.287f, 0.136f, 0.100f, 0.160f, 0.104f, 0.129f, 0.050f, 0.046f, 0.077f, 0.095f, 0.069f,
            0.227f, 0.104f, 0.235f, 0.202f, 0.194f, 0.189f, 0.269f, 0.473f, 0.211f, 0.064f]),   // GM 44
        (DrumPiece.HatOpen, [0.033f, 0.033f, 0.033f, 0.038f, 0.038f, 0.040f, 0.040f, 0.038f, 0.038f, 0.031f, 0.023f, 0.026f, 0.037f,
            0.046f, 0.042f, 0.042f, 0.096f, 0.286f, 0.339f, 0.202f, 0.210f, 0.048f, 0.444f, 0.092f, 0.130f, 0.075f, 0.037f, 0.038f, 0.213f, 0.054f,
            0.123f, 0.079f, 0.349f, 0.130f, 0.045f, 0.138f, 0.080f, 0.115f, 0.074f, 0.019f]),   // GM 46
        (DrumPiece.Crash, [0.049f, 0.049f, 0.049f, 0.090f, 0.090f, 0.095f, 0.095f, 0.077f, 0.077f, 0.047f, 0.037f, 0.025f, 0.025f,
            0.015f, 0.051f, 0.075f, 0.087f, 0.256f, 0.283f, 0.166f, 0.315f, 0.125f, 0.187f, 0.050f, 0.113f, 0.121f, 0.175f, 0.099f, 0.092f, 0.057f,
            0.105f, 0.172f, 0.211f, 0.249f, 0.201f, 0.287f, 0.120f, 0.014f, 0.023f, 0.055f]),   // GM 49
        (DrumPiece.Crash, [0.074f, 0.074f, 0.074f, 0.084f, 0.084f, 0.054f, 0.054f, 0.050f, 0.050f, 0.036f, 0.038f, 0.022f, 0.026f,
            0.026f, 0.028f, 0.043f, 0.061f, 0.179f, 0.184f, 0.148f, 0.270f, 0.147f, 0.147f, 0.102f, 0.048f, 0.293f, 0.062f, 0.158f, 0.078f, 0.070f,
            0.137f, 0.374f, 0.159f, 0.218f, 0.233f, 0.081f, 0.083f, 0.061f, 0.021f, 0.019f]),   // GM 57
        (DrumPiece.Crash, [0.031f, 0.031f, 0.031f, 0.046f, 0.046f, 0.053f, 0.053f, 0.056f, 0.056f, 0.070f, 0.081f, 0.076f, 0.083f,
            0.053f, 0.051f, 0.039f, 0.051f, 0.032f, 0.055f, 0.200f, 0.333f, 0.250f, 0.209f, 0.179f, 0.192f, 0.286f, 0.341f, 0.178f, 0.149f, 0.171f,
            0.091f, 0.146f, 0.092f, 0.043f, 0.028f, 0.042f, 0.021f, 0.008f, 0.013f, 0.004f]),   // GM 52
        (DrumPiece.Crash, [0.050f, 0.050f, 0.050f, 0.109f, 0.109f, 0.142f, 0.142f, 0.151f, 0.151f, 0.149f, 0.131f, 0.057f, 0.039f,
            0.030f, 0.023f, 0.028f, 0.033f, 0.048f, 0.066f, 0.043f, 0.141f, 0.178f, 0.055f, 0.276f, 0.066f, 0.124f, 0.063f, 0.063f, 0.184f, 0.131f,
            0.305f, 0.018f, 0.057f, 0.219f, 0.056f, 0.260f, 0.390f, 0.119f, 0.115f, 0.191f]),   // GM 55
        (DrumPiece.Ride, [0.013f, 0.013f, 0.013f, 0.025f, 0.025f, 0.042f, 0.042f, 0.060f, 0.060f, 0.057f, 0.055f, 0.064f, 0.077f, 0.133f,
            0.268f, 0.509f, 0.437f, 0.094f, 0.061f, 0.062f, 0.113f, 0.088f, 0.077f, 0.071f, 0.054f, 0.024f, 0.035f, 0.119f, 0.084f, 0.073f, 0.082f,
            0.072f, 0.161f, 0.144f, 0.097f, 0.135f, 0.213f, 0.145f, 0.097f, 0.054f]),   // GM 51
        (DrumPiece.Ride, [0.088f, 0.088f, 0.088f, 0.072f, 0.072f, 0.047f, 0.047f, 0.031f, 0.031f, 0.033f, 0.037f, 0.039f, 0.050f, 0.069f,
            0.170f, 0.185f, 0.338f, 0.073f, 0.058f, 0.058f, 0.045f, 0.054f, 0.028f, 0.028f, 0.055f, 0.103f, 0.057f, 0.081f, 0.077f, 0.161f, 0.416f,
            0.289f, 0.127f, 0.241f, 0.118f, 0.092f, 0.080f, 0.031f, 0.018f, 0.001f]),   // GM 53
        (DrumPiece.TomHigh, [0.036f, 0.036f, 0.036f, 0.051f, 0.051f, 0.070f, 0.070f, 0.090f, 0.090f, 0.117f, 0.167f, 0.316f, 0.534f,
            0.618f, 0.353f, 0.081f, 0.053f, 0.036f, 0.016f, 0.046f, 0.082f, 0.058f, 0.027f, 0.014f, 0.021f, 0.049f, 0.038f, 0.015f, 0.020f, 0.026f,
            0.032f, 0.016f, 0.019f, 0.016f, 0.010f, 0.015f, 0.014f, 0.012f, 0.005f, 0.007f]),   // GM 50
        (DrumPiece.TomHigh, [0.044f, 0.044f, 0.044f, 0.062f, 0.062f, 0.093f, 0.093f, 0.143f, 0.143f, 0.232f, 0.378f, 0.580f, 0.528f,
            0.261f, 0.074f, 0.052f, 0.026f, 0.017f, 0.056f, 0.084f, 0.034f, 0.020f, 0.019f, 0.032f, 0.056f, 0.029f, 0.014f, 0.028f, 0.032f, 0.021f,
            0.025f, 0.014f, 0.011f, 0.013f, 0.018f, 0.014f, 0.009f, 0.008f, 0.005f, 0.002f]),   // GM 48
        (DrumPiece.TomMid, [0.054f, 0.054f, 0.054f, 0.086f, 0.086f, 0.161f, 0.161f, 0.271f, 0.271f, 0.416f, 0.533f, 0.472f, 0.231f,
            0.089f, 0.067f, 0.039f, 0.026f, 0.077f, 0.099f, 0.035f, 0.021f, 0.024f, 0.042f, 0.067f, 0.027f, 0.020f, 0.030f, 0.038f, 0.023f, 0.031f,
            0.015f, 0.012f, 0.015f, 0.023f, 0.017f, 0.009f, 0.009f, 0.006f, 0.002f, 0.001f]),   // GM 47
        (DrumPiece.TomLow, [0.071f, 0.071f, 0.071f, 0.158f, 0.158f, 0.281f, 0.281f, 0.404f, 0.404f, 0.457f, 0.398f, 0.204f, 0.081f,
            0.060f, 0.034f, 0.046f, 0.101f, 0.067f, 0.030f, 0.020f, 0.021f, 0.063f, 0.052f, 0.023f, 0.022f, 0.030f, 0.038f, 0.020f, 0.029f, 0.016f,
            0.012f, 0.023f, 0.018f, 0.015f, 0.007f, 0.008f, 0.004f, 0.001f, 0.000f, 0.000f]),   // GM 45
        (DrumPiece.TomFloor, [0.129f, 0.129f, 0.129f, 0.247f, 0.247f, 0.362f, 0.362f, 0.410f, 0.410f, 0.360f, 0.233f, 0.097f, 0.054f,
            0.038f, 0.051f, 0.100f, 0.056f, 0.028f, 0.021f, 0.023f, 0.072f, 0.052f, 0.024f, 0.025f, 0.034f, 0.034f, 0.027f, 0.028f, 0.016f, 0.015f,
            0.025f, 0.019f, 0.017f, 0.008f, 0.009f, 0.004f, 0.001f, 0.000f, 0.001f, 0.002f]),   // GM 43
        (DrumPiece.TomFloor, [0.242f, 0.242f, 0.242f, 0.351f, 0.351f, 0.383f, 0.383f, 0.308f, 0.308f, 0.184f, 0.113f, 0.061f, 0.050f,
            0.086f, 0.105f, 0.045f, 0.027f, 0.026f, 0.049f, 0.086f, 0.041f, 0.024f, 0.027f, 0.043f, 0.027f, 0.043f, 0.016f, 0.013f, 0.019f, 0.034f,
            0.019f, 0.010f, 0.010f, 0.008f, 0.002f, 0.001f, 0.000f, 0.001f, 0.002f, 0.001f]),   // GM 41
    ];

    /// <summary>Unit-length starting spectra for bands centred at <paramref name="centreHz"/> (the measured ones, read off by log frequency
    /// when the recording's rate gives other bands).</summary>
    public static float[][] Fitted(double[] centreHz)
    {
        var top = Math.Min(16000, 44100 * 0.47);
        var result = new float[Measured.Length][];
        for (var k = 0; k < Measured.Length; k++)
        {
            var v = new float[centreHz.Length];
            for (var b = 0; b < v.Length; b++)
            {
                var pos = Math.Clamp(Math.Log(centreHz[b] / 30) / Math.Log(top / 30) * 40 - 0.5, 0, 39);
                var i = (int)pos;
                var j = Math.Min(39, i + 1);
                v[b] = (float)(Measured[k].Spectrum[i] + (Measured[k].Spectrum[j] - Measured[k].Spectrum[i]) * (pos - i)) + 1e-3f;
            }
            DrumHitDetector.Normalise(v);
            result[k] = v;
        }
        return result;
    }

    /// <summary>MIDI velocity for a strength relative to the piece's typical loud hit (1 = typical).</summary>
    public static int Velocity(float strength) => Math.Clamp((int)Math.Round(115 * Math.Pow(Math.Max(strength, 1e-4f), 0.5)), 1, 127);
}
