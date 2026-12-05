using TabForge.Features.TuxGuitar;
using TabForge.Models;
using TabForge.Services.Export;

namespace TabForge.Documents;

// Owns: the list of what a TuxGuitar (.tg) copy changes or leaves out of a song, shown before the copy is written, and the copy with that list.
// Does not own: the bytes (TuxGuitarExporter) or the question (GpExportPreflightWindow).
// Tests: TuxGuitarExportFixTests.
internal static class TuxGuitarLosses
{
    /// <summary>The note technique tags TuxGuitarExporter writes (or that ride on a note flag, the beat or a grace note it writes); every other tag is lost.</summary>
    internal static readonly IReadOnlyList<string> Written = new[]
    {
        TechniqueNames.PalmMute, TechniqueNames.PalmMuteLegacy, TechniqueNames.LetRing, TechniqueNames.Hopo, TechniqueNames.HopoOrigin, TechniqueNames.HopoDestination,
        "Slide", TechniqueNames.LegatoSlide, TechniqueNames.ShiftSlide, TechniqueNames.Vibrato, TechniqueNames.WideVibrato, "Staccato",
        TechniqueNames.Tapping, "LeftTap", TechniqueNames.Pop, TechniqueNames.Slap, TechniqueNames.FadeIn,
        TechniqueNames.Harmonic, TechniqueNames.ArtificialHarmonic, "PinchHarmonic", "TapHarmonic", "SemiHarmonic",
        TechniqueNames.TremoloPick, TechniqueNames.Trill, TechniqueNames.Bend, "Dead", "Accent", "HeavyAccent", "Tie",
        TechniqueNames.PickDown, TechniqueNames.PickUp, TechniqueNames.BrushDown, TechniqueNames.BrushUp, TechniqueNames.ArpeggioDown, TechniqueNames.ArpeggioUp,
        "GraceBefore", "GraceOnBeat",
    };

    /// <summary>The file bytes and what a .tg copy changes or leaves out (built in memory; nothing is written).</summary>
    public static LegacyGpResult Build(SongProject project) => new(TuxGuitarExporter.ToBytes(project), Report(project));

    public static GpPreflightReport Report(SongProject project)
    {
        var loss = new LegacyGpLossLog();
        foreach (var track in project.NotationTracks)
        {
            var name = string.IsNullOrWhiteSpace(track.Name) ? "Track" : track.Name;
            for (var b = 0; b < track.Measures.Count; b++)
                foreach (var cell in track.Measures[b].Cells.Concat(track.Measures[b].Voice2Cells))
                {
                    if (!string.IsNullOrWhiteSpace(cell.ChordName)) loss.Hit("Chord names", "not written", name, b);
                    if (!string.IsNullOrWhiteSpace(cell.Lyrics)) loss.Hit("Lyrics", "not written", name, b);
                    if (cell.Mix is { IsEmpty: false }) loss.Hit("Volume, pan, sound and tempo changes on a beat", "not written; the track keeps its starting mix", name, b);
                    if (cell.Fermata) loss.Hit("Fermata", "not written", name, b);
                    foreach (var note in cell.Notes)
                    {
                        if (note.Ghost) loss.Hit("Ghost notes", "written as plain notes", name, b);
                        foreach (var tag in note.Techniques.Where(t => !Written.Contains(t)))
                            loss.Hit($"Playing technique {tag}", "not written", name, b);
                    }
                }
            for (var b = 0; b < track.Measures.Count; b++)
                if (track.Measures[b].MidBarTempos is { Count: > 0 }) loss.Hit("Tempo changes inside a bar", "not written; the bar keeps its starting tempo", name, b);
        }
        if (!string.IsNullOrWhiteSpace(project.Lyrics)) loss.Hit("Song lyrics (the lyrics sheet)", "not written", "whole song", -1);
        var report = new GpPreflightReport();
        report.Losses.AddRange(loss.ToLosses());
        LegacyGpPreflight.AddAudioLosses(project, report);
        return report;
    }
}
