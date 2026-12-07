// Owns: the density-scaled chrome size resources (control paddings, min heights, tab and menu bar heights) set once in the application resources.
// Does not own: the factors (UiDensity), the styles that read the keys (AvaloniaFormControlStyles, AvaloniaMenuTemplates), or notation and timeline sizes.
// Tests: UiMetricsTests, ThemeSettingsBindingTests.
using Avalonia;
using Avalonia.Controls;
using TabForge.Platform.Theme;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Metrics;

/// <summary>Publishes the chrome padding and height resources for the appearance density; styles bind them with DynamicResource so Apply updates every open window at once.</summary>
public static class UiDensityResources
{
    public const string ButtonPad = "DensButtonPad", TextBoxPad = "DensTextBoxPad", ComboPad = "DensComboPad", ListPad = "DensListPad",
        MenuItemPad = "DensMenuItemPad", ControlMinHeight = "DensControlMinHeight", TabHeight = "DensTabHeight", TabPad = "DensTabPad",
        MenuBarHeight = "DensMenuBarHeight", MenuInnerHeight = "DensMenuInnerHeight", Factor = "DensFactor",
        PaletteButton = "DensPaletteButton", PaletteGap = "DensPaletteGap", PaneMargin = "DensPaneMargin", PanePad = "DensPanePad", GroupGap = "DensGroupGap";

    /// <summary>
    /// Sets every key in <paramref name="resources"/> from the density of <paramref name="appearance"/>; Comfortable gives the base values exactly.
    /// A key that already holds its value is left alone: each assignment makes Avalonia notify the whole element tree.
    /// </summary>
    public static void Publish(IResourceDictionary resources, AppearanceSettings appearance)
    {
        var pad = UiDensity.Of(appearance).Pad;
        Set(resources, ButtonPad, Scaled(8, 3, pad));
        Set(resources, TextBoxPad, Scaled(5, 3, pad));
        Set(resources, ComboPad, Scaled(6, 2, pad));
        Set(resources, ListPad, Scaled(5, 3, pad));
        Set(resources, MenuItemPad, Scaled(8, 5, pad, 10));
        Set(resources, TabPad, Scaled(12, 0, pad));
        Set(resources, ControlMinHeight, UiMetrics.Row(24, appearance));
        Set(resources, TabHeight, UiMetrics.Bar(34, appearance));
        Set(resources, MenuBarHeight, UiMetrics.Bar(MainWindowMenu.BarHeight, appearance));
        Set(resources, MenuInnerHeight, UiMetrics.Bar(MainWindowMenu.BarHeight - 1, appearance));
        Set(resources, Factor, pad);
        Set(resources, PaletteButton, UiMetrics.Bar(36, appearance));
        Set(resources, PaletteGap, UiMetrics.Sides(1, 1, 1, 1, pad));
        Set(resources, PaneMargin, UiMetrics.Sides(8, 8, 8, 8, pad));
        Set(resources, PanePad, UiMetrics.Sides(7, 7, 7, 7, pad));
        Set(resources, GroupGap, UiMetrics.Sides(0, 0, 0, 6, pad));
        Set(resources, "TextControlThemeMinHeight", UiMetrics.Row(24, appearance));
        Set(resources, "TextControlThemePadding", Scaled(5, 3, pad));
    }

    /// <summary>Assigns <paramref name="value"/> to <paramref name="key"/> unless the dictionary's own entry already equals it.</summary>
    internal static void Set(IResourceDictionary resources, string key, object value)
    {
        if (resources.TryGetValue(key, out var held) && Equals(held, value)) return;
        resources[key] = value;
    }

    private static Thickness Scaled(double x, double y, double factor, double right = double.NaN) =>
        new(x * factor, y * factor, (double.IsNaN(right) ? x : right) * factor, y * factor);
}
