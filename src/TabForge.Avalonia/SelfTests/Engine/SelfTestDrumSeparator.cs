using System;
using System.Linq;
using TabForge.Features.DrumsToTab;

namespace TabForge;

// Owns: the pin that the shipped drum separation model and ONNX Runtime load and run from the published app (Windows), so a package that
//   lost the model file or the bundled native runtime fails here instead of quietly hiding "Full song" from users.
// Does not own: separation quality (measured by work/drum-eval) or the transcription after it.
// Tests: TestDrumSeparatorLoads.
public static partial class SelfTest
{
    private static void TestDrumSeparatorLoads()
    {
#if WINDOWS
        Check("drums to tab: the separation model is beside the app (Models\\drums-separator.onnx.br)", DrumSeparator.IsAvailable);
        if (!DrumSeparator.IsAvailable) return;
        const int rate = 44100;
        var quiet = new float[rate];   // one second: one chunk through the model, enough to prove the runtime and the model load
        float[]? drums = null;
        Exception? failure = null;
        try { drums = DrumSeparator.Separate(quiet, rate, null, default); }
        catch (Exception ex) { failure = ex; }
        Check("drums to tab: ONNX Runtime runs the separation model", failure is null && drums is { Length: > 0 } && drums.All(float.IsFinite),
            failure?.GetType().Name + ": " + failure?.Message);
#else
        Skip("drums to tab: separation model loads", "Windows only", "engine");
#endif
    }
}
