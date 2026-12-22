namespace TabForge.Services.Import;

// Owns: the metre and note lengths of a small-print piano piece built on a repeated broken chord.
// Does not own: any other rhythm (RasterRhythm).
// Tests: PdfGrandStaffTests.
// A repeated broken chord can span both hands. Reading each in isolation starts the second note too early.
internal static class SmallPianoRhythm
{
    public static (int Numerator, int Denominator)? Infer(List<PdfSystem> systems, List<PdfBar> bars)
    {
        if (systems.Any(s => s.Units.Count != 2 || !s.Units[0].Tab.SmallPiano)) return null;
        if (bars.Count < 3 || !bars.Take(3).All(Arpeggio)) return null;
        foreach (var bar in bars.Where(Arpeggio))
        {
            var melody = bar.Beats[0]!;
            var bass = bar.Beats[1]![0];
            bass.Denominator = 2;
            bass.Dots = 1;
            bass.Voiced = null;
            bass.Odds = null;
            foreach (var note in melody)
            {
                note.Denominator = 8;
                note.Dots = 0;
                note.Voiced = null;
                note.Odds = null;
            }
            melody.Insert(0, new PdfBeat { X = bass.X, Denominator = 8 });
        }
        return (6, 8);
    }

    private static bool Arpeggio(PdfBar bar)
    {
        if (bar.Beats[0] is not { Count: 5 } melody || bar.Beats[1] is not { Count: 1 } bass) return false;
        var notes = bass.Concat(melody).ToArray();
        if (notes.Any(n => n.IsRest || n.Tied || n.Frets.Count != 1 || n.Tuplet != 0)) return false;
        var step = (notes[^1].X - notes[0].X) / 5;
        return step > 0 && notes.Select((n, i) => Math.Abs(n.X - notes[0].X - i * step)).Max() < step * 0.35;
    }
}
