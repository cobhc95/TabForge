namespace TabForge.Services.Settings;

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
