using System.Globalization;
using System.Collections.Generic;
using Avalonia.Media.TextFormatting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views.Dialogs;

namespace TabForge.Avalonia.Views.Builtin;

// Owns: the brushes and text the drawn controls of the built-in effect windows share: a theme resource by key, a palette colour (Success, Warning, Danger, Accent)
//   of the theme on screen, and a small muted label. Every colour is a theme or palette key, so both themes and any accent follow.
// Does not own: the controls that draw with them (MeterBar, StateLight, EqCurveView, TransferCurveView).
// Tests: BuiltinEditorWindowTests (shots).
internal static class BuiltinPaint
{
    /// <summary>The brush of a theme resource key (transparent when it does not exist).</summary>
    public static IBrush Theme(Control owner, string key) =>
        owner.TryFindResource(key, owner.ActualThemeVariant, out var found) && found is IBrush brush ? brush : AvaloniaPalette.TransparentBrush;

    /// <summary>The brush of a palette key in the theme variant the control is shown in.</summary>
    public static IBrush Palette(Control owner, string key) => AvaloniaPalette.PaletteBrush(key, owner.ActualThemeVariant == ThemeVariant.Light);
}

// Each graph has a fixed set of ticks and band numbers. Reuse their shaped glyphs until the brush changes.
internal sealed class GraphLabels
{
    private readonly Dictionary<(string Format, double Value), (IBrush Ink, TextLayout Layout)> _labels = new();

    public GraphLabels(Control owner) => owner.DetachedFromVisualTree += (_, _) =>
    {
        foreach (var item in _labels.Values) item.Layout.Dispose();
        _labels.Clear();
    };

    public TextLayout Get(double value, string format, IBrush ink)
    {
        var key = (format, value);
        if (_labels.TryGetValue(key, out var item))
        {
            if (ReferenceEquals(item.Ink, ink)) return item.Layout;
            item.Layout.Dispose();
        }
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        var layout = new TextLayout(text, Typeface.Default, DialogMetrics.FontSize - 2, ink);
        _labels[key] = (ink, layout);
        return layout;
    }

    public TextLayout Frequency(double hz, IBrush ink) =>
        hz >= 1000 ? Get(hz / 1000, "0'k'", ink) : Get(hz, "0", ink);
}
