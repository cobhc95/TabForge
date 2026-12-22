// Owns: the never-saved note that the tab tooltip and the song stats heading share, as plain text.
// Does not own: deciding when a song is unsaved (the document and the close flow do), or drawing a title.
// Tests: no dedicated test class.
namespace TabForge.Presenters;

/// <summary>Title markers shared by the document tab tooltips and the song stats heading, so they read the same.</summary>
public static class TitleMarkers
{
    /// <summary>Shown after a song's name while it has never been saved: the tab tooltip and the song stats heading.</summary>
    public const string UnsavedNote = " (unsaved)";
}
