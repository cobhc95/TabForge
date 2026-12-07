namespace TabForge.Services.Settings;

// Owns: the stored values of the FX preset load choice (Ask, Always replace, Always add) and their normalising.
// Does not own: the settings row (the Preferences catalogue) or loading a preset (the FX chain).
// Tests: FxPresetLoadTests.
/// <summary>The stored setting for the "Ask / Always replace / Always add" row on Settings &gt; Audio &amp; Plug-ins.</summary>
public static class FxPresetLoadChoice
{
    public const string Ask = "Ask", Replace = "Always replace", Add = "Always add";
    public static string[] Labels => new[] { Ask, Replace, Add };

    /// <summary>The stored text as one of the three labels; anything else is Ask.</summary>
    public static string Normalize(string? stored) =>
        string.Equals(stored, Replace, StringComparison.OrdinalIgnoreCase) ? Replace
        : string.Equals(stored, Add, StringComparison.OrdinalIgnoreCase) ? Add
        : Ask;

    public static string FromLabel(string? label) => Normalize(label);

    public static string ToLabel(string? stored) => Normalize(stored);
}
