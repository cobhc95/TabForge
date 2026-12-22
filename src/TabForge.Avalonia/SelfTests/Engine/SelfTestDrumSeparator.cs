using System;
using System.Linq;
using TabForge.Features.DrumsToTab;

namespace TabForge;

// Owns: the pin that the shipped drum separation model, the drum hit network and ONNX Runtime load and run from the published app (Windows),
//   so a package that lost a model file or the bundled native runtime fails here instead of quietly hiding "Full song" or using the older hit finder.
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

        Check("drums to tab: the hit network is beside the app (Models\\drums-onsets.onnx)", DrumOnsetNet.IsAvailable);
        if (!DrumOnsetNet.IsAvailable) return;
        var kick = new float[rate];   // one low thump half a second in: enough to prove that the features, the network and the decoder agree
        for (var i = 0; i < rate / 4; i++)
        {
            var t = i / (double)rate;
            kick[rate / 2 + i] = (float)(0.9 * Math.Exp(-t * 18) * Math.Sin(2 * Math.PI * (55 * t + 6 * (1 - Math.Exp(-t * 60)))));
        }
        failure = null;
        var found = false;
        try { found = DrumOnsetNet.Detect(kick, rate, null, default).Any(h => h.Piece == DrumPiece.Kick && Math.Abs(h.Seconds - 0.5) < 0.03); }
        catch (Exception ex) { failure = ex; }
        Check("drums to tab: the hit network hears a kick at the right time", found, failure?.GetType().Name + ": " + failure?.Message);
#else
        Skip("drums to tab: separation model loads", "Windows only", "engine");
#endif
    }
}
