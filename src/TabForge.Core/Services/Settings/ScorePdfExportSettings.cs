namespace TabForge.Services.Settings;

// Owns: the last-used File > Export PDF choices (stored in the app settings).
// Does not own: the choices' texts and rules (Presenters ScorePdfExportPresenter), the window (Views ScorePdfExportWindow) or the export.
// Tests: ScorePdfExportPresenterTests.
/// <summary>Last-used File > Export PDF options; 0 means not chosen yet, so the window uses its own default.</summary>
public sealed class ScorePdfExportSettings
{
    /// <summary>1 band score, 2 parts one after another, 3 one file per track.</summary>
    public int Output { get; set; }
    /// <summary>1 tab and notation, 2 tab only, 3 notation only.</summary>
    public int Show { get; set; }
    /// <summary>The page size in percent (60 to 160).</summary>
    public int Size { get; set; }
    /// <summary>True when the song is not to be attached to the PDF (attaching it, the default, lets TabForge import the PDF exactly).</summary>
    public bool LeaveSongOut { get; set; }
}
