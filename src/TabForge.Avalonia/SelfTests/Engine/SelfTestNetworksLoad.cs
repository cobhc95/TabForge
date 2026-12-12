using TabForge.Features.DrumsToTab;
using TabForge.Services.Import;

namespace TabForge;

// Owns: the pin that every shipped network's weights match the feature layout its code reads. A layout change without retraining makes a
//   network load as null and its stage silently fall back (or, for the hit finder, find nothing), so it must fail here.
// Does not own: the networks' accuracy (work/drum-eval, work/pdf-eval).
// Tests: TestNetworksLoad.
public static partial class SelfTest
{
    private static void TestNetworksLoad()
    {
        Check("networks: drum hit finder (DrumOnsetModel, both stages)", DrumOnsetModel.IsAvailable);
        Check("networks: drum beat-1 (DrumBeatModel)", DrumBeatModel.IsAvailable);
        Check("networks: drum half-beat (DrumHalfModel)", DrumHalfModel.IsAvailable);
        Check("networks: drum bar length (DrumMeterModel)", DrumMeterModel.IsAvailable);
        Check("networks: drum bar start (DrumPhaseModel)", DrumPhaseModel.IsAvailable);
        Check("networks: drum tempo octave (DrumTempoModel)", DrumTempoModel.IsAvailable);
        Check("networks: drum tempo map (DrumTempoNet)", DrumTempoNet.IsAvailable);
        Check("networks: drum note values (DrumNotation)", DrumNotation.IsAvailable);
        Check("networks: PDF fret digits, marks and letters (DigitNet)", DigitNet.Load() is not null && DigitNet.LoadMarks() is not null && DigitNet.LoadLetters() is not null);
        Check("networks: PDF note heads (HeadNet)", HeadNet.Load() is not null);
        Check("networks: PDF rhythm (RhythmNet)", RhythmNet.Load() is not null);
        Check("networks: PDF techniques (TechNet)", TechNet.Load() is not null);
        Check("networks: PDF legato (LegatoNet)", LegatoNet.Load() is not null);
        Check("networks: PDF denoiser (DenoiseNet)", DenoiseNet.Load() is not null);
    }
}
