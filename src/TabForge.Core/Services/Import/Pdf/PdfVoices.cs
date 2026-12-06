namespace TabForge.Services.Import;

// Owns: the rhythm of a picture's bar written in two voices on one staff (stems up and stems down): each voice's values counted on their
//   own, so every column starts where its voices have got to, and the columns merged into the one line of beats a TabForge bar holds.
// Does not own: reading the values (RasterReading.Fill, which gives each beat its voices) or the cells (PdfSongBuilder.Fit).
// Tests: PdfVoicesTests.
/// <summary>Two-voice bars: onsets from each voice's own values.</summary>
internal static class PdfVoices
{
    private const double Slack = 1e-6;

    /// <summary>The onset (in sixteenths) of each beat when the bar holds two voices that each add up to <paramref name="slots"/>; null when it
    /// does not (one voice, a value not read, a column whose voices disagree, or a voice that is short or long).</summary>
    public static List<double>? Onsets(List<PdfBeat> beats, int slots)
    {
        if (!beats.Any(b => b.Voiced is { Count: 2 })) return null;
        double up = 0, down = 0;
        var onsets = new List<double>();
        foreach (var beat in beats)
        {
            if (beat.IsRest)
            {
                if (beat.Denominator <= 0) return null;
                var length = 16.0 / beat.Denominator * (beat.Dots > 0 ? 1.5 : 1);
                // A rest near the middle line belongs to the voice that is behind.
                var upper = beat.RestUp ?? up <= down;
                onsets.Add(upper ? up : down);
                if (upper) up += length;
                else down += length;
                continue;
            }
            if (beat.Voiced is not { Count: > 0 } voiced) return null;
            double? at = null;
            foreach (var (isUp, length) in voiced)
            {
                var start = isUp ? up : down;
                if (length <= 0 || at is { } other && Math.Abs(other - start) > Slack) return null;
                at = start;
            }
            foreach (var (isUp, length) in voiced)
                if (isUp) up += length;
                else down += length;
            onsets.Add(at!.Value);
        }
        return Math.Abs(up - slots) < Slack && Math.Abs(down - slots) < Slack ? onsets : null;
    }

    /// <summary>The beats in onset order, one per onset: a rest that starts with a note is dropped (the other voice sounds there), notes that
    /// start together become one beat.</summary>
    public static (List<PdfBeat> Beats, List<double> Onsets) Merge(List<PdfBeat> beats, List<double> onsets)
    {
        var merged = new List<PdfBeat>();
        var times = new List<double>();
        foreach (var group in beats.Zip(onsets).GroupBy(p => Math.Round(p.Second, 6)).OrderBy(g => g.Key))
        {
            var notes = group.Select(p => p.First).Where(b => !b.IsRest).ToList();
            var beat = notes.Count == 0 ? group.First().First : notes[0];
            foreach (var other in notes.Skip(1))
                beat.Frets.AddRange(other.Frets.Where(f => !beat.Frets.Any(g => g.String == f.String && g.Pitch == f.Pitch && g.Fret == f.Fret)));
            merged.Add(beat);
            times.Add(group.Key);
        }
        return (merged, times);
    }

    /// <summary>The lengths (in sixteenths) a bar may add up to: all its values in a row, and each voice's on its own when it has two.</summary>
    public static IEnumerable<double> Lengths(List<PdfBeat> beats)
    {
        if (beats.Count == 0 || beats.Any(b => b.Denominator <= 0)) yield break;
        yield return beats.Sum(b => 16.0 / b.Denominator * (b.Dots > 0 ? 1.5 : 1) * (b.Tuplet == 3 ? 2.0 / 3 : 1));
        if (!beats.Any(b => b.Voiced is { Count: 2 })) yield break;
        foreach (var upper in new[] { true, false })
            yield return beats.Sum(b => b.IsRest ? b.RestUp == !upper ? 0 : 16.0 / b.Denominator * (b.Dots > 0 ? 1.5 : 1)
                : b.Voiced?.Where(v => v.Up == upper).Sum(v => v.Slots) ?? 0);
    }
}
