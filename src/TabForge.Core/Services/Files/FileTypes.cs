namespace TabForge.Services.Files;

// Owns: the list of file types TabForge opens and saves and their extensions.
// Does not own: reading or writing those files.
// Tests: no dedicated test class.
/// <summary>D2: the one list of file types TabForge opens (importer, Explorer association, single-instance hand-off, diagnostics). installer/TabForge.iss repeats it; a self-test compares the two.</summary>
public static class FileTypes
{
    public const string Project = ".tforge";
    /// <summary>TuxGuitar's own old format: named by the open path so it gets its own message, never opened and never in a dialog filter.</summary>
    public const string TuxGuitarGtp = ".gtp";
    public static readonly string[] GuitarPro = { ".gp3", ".gp4", ".gp5", ".gpx", ".gp" };
    public static readonly string[] AllOpenable = { ".gp", ".gp5", ".gp4", ".gp3", ".gpx", ".tforge" };

    /// <summary>MusicXML scores; read by alphaTab like Guitar Pro. Not in <see cref="AllOpenable"/>: those are the Explorer associations and TabForge must not claim every .xml.</summary>
    public static readonly string[] MusicXml = { ".musicxml", ".mxl", ".xml" };
    /// <summary>Standard MIDI files, read by SmfReader. Not in <see cref="AllOpenable"/> either: no Explorer association is added for them.</summary>
    public static readonly string[] Midi = { ".mid", ".midi" };
    /// <summary>TuxGuitar files; read by its own reader in Core, not by the worker. Not in <see cref="AllOpenable"/> and not in <see cref="Importable"/>; FileAssociations adds their Explorer
    /// association.</summary>
    public static readonly IReadOnlyList<string> TuxGuitar = new[] { ".tg" };
    /// <summary>Tab PDFs, read only through File &gt; Import &gt; PDF: not in <see cref="AllOpenable"/>, <see cref="OpenInApp"/> or drag-drop.</summary>
    public static readonly IReadOnlyList<string> Pdf = new[] { ".pdf" };
    /// <summary>Pictures of tab pages (one picture = one song), read only through File &gt; Import like PDFs.</summary>
    public static readonly IReadOnlyList<string> Picture = new[] { ".png", ".jpg", ".jpeg", ".gif", ".svg" };
    /// <summary>The types File &gt; Import reads and nothing else opens: PDFs and pictures.</summary>
    public static readonly IReadOnlyList<string> ImportOnly = Pdf.Concat(Picture).ToArray();
    /// <summary>Everything the import worker reads (Guitar Pro, MusicXML, MIDI, tab PDFs and pictures).</summary>
    public static readonly string[] Importable = GuitarPro.Concat(MusicXml).Concat(Midi).Concat(ImportOnly).ToArray();
    /// <summary>Everything File &gt; Open, drag-drop and the command line accept.</summary>
    public static readonly string[] OpenInApp = AllOpenable.Concat(MusicXml).Concat(Midi).Concat(TuxGuitar).ToArray();

    public static bool IsOpenable(string extension) => Array.Exists(OpenInApp, e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    public static bool IsMusicXml(string extension) => Array.Exists(MusicXml, e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    public static bool IsMidi(string extension) => Array.Exists(Midi, e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    public static bool IsPdf(string extension) => Pdf.Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    public static bool IsPicture(string extension) => Picture.Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    public static bool IsImportOnly(string extension) => ImportOnly.Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
    public static bool IsTuxGuitarGtp(string extension) => TuxGuitarGtp.Equals(extension, StringComparison.OrdinalIgnoreCase);
    public static bool IsTuxGuitar(string extension) => TuxGuitar.Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
}
