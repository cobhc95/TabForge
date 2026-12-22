namespace TabForge.Features.DrumsToTab;

/// <summary>The kit pieces the transcriber tells apart, each written as one General MIDI drum note.</summary>
public enum DrumPiece { Kick, Snare, HatClosed, HatOpen, Crash, Ride, TomHigh, TomMid, TomLow, TomFloor }

// Owns: the piece list, the GM note each piece is written as, and the GM notes folded into each piece when results are scored.
// Does not own: finding the pieces (DrumOnsetNet, DrumHitDetector) or writing them (DrumImport).
// Tests: none of its own.
public static class DrumPieces
{
    public const int Count = 10;

    public static int Midi(DrumPiece piece) => piece switch
    {
        DrumPiece.Kick => 36, DrumPiece.Snare => 38, DrumPiece.HatClosed => 42, DrumPiece.HatOpen => 46, DrumPiece.Crash => 49,
        DrumPiece.Ride => 51, DrumPiece.TomHigh => 48, DrumPiece.TomMid => 47, DrumPiece.TomLow => 45, _ => 43,
    };

    /// <summary>The piece a GM drum note sounds as (side stick counts as snare, splash and china as crash, pedal hat as closed hat); null for
    /// notes outside the kit (claps, cowbell, percussion).</summary>
    public static DrumPiece? FromMidi(int midi) => midi switch
    {
        35 or 36 => DrumPiece.Kick,
        37 or 38 or 40 => DrumPiece.Snare,
        42 or 44 => DrumPiece.HatClosed,
        46 => DrumPiece.HatOpen,
        49 or 52 or 55 or 57 => DrumPiece.Crash,
        51 or 53 or 59 => DrumPiece.Ride,
        48 or 50 => DrumPiece.TomHigh,
        47 => DrumPiece.TomMid,
        45 => DrumPiece.TomLow,
        41 or 43 => DrumPiece.TomFloor,
        _ => null,
    };
}
