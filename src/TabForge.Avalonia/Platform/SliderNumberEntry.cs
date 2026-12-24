using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using TabForge.Avalonia.Metrics;
using TabForge.Presenters;

namespace TabForge.Avalonia.Platform;

// Owns: typing a slider's value: a double-click on the number beside a slider puts a small text box in its place. Enter or a click elsewhere applies the
//   number, Esc keeps the old one. The slider is then set as a drag would set it, so its own handler stores, shows and applies the value.
// Does not own: reading the number (TypedSliderValue), the reset on a double-click on the slider itself (AvaloniaSliderReset), or knobs (KnobControl types its own).
// Tests: TabForge.Avalonia.Tests.SliderNumberEntryTests.
// Threads: UI thread only.
public static class SliderNumberEntry
{
    public const string BoxName = "SliderNumberEntry";
    private const string Tip = "Double-click to type a value.";

    /// <summary>Lets a double-click on <paramref name="value"/> type the position of <paramref name="slider"/>, which <paramref name="format"/> turns into the shown text.</summary>
    public static void Attach(TextBlock value, Slider slider, Func<double, string> format) => Attach(value, slider,
        () => (slider.Minimum, slider.Maximum, slider.IsSnapToTickEnabled ? slider.TickFrequency : 0, slider.Value), format, v => slider.Value = v);

    /// <summary>The same for a mini slider.</summary>
    public static void Attach(TextBlock value, MiniSlider slider, Func<double, string> format) => Attach(value, slider,
        () => (slider.Minimum, slider.Maximum, slider.Step, slider.Value), format, v => slider.SetByUser((int)Math.Round(v)));

    /// <summary>True for a key press in a number being typed: Enter and Esc then belong to the number, not to the window or popup around it.</summary>
    public static bool Owns(object? source) => source is TextBox { Name: BoxName };

    private static void Attach(TextBlock value, Control slider, Func<(double Min, double Max, double Step, double Value)> range, Func<double, string> format, Action<double> set)
    {
        value.Background ??= AvaloniaPalette.TransparentBrush;   // the whole line takes the click, not only the digits
        if (ToolTip.GetTip(value) is null) ToolTip.SetTip(value, Tip);
        value.DoubleTapped += (_, e) =>
        {
            if (!slider.IsEffectivelyEnabled) return;
            e.Handled = true;
            Open(value, slider, range, format, set);
        };
    }

    private static void Open(TextBlock value, Control slider, Func<(double Min, double Max, double Step, double Value)> range, Func<double, string> format, Action<double> set)
    {
        var box = new TextBox
        {
            Name = BoxName, Text = format(range().Value), FontSize = value.FontSize, TextAlignment = value.TextAlignment, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = value.HorizontalAlignment, VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 0,
        }.InPlaceOf(value);
        DockPanel.SetDock(box, DockPanel.GetDock(value));
        Grid.SetRow(box, Grid.GetRow(value));
        Grid.SetColumn(box, Grid.GetColumn(value));
        if (!Swap(value, box)) return;
        var open = true;
        void Close(bool apply)
        {
            if (!open) return;
            open = false;
            var text = box.Text;
            Swap(box, value);
            if (!apply || text == format(range().Value)) return;
            var (min, max, step, current) = range();
            if (TypedSliderValue.Find(text, min, max, step, current, format) is { } position) set(position);
        }
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Close(e.Key == Key.Enter);
            slider.Focus();   // the keys stay in this window or popup
        }, RoutingStrategies.Tunnel);
        box.LostFocus += (_, _) => Close(apply: true);
        box.Focus();
        box.SelectAll();
    }

    private static bool Swap(Control old, Control next)
    {
        if (old.Parent is Panel panel && panel.Children.IndexOf(old) is >= 0 and var index) { panel.Children[index] = next; return true; }
        if (old.Parent is Decorator frame) { frame.Child = next; return true; }
        return false;
    }
}
