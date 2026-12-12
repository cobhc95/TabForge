using System.Text;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Audio.Contracts;

namespace TabForge.Services.Import;

// Owns: cleaning an imported Guitar Pro score's text and impossible note values before the project validator sees it.
// Does not own: the validator's rules (ProjectValidator / InputLimits.IsSafeText), which stay as strict as they are.
// Tests: no dedicated test class.
/// <summary>
/// Real Guitar Pro files carry stray control characters (bytes left from an old encoding) and over-long text in their
/// headers, sections and beat texts, and now and then a note or bend point outside any playable range. The project
/// validator refuses all of these, so the import cleans them first: control characters the validator rejects are
/// removed, text is cut to its <see cref="InputLimits"/> length, notes with an impossible string, fret or pitch are
/// dropped and bend points are dropped or clamped. Nothing is invented: what cannot be kept is left out and counted.
/// </summary>
internal static class GuitarProImportSanitizer
{
    /// <summary>Cleans <paramref name="project"/> in place; returns the status-line notice (lower case, like the other import notices), or null when nothing changed.</summary>
    public static string? Apply(SongProject project)
    {
        var texts = 0;
        var notes = 0;
        var points = 0;

        string Clean(string value, int limit, bool allowLineBreaks = true)
        {
            if (InputLimits.IsSafeText(value, limit, allowLineBreaks)) return value;
            texts++;
            return CleanText(value, limit, allowLineBreaks);
        }
        string? CleanOptional(string? value, int limit) => value is null ? null : Clean(value, limit);

        project.Title = Clean(project.Title ?? "", InputLimits.MaxTitleLength);
        project.Subtitle = Clean(project.Subtitle ?? "", InputLimits.MaxTitleLength);
        project.Artist = Clean(project.Artist ?? "", InputLimits.MaxTitleLength);
        project.Album = Clean(project.Album ?? "", InputLimits.MaxTitleLength);
        project.MusicAuthor = Clean(project.MusicAuthor ?? "", InputLimits.MaxTitleLength);
        project.LyricsAuthor = Clean(project.LyricsAuthor ?? "", InputLimits.MaxTitleLength);
        project.Copyright = Clean(project.Copyright ?? "", InputLimits.MaxTitleLength);
        project.TabAuthor = Clean(project.TabAuthor ?? "", InputLimits.MaxTitleLength);
        project.Instructions = Clean(project.Instructions ?? "", InputLimits.MaxUserTextLength);
        project.Notice = Clean(project.Notice ?? "", InputLimits.MaxNoticeLength);
        project.Lyrics = Clean(project.Lyrics ?? "", InputLimits.MaxLyricsLength);

        foreach (var marker in project.Markers ?? [])
            if (marker is not null) marker.Title = Clean(marker.Title ?? "", InputLimits.MaxTitleLength);

        foreach (var track in project.Tracks)
        {
            track.Name = Clean(track.Name ?? "", InputLimits.MaxTitleLength);
            track.InstrumentName = Clean(track.InstrumentName ?? "", InputLimits.MaxTitleLength);
            var strings = track.StringTunings?.Count ?? 0;
            foreach (var measure in track.Measures)
            {
                if (measure is null) continue;
                measure.SectionName = Clean(measure.SectionName ?? "", InputLimits.MaxTitleLength);
                measure.Directions = Clean(measure.Directions ?? "", InputLimits.MaxUserTextLength);
                foreach (var cell in (measure.Cells ?? new List<TabCell>()).Concat(measure.Voice2Cells ?? new List<TabCell>()))
                {
                    if (cell is null) continue;
                    cell.ChordName = CleanOptional(cell.ChordName, InputLimits.MaxTitleLength);
                    cell.Text = CleanOptional(cell.Text, InputLimits.MaxUserTextLength);
                    cell.Lyrics = Clean(cell.Lyrics ?? "", InputLimits.MaxLyricsLength);
                    if (cell.WhammyPoints is { } whammy) points += CleanCurve(whammy);
                    if (cell.Notes is null) continue;
                    notes += cell.Notes.RemoveAll(note => note is not null && !IsPlayable(note, strings));
                    foreach (var note in cell.Notes)
                    {
                        if (note is null) continue;
                        if (note.Velocity is < 0 or > MidiLimits.Max) note.Velocity = Math.Clamp(note.Velocity, 0, MidiLimits.Max);
                        if (note.SlideTargetMidi is < 0 or > MidiLimits.Max) note.SlideTargetMidi = 0;   // 0 = no target: the slide stays, its unplayable end does not
                        if (note.TrillTargetMidi is < 0 or > MidiLimits.Max) note.TrillTargetMidi = 0;
                        if (note.TrillDurationDenominator is not (0 or 1 or 2 or 4 or 8 or 16 or 32 or 64)) note.TrillDurationDenominator = 0;
                        if (note.BendPoints is { } bend) points += CleanCurve(bend);
                    }
                }
            }
        }

        if (texts == 0 && notes == 0 && points == 0) return null;
        var parts = new List<string>();
        if (texts > 0) parts.Add($"{texts:N0} text {(texts == 1 ? "entry" : "entries")} held unreadable characters or ran over length and {(texts == 1 ? "was" : "were")} cleaned");
        if (notes > 0) parts.Add($"{notes:N0} {(notes == 1 ? "note" : "notes")} with an impossible string, fret or pitch {(notes == 1 ? "was" : "were")} left out");
        if (points > 0) parts.Add($"{points:N0} bend {(points == 1 ? "point" : "points")} out of range {(points == 1 ? "was" : "were")} fixed or left out");
        return string.Join("; ", parts);
    }

