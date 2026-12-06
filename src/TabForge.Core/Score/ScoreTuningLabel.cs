using TabForge.Models;
using TabForge.Services.Instruments;
using TabForge.Services.Music;

namespace TabForge.Score;

// Owns: the words of the score's tuning label: the tuning's name ("D standard", "Drop C", "Custom"), how far a whole tuning sits from the
//     instrument's standard ("1 step down"), and the string notes low to high ("D G C F A D").
// Does not own: drawing it (ScoreRenderer.DrawTuningBlock), the preset table (TuningPresets).
// Tests: TabForge.Avalonia.Tests.ScoreTuningLabelTests.
internal static class ScoreTuningLabel
{
    /// <summary>The label of <paramref name="tuning"/> (high to low, like <see cref="TrackModel.StringTunings"/>).</summary>
    public static (string Name, string? Shift, string Notes) Describe(IReadOnlyList<int> tuning, bool bass)
    {
        var presets = TuningPresets.For(tuning.Count, bass).ToList();
        var match = presets.FirstOrDefault(p => p.HighToLow.SequenceEqual(tuning))
                    ?? TuningPresets.Catalog.Select(e => e.Preset).FirstOrDefault(p => p.HighToLow.SequenceEqual(tuning));
        var name = match is null ? "Custom" : ShortName(match.Name);
        string? shift = null;
        if (presets.Count > 0 && presets[0].HighToLow.Length == tuning.Count)
        {
            var standard = presets[0].HighToLow;
            var offset = tuning[0] - standard[0];
            if (offset != 0 && tuning.Select((t, i) => t - standard[i]).All(d => d == offset)) shift = Steps(offset);
        }
        var notes = string.Join(" ", tuning.Reverse().Select(Letter));
        return (name, shift, notes);
    }

    // "Standard E" reads "E standard" like the other standards; a parenthesised note list or remark is dropped (the notes line shows them).
    private static string ShortName(string preset)
    {
        var cut = preset.IndexOf(" (", StringComparison.Ordinal);
        var name = cut > 0 ? preset[..cut] : preset;
        if (name.StartsWith("Standard ", StringComparison.Ordinal) && name.Length > 9 && name.IndexOf(' ', 9) < 0) name = name[9..] + " standard";
        return name;
    }

    private static string Steps(int semitones)
    {
        var way = semitones < 0 ? "down" : "up";
        return Math.Abs(semitones) switch
        {
            1 => $"½ step {way}",
            2 => $"1 step {way}",
            3 => $"1½ steps {way}",
            var n => $"{n} semitones {way}",
        };
    }

    private static string Letter(int midi) => MusicTheoryService.NoteName(midi).TrimEnd('-', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
}
