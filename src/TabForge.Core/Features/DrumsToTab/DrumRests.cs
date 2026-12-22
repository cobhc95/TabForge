using TabForge.Models;
using TabForge.Services.Bars;
using TabForge.Services.Files;
using TabForge.Services.Music;

namespace TabForge.Features.DrumsToTab;

// Owns: the rests between written drum notes, on straight and triplet grids: each gap is filled so the bar adds up.
// Does not own: the notes and their lengths (DrumImport, DrumNotation).
// Tests: DrumRestTests.
internal static class DrumRests
{
    private const int TicksPerSlot = 240;
    private const int Quarter = TicksPerSlot * MusicTime.SlotsPerQuarter;
    private const int Shortest = TicksPerSlot / 4, TripletStep = TicksPerSlot / 3;

    internal static void Complete(MeasureModel measure, int slots)
    {
        if (!measure.Cells.Any(c => c.Notes.Count != 0)) return;
        var end = slots * TicksPerSlot;
        if (BarTiming.VoiceUsedTicks(measure, 1) >= end) return;

        var written = new List<(double Pos, TabCell Cell)>();
        var cursor = 0;
        foreach (var (_, cell, start) in MusicTime.BeatOnsets(measure.Cells))
        {
            var at = (int)Math.Round(start * TicksPerSlot);
            if (!Fill(written, cursor, at)) return;
            written.Add((start, cell));
            cursor = at + (int)BarTiming.CellTicks(cell).Value;
        }
        // Never move a hit or replace its duration to force a fit.
        if (!Fill(written, cursor, end) || slots + written.Count > InputLimits.MaxCellsPerMeasure) return;
        var cells = BarGrid.WriteBar(written, slots);
        // A rounded triplet rest can put the running cursor just beyond a hit on the grid.
        var index = 0;
        foreach (var (_, cell, start) in MusicTime.BeatOnsets(cells))
        {
            var original = written[index++].Pos;
            if (start != original) cell.RhythmicPosition = original;
        }
        measure.Cells = cells;
    }

    private static bool Fill(List<(double Pos, TabCell Cell)> written, int at, int end)
    {
        while (at < end)
        {
            var gap = end - at;
            bool Fits(int ticks) => gap >= ticks && at % ticks == 0;
            var rest = new TabCell { IsRest = true, WrittenRest = true };
            if (at % TripletStep == 0 && gap >= TripletStep &&
                (at % TicksPerSlot != 0 || gap < Quarter && gap % Shortest != 0))
            {
                // Keep a triplet run on its own grid up to the beat boundary.
                rest.DurationDenominator = Fits(4 * TripletStep) ? 8 : Fits(2 * TripletStep) ? 16 : 32;
                rest.IsTriplet = true;
                rest.TupletNumerator = 3;
                rest.TupletDenominator = 2;
            }
            else if (at % TicksPerSlot == 0 && gap >= TicksPerSlot)
            {
                var size = BarFill.Sizes.First(s => s.Size * TicksPerSlot <= gap && Fits(s.Align * TicksPerSlot));
                rest.DurationDenominator = size.Denominator;
                rest.Dots = size.Dots;
            }
            else if (gap >= Shortest)
            {
                rest.DurationDenominator = Fits(2 * Shortest) ? 32 : 64;
                if (gap % Shortest == Shortest / 2 && gap >= Shortest * 3 / 2) { rest.DurationDenominator = 64; rest.Dots = 1; }
            }
            else return false;
            written.Add((at / (double)TicksPerSlot, rest));
            at += (int)BarTiming.CellTicks(rest).Value;
        }
        return at == end;
    }
}
