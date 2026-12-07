using System;
using Avalonia.Media;
using Avalonia.Styling;
using TabForge.Audio.Metering;
using TabForge.Avalonia.Platform;
using TabForge.Platform;
using TabForge.Platform.Theme;

namespace TabForge.Avalonia.Views.Meters;

// Owns: the drawing of the master meter through IDrawContext: the transport button look, the clip light, two bars with their hold lines, the number.
// Does not own: the numbers (MasterMeterModel), the clicks and the tooltip (MasterMeterView.cs).
// Tests: TabForge.Avalonia.Tests.MasterMeterTests.
public sealed partial class MasterMeterView
{
    // The drawing in 34 DIP units; every number scales with the control width, so a smaller (compact) bar shrinks it with the buttons.
    private const double DesignSize = UiMetrics.TransportButtonSize;
    private const double BarWidth = MeterBarPainter.BarWidth, BarGap = MeterBarPainter.BarGap, BarTop = MeterBarPainter.BarTop, SideInset = MeterBarPainter.SideInset,
        ClipLightHeight = MeterBarPainter.ClipLightHeight, ClipLightTop = MeterBarPainter.ClipLightTop, NumberHeight = MeterBarPainter.NumberHeight,
        NumberTextSize = MeterBarPainter.NumberTextSize, HoldHeight = MeterBarPainter.HoldHeight, BarRadius = MeterBarPainter.BarRadius;

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width; var height = Bounds.Height;
        _drawn = null;
        if (width < 1 || height < 1) return;
        var light = ActualThemeVariant == ThemeVariant.Light;
        var d = _draw.Use(context);
        var fill = _hovered ? MeterBarPainter.HoverFill(light) : TransportBarView.TransportButton.Fill("PlaybarSurface", light);
        if (light && !_hovered) fill = ThemeColours.Blend(fill, AvaloniaPalette.Get("PanelBackground", light), TransportGlowRules.LightFillLift);
        var border = TransportBarView.TransportButton.BorderWidth;
        d.Rect(fill, new UiStroke(Palette.Get("PlaybarBorder", light), border), border / 2, border / 2, width - border, height - border, TransportBarView.TransportButton.ButtonCornerRadius);
        var s = width / DesignSize;
        var settings = _settings();
        var barsWidth = (2 * BarWidth + BarGap) * s;
        var left = (width - barsWidth) / 2;
        var top = BarTop * s;
        var bottom = BarsBottom(width, height, settings.ShowNumber);
        var barHeight = Math.Max(2, bottom - top);
        var ink = InkOf(light);
        MeterBarPainter.DrawClipStrip(d, ink, light, Model.ClipLit, left, ClipLightTop * s, barsWidth, ClipLightHeight * s, BarRadius * s);
        MeterBarPainter.DrawBars(d, ink, light, Model, left, top, BarWidth * s, BarGap * s, barHeight, BarRadius * s, HoldHeight * s, s);
        _drawn = DrawnNow();
        if (!settings.ShowNumber) return;
        var text = d.Text(Model.NumberText, ChromeMetrics.UiFontFamily, NumberTextSize * s, Palette.Get("TextPrimary", light), d.PixelsPerDip);
        d.DrawText(text, (width - text.Width) / 2, bottom + s);
    }

    // The Core palette lookup of the theme last drawn, made again only when the theme flips (a render passes it on without allocating a closure).
    private Func<string, UiColor>? _ink;
    private bool _inkLight;

    private Func<string, UiColor> InkOf(bool light)
    {
        if (_ink is null || _inkLight != light) (_ink, _inkLight) = (key => Palette.Get(key, light), light);
        return _ink;
    }

    private static double BarsBottom(double width, double height, bool number)
    {
        var s = width / DesignSize;
        return height - SideInset * s - (number ? (NumberHeight + 1) * s : 0);
    }

    // What the bars would show if drawn now, at the current size and settings.
    private MeterBarPainter.Drawn DrawnNow()
    {
        var number = _settings().ShowNumber;
        var barHeight = Math.Max(2, BarsBottom(Bounds.Width, Bounds.Height, number) - BarTop * (Bounds.Width / DesignSize));
        return MeterBarPainter.DrawnOf(Model, barHeight, global::Avalonia.Controls.TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, number);
    }

}
