using TabForge.Models;

namespace TabForge.Playback.Models;

// Owns: the short playing-technique tag shown above a fretboard marker.
// Does not own: technique detection (ScoreToMidiCompiler.Techniques.cs).
// Tests: TabForge.Avalonia.Tests.TechniqueTagTests.

/// <summary>The short playing-technique tag shown above a fretboard marker.</summary>
public static class TechniqueTag
{
    /// <summary>The tag of a palm-muted note.</summary>
    public const string PalmMute = "P.M.";

    /// <summary>The most telling technique on a note as a compact tag, in priority order. The set is a note's technique set (case-insensitive).</summary>
    public static string? From(ICollection<string> t)
    {
        if (t.Count == 0) return null;
        if (t.Contains("Tapping") || t.Contains("LeftTap")) return "TAP";
        if (t.Contains("TapHarmonic")) return "T.H.";
        if (t.Contains("PinchHarmonic")) return "P.H.";
        if (t.Contains("Harmonic") || t.Contains("ArtificialHarmonic") || t.Contains("SemiHarmonic") || t.Contains("FeedbackHarmonic")) return "HARM";
        if (t.Contains("Slap")) return "SLAP";
        if (t.Contains("Pop")) return "POP";
        var slide = t.Contains("Slide") || t.Contains("LegatoSlide") || t.Contains("ShiftSlide");
        // A beat-level slur (Legato) over a slid note is the slide's slur: the note reads SLIDE, not H/P.
        if (t.Contains("HOPO") || (t.Contains("Legato") && !slide)) return "H/P";
        if (t.Contains("Bend")) return "BEND";
        if (slide) return "SLIDE";
        if (t.Contains("SlideInBelow") || t.Contains("SlideInAbove")) return "SL.IN";
        if (t.Contains("SlideOutUp") || t.Contains("SlideOutDown")) return "SL.OUT";
        if (t.Contains(TechniqueNames.TremoloBar) || t.Contains("TremBarWide")) return "WHAM";
        if (t.Contains("Trill")) return "TRILL";
        if (t.Contains("WideVibrato") || t.Contains("Vibrato")) return "VIB";
        if (t.Contains("TremoloPick")) return "TREM";
        if (t.Contains("PickSlideUp") || t.Contains("PickSlideDown")) return "P.S.";
        if (t.Contains(TechniqueNames.PalmMute) || t.Contains(TechniqueNames.PalmMuteLegacy)) return PalmMute;
        if (t.Contains("LetRing")) return "L.R.";
        return null;
    }

    /// <summary>A chord's stroke: 1 = down (brush, arpeggio, pick stroke or rasgueado), -1 = up, 0 = none or a single note.</summary>
    public static sbyte StrumOf(IReadOnlyCollection<TabForge.Models.TabNote> notes)
    {
        if (notes.Count < 2) return 0;
        foreach (var n in notes)
            if (n.Techniques.Contains("BrushUp") || n.Techniques.Contains("ArpeggioUp") || n.Techniques.Contains("PickUp")) return -1;
        foreach (var n in notes)
            if (n.Techniques.Contains("BrushDown") || n.Techniques.Contains("ArpeggioDown") || n.Techniques.Contains("PickDown") || n.Techniques.Contains("Rasgueado")) return 1;
        return 0;
    }
}
