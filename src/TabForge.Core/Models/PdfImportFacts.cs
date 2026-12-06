using System.Globalization;

namespace TabForge.Models;

/// <summary>How a PDF or picture import read its file.</summary>
public enum PdfReadKind
{
    /// <summary>The drawn text of the page (a Guitar Pro PDF export).</summary>
    Vector,
    /// <summary>Pictures of the pages (a TabForge export, a scan) or a picture file.</summary>
    Pictures,
    /// <summary>The TabForge song a TabForge PDF export carries: exact.</summary>
    AttachedSong,
}

// Owns: the facts of one PDF or picture import the import prompt shows beside the song (how it was read, pages, bars to check, staves
//   that held notation only), and carrying them from the import worker as one tagged notice that the open takes back out of the notices.
// Does not own: reading the file (PdfScoreImport), the review list and its text (PdfSongBuilder) or the prompt (PdfImportPromptPresenter).
// Tests: TabForge.Avalonia.Tests.PdfImportPromptTests.
/// <summary>What a PDF import found besides the song.</summary>
/// <param name="FlaggedBars">The bars with at least one review item.</param>
/// <param name="NotationOnlyStaves">The most staves with notation and no tab in one system (they give no track).</param>
public sealed record PdfImportFacts(PdfReadKind Kind, int Pages, int FlaggedBars, int NotationOnlyStaves)
{
    // A control character starts the tag, so no notice a person reads can begin with it.
    private const string Tag = "\u0001pdf-facts ";

    /// <summary>The tracks (0-based) read from notation with no tab: their frets were chosen by TabForge.</summary>
    public IReadOnlyList<int> FromNotation { get; init; } = Array.Empty<int>();

    public bool Equals(PdfImportFacts? other) => other is not null && Kind == other.Kind && Pages == other.Pages && FlaggedBars == other.FlaggedBars
        && NotationOnlyStaves == other.NotationOnlyStaves && FromNotation.SequenceEqual(other.FromNotation);

    public override int GetHashCode() => HashCode.Combine(Kind, Pages, FlaggedBars, NotationOnlyStaves, FromNotation.Count);

    /// <summary>The facts as the notice line the worker sends (the notation tracks last, comma-separated, "-" for none).</summary>
    public string ToNotice() => FormattableString.Invariant($"{Tag}{(int)Kind} {Pages} {FlaggedBars} {NotationOnlyStaves} ")
        + (FromNotation.Count == 0 ? "-" : string.Join(",", FromNotation.Select(t => t.ToString(CultureInfo.InvariantCulture))));

    /// <summary>Takes the facts line out of <paramref name="notices"/> (null when there is none or it does not parse).</summary>
    public static PdfImportFacts? Take(List<string> notices)
    {
        var at = notices.FindIndex(n => n.StartsWith(Tag, StringComparison.Ordinal));
        if (at < 0) return null;
        var parts = notices[at][Tag.Length..].Split(' ');
        notices.RemoveAt(at);
        if (parts.Length is not (4 or 5)) return null;
        var numbers = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] < 0) return null;
        var notation = new List<int>();
        if (parts.Length == 5 && parts[4] != "-")
            foreach (var part in parts[4].Split(','))
            {
                if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) || t < 0) return null;
                notation.Add(t);
            }
        return Enum.IsDefined((PdfReadKind)numbers[0])
            ? new PdfImportFacts((PdfReadKind)numbers[0], numbers[1], numbers[2], numbers[3]) { FromNotation = notation }
            : null;
    }
}
