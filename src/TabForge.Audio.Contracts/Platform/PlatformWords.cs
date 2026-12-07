using System.Text.RegularExpressions;
namespace TabForge.Audio.Contracts.Platform;

// Owns: the Mac wording of fixed interface text (hints, tooltips, Preferences rows, status lines): "Ctrl" becomes "Cmd", the key that
//       stands in for Ctrl there (PrimaryModifier), and "Explorer" becomes "Finder". Windows and Linux get the text exactly as written.
// Does not own: the labels of bindable shortcuts (HotkeyCatalog.Display), which Preferences rows a Mac hides or rewords (SettingsCatalog.Mac).
// Tests: MacWordingTests.
/// <summary>The one place fixed interface text follows the system's words.</summary>
public static partial class PlatformWords
{
    /// <summary>The text as this system words it.</summary>
    public static string For(string text) => For(text, HostSystem.Current);

    /// <summary>The text as <paramref name="os"/> words it: the same string on Windows and Linux; on macOS Ctrl reads Cmd and Explorer reads Finder.</summary>
    public static string For(string text, HostOs os) =>
        os != HostOs.MacOS || string.IsNullOrEmpty(text) ? text : MacWord().Replace(text, m => m.Value == "Ctrl" ? "Cmd" : "Finder");

    // Whole words only: "LeftCtrl" (a key name) and "File Explorer" never occur in shown text; "Ctrl+click", "Ctrl + wheel" and "Explorer's" do.
    [GeneratedRegex(@"\b(?:Ctrl|Explorer)\b", RegexOptions.CultureInvariant)]
    private static partial Regex MacWord();
}
