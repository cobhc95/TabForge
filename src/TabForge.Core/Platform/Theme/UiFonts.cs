// Owns: the shared font entry point: the interface and mono typefaces from the appearance.
// Does not own: the appearance values (AppearanceSettings) or the configured score style (ScoreText.Font).
// Tests: UiFontsTests.

using TabForge.Services.Settings;

namespace TabForge.Platform.Theme;

/// <summary>A typeface: the family, the size in points, the OpenType weight and the italic flag.</summary>
public readonly record struct UiFont(string Family, double Size, int Weight = 400, bool Italic = false);

/// <summary>
/// The shared font entry point. The interface and icon sizes read the appearance live; the mono family is the one fixed
/// tab-digits family, owned here so every site names it.
/// </summary>
public static class UiFonts
{
    /// <summary>The interface typeface from the appearance.</summary>
    public static UiFont Ui(AppearanceSettings appearance) =>
        new UiFont(appearance.FontFamily, appearance.FontSize);

    /// <summary>The fixed-width family for tab digits and log text: Consolas, or JetBrains Mono with the bundled fonts (see FontProvider).</summary>
    public static string MonoFamily(FontProvider fonts) => fonts.Mono;

    /// <summary>The icon glyph size from the appearance, in device-independent pixels.</summary>
    public static double IconSize(AppearanceSettings appearance) => appearance.IconSize;

    /// <summary>The toolbar icon size in DIP when the appearance gives none (14).</summary>
    public const double DefaultIconSize = 14;

    /// <summary>The appearance's icon size kept in 10..22 DIP (the default when it is not a number); the app stores it once per Apply.</summary>
    public static double ClampedIconSize(AppearanceSettings appearance) =>
        double.IsFinite(appearance.IconSize) ? Math.Clamp(appearance.IconSize, 10, 22) : DefaultIconSize;
}
