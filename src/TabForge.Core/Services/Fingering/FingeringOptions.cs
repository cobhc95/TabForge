namespace TabForge.Services.Fingering;

// Owns: the user options of the fingering engine, the weight set and the style presets.
// Does not own: the cost formulas (FingeringCost) and the search (FingeringEngine).
// Tests: FingeringModelTests.

public enum PositionPreference { Auto, Open, Low, Middle, High }
public enum OpenStringUse { Auto, Prefer, Avoid }
public enum FingeringStyle { Auto, Lead, Rhythm, Fingerstyle, Bass }

public sealed record FingeringOptions
{
    public PositionPreference Position { get; init; }
    public OpenStringUse OpenStrings { get; init; }
    public FingeringStyle Style { get; init; }
    /// <summary>Frets between first and fourth finger from the 5th fret up, 3..6.</summary>
    public int MaxStretch { get; init; } = 4;
    /// <summary>Weight of the learned table; 0 = rules only. No table ships yet, so the engine ignores it.</summary>
    public double LearnedWeight { get; init; }
    /// <summary>Re-finger: up to two bars around the range are read as fixed context.</summary>
    public bool KeepExisting { get; init; }

    /// <summary>The weights of <paramref name="style"/> (never Auto) with this option set's overrides applied.</summary>
    public FingeringWeights Weights(FingeringStyle style)
    {
        var w = FingeringWeights.Preset(style);
        var (low, high) = Position switch
        {
            PositionPreference.Open => (1, 3), PositionPreference.Low => (1, 5), PositionPreference.Middle => (5, 9),
            PositionPreference.High => (9, 15), _ => (0, 0),
        };
        return w with
        {
            MaxStretch = Math.Clamp(MaxStretch, 3, 6),
            RegionLow = low, RegionHigh = high,
            PreferOpen = OpenStrings == OpenStringUse.Prefer || (OpenStrings == OpenStringUse.Auto && w.PreferOpen),
            AvoidOpen = OpenStrings == OpenStringUse.Avoid,
        };
    }
}

/// <summary>Every weight of the cost model (design D section 4.5). Costs are non-negative; lower is better. Starting values, to be tuned
/// by the corpus evaluation.</summary>
public sealed record FingeringWeights
{
    // Emission: how awkward a shape is by itself.
    public double Stretch { get; init; } = 0.4;
    public double Span { get; init; } = 0.3;
    public double SpanBeyond { get; init; } = 3.0;
    public double High { get; init; } = 0.15;
    public double Region { get; init; } = 0.25;
    public double OpenBonus { get; init; } = 0.5;
    public double OpenHighFast { get; init; } = 0.8;
    public double OpenVibrato { get; init; } = 4.0;
    public double BendComfort { get; init; } = 1.0;
    public double PalmMute { get; init; } = 0.6;
    public double SkippedString { get; init; } = 0.5;
    public double Crossing { get; init; } = 1.0;
    // Transition: what moving from one event's state to the next costs.
    public double Shift { get; init; } = 1.0;
    public double StringChange { get; init; } = 0.5;
    public double FingerRoll { get; init; } = 0.3;
    public double LegatoRun { get; init; } = 2.0;
    public double RepeatedPitch { get; init; } = 1.5;
    public double ChordFingerChange { get; init; } = 0.2;
    public double CarryRelease { get; init; } = 1.0;
    /// <summary>Only when the hard rules left an event without a state: a ringing note cut, a tie or legato line broken.</summary>
    public double BrokenRule { get; init; } = 10.0;
    // Reach and preferences.
    public int LowReach { get; init; } = 3;
    public int MaxStretch { get; init; } = 4;
    public int RegionLow { get; init; }
    public int RegionHigh { get; init; }
    public bool PreferOpen { get; init; }
    public bool AvoidOpen { get; init; }

    /// <summary>Frets the hand covers from first to fourth finger at position <paramref name="p"/>: narrower low on the neck.</summary>
    public int Reach(int p) => p < 5 ? LowReach : p <= 12 ? Math.Max(LowReach, MaxStretch) : Math.Max(LowReach, MaxStretch) + 1;

    public static FingeringWeights Preset(FingeringStyle style) => style switch
    {
        FingeringStyle.Lead => new() { Shift = 0.7, StringChange = 0.75, OpenHighFast = 1.6, BendComfort = 1.5 },
        FingeringStyle.Rhythm => new() { PreferOpen = true, High = 0.3, PalmMute = 1.2 },
        FingeringStyle.Fingerstyle => new() { PreferOpen = true, CarryRelease = 2.0, Span = 0.15, SpanBeyond = 1.5 },
        FingeringStyle.Bass => new() { LowReach = 2, StringChange = 0.25, OpenBonus = 0 },
        _ => new(),
    };
}