    /// <summary>The validator's note rule (string within the tuning, fret 0..MaxFrets, pitch 0..127).</summary>
    private static bool IsPlayable(TabNote note, int strings) =>
        note.StringIndex >= 0 && note.StringIndex < strings &&
        note.Fret is >= 0 and <= InputLimits.MaxFrets && note.MidiValue is >= 0 and <= MidiLimits.Max;

    /// <summary>Drops points that are not numbers or far outside any bend, clamps the offset into the note (0..60) and keeps at most <see cref="InputLimits.MaxCurvePoints"/>; returns how many points changed.</summary>
    private static int CleanCurve(List<BendPointModel> curve)
    {
        var changed = curve.RemoveAll(p => p is null || !double.IsFinite(p.Offset) || !double.IsFinite(p.Value) || Math.Abs(p.Value) > 10_000);
        foreach (var point in curve)
        {
            if (point.Offset is >= 0 and <= 60) continue;
            point.Offset = Math.Clamp(point.Offset, 0, 60);
            changed++;
        }
        if (curve.Count > InputLimits.MaxCurvePoints)
        {
            changed += curve.Count - InputLimits.MaxCurvePoints;
            curve.RemoveRange(InputLimits.MaxCurvePoints, curve.Count - InputLimits.MaxCurvePoints);
        }
        return changed;
    }

    /// <summary>
    /// Removes exactly the characters <see cref="InputLimits.IsSafeText"/> rejects (NUL, and control characters other than
    /// CR, LF and tab when line breaks are allowed), then cuts to <paramref name="limit"/> without splitting a surrogate pair.
    /// </summary>
    internal static string CleanText(string value, int limit, bool allowLineBreaks = true)
    {
        var builder = new StringBuilder(Math.Min(value.Length, limit));
        foreach (var character in value)
        {
            if (character == '\0') continue;
            if (char.IsControl(character) && !(allowLineBreaks && character is '\r' or '\n' or '\t')) continue;
            builder.Append(character);
        }
        if (builder.Length > limit)
        {
            var cut = limit;
            if (cut > 0 && char.IsHighSurrogate(builder[cut - 1])) cut--;
            builder.Length = cut;
        }
        return builder.ToString().TrimEnd();
    }
}
