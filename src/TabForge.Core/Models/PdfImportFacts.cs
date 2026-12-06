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

    /// <summary>The facts as the notice line the worker sends.</summary>
    public string ToNotice() => FormattableString.Invariant($"{Tag}{(int)Kind} {Pages} {FlaggedBars} {NotationOnlyStaves}");

    /// <summary>Takes the facts line out of <paramref name="notices"/> (null when there is none or it does not parse).</summary>
    public static PdfImportFacts? Take(List<string> notices)
    {
        var at = notices.FindIndex(n => n.StartsWith(Tag, StringComparison.Ordinal));
        if (at < 0) return null;
        var parts = notices[at][Tag.Length..].Split(' ');
        notices.RemoveAt(at);
        if (parts.Length != 4) return null;
        var numbers = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] < 0) return null;
        return Enum.IsDefined((PdfReadKind)numbers[0]) ? new PdfImportFacts((PdfReadKind)numbers[0], numbers[1], numbers[2], numbers[3]) : null;
    }
}
