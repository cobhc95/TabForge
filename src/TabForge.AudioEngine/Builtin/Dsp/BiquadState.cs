using TabForge.Audio.Contracts.Builtin;

namespace TabForge.AudioEngine.Builtin.Dsp;

// Owns: the memory of one channel through one filter section on the audio thread.
// Does not own: the coefficients and their response (BiquadCoef in Contracts), smoothing of the controls (Smoothed).
// Tests: BuiltinEqTests.

/// <summary>The memory of one channel through one section (transposed direct form II, double precision, denormals flushed).</summary>
public struct BiquadState
{
    private double _z1, _z2;

    public double Process(in BiquadCoef c, double x)
    {
        var y = c.B0 * x + _z1;
        _z1 = DspMath.Flush(c.B1 * x - c.A1 * y + _z2);
        _z2 = DspMath.Flush(c.B2 * x - c.A2 * y);
        return y;
    }

    public void Reset() => _z1 = _z2 = 0;
}
