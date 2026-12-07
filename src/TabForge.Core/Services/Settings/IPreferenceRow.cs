namespace TabForge.Services.Settings;

// Owns: the read-only view of one settings row that the Preferences page rules need.
// Does not own: the catalogue rows (the app's Preferences catalogue) or the page rules themselves.
// Tests: PreferencesDiscardWindowTests.
/// <summary>What the Preferences page rules read from one settings row; the app's catalogue row provides it.</summary>
public interface IPreferenceRow
{
    string Key { get; }
    string Category { get; }
    string Group { get; }
    string Title { get; }
    int Order { get; }
    bool More { get; }
    string? DependsOn { get; }
    string? DependsOnValue { get; }
    bool IsSwitch { get; }
    bool IsColour { get; }
    object? Value { get; }
}
