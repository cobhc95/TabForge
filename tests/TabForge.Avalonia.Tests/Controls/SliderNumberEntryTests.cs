using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: typing a slider's value: a double-click on the number opens the box, Enter and leaving it apply, Esc and text without a number keep the value,
///   a disabled slider opens none, and in the colour picker Enter and Esc belong to the number, not to the popup.
/// Does not own: reading the number (TypedSliderValueTests).
/// Tests: SliderNumberEntry.
/// </summary>
public class SliderNumberEntryTests
{
    private static string Percent(double v) => $"{Math.Round(v):0}%";

    private static (Window Window, TextBlock Value, Slider Slider, Button Other) Open()
    {
        var (value, slider, other) = (new TextBlock { Text = "100%" }, new Slider { Maximum = 100, Value = 100 }, new Button());
        slider.ValueChanged += (_, e) => value.Text = Percent(e.NewValue);
        SliderNumberEntry.Attach(value, slider, Percent);
        var window = new Window { Content = new StackPanel { Children = { value, slider, other } } };
        window.Show();
        return (window, value, slider, other);
    }

    private static void DoubleClick(Control control) => control.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, new PointerEventArgs(
        InputElement.PointerPressedEvent, control, new Pointer(0, PointerType.Mouse, true), null, default, 0, new PointerPointProperties(), KeyModifiers.None)));

    private static TextBox? Box(ILogical root) => root.GetLogicalDescendants().OfType<TextBox>().FirstOrDefault(SliderNumberEntry.Owns);

    private static void Type(ILogical root, string text, Key? end)
    {
        var box = Box(root)!;
        box.Text = text;
        if (end is { } key) box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = box });
    }

    [AvaloniaTheory]
    [InlineData("37", Key.Enter, 37)]
    [InlineData("37", Key.Escape, 100)]
    [InlineData("loud", Key.Enter, 100)]
    public void EnterAppliesAndEscOrTextWithoutANumberKeepsTheValue(string typed, Key end, double expected)
    {
        var (window, value, slider, _) = Open();
        DoubleClick(value);
        Assert.Equal("100%", Box(window)!.SelectedText);
        Type(window, typed, end);
        Assert.Equal(expected, slider.Value, 0.5);
        Assert.Null(Box(window));
        Assert.Contains(value, window.GetLogicalDescendants());   // the number is back in its place
        window.Close();
    }

    [AvaloniaFact]
    public void LeavingTheBoxAppliesAndADisabledSliderOpensNone()
    {
        var (window, value, slider, other) = Open();
        DoubleClick(value);
        Type(window, "64", end: null);
        other.Focus();
        Assert.Equal(64, slider.Value, 0.5);
        slider.IsEnabled = false;
        DoubleClick(value);
        Assert.Null(Box(window));
        window.Close();
    }

    [AvaloniaFact]
    public void InTheColourPickerEnterAndEscEndTheNumberNotThePopup()
    {
        var anchor = new Button();
        var owner = new Window { Content = anchor };
        owner.Show();
        var picker = new ColourPickerPopup("#4C9AFF", "#804C9AFF", new List<string>());
        var pending = picker.AskAsync(anchor);
        var slider = picker.Panel.GetLogicalDescendants().OfType<Slider>().Single(s => s.Name == ColourPickerPopup.OpacityName);
        var number = picker.Panel.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "100%");
        DoubleClick(number);
        Type(picker.Panel, "25", Key.Enter);
        Assert.Equal(25, slider.Value, 0.5);
        DoubleClick(number);
        Type(picker.Panel, "90", Key.Escape);
        Assert.Equal(25, slider.Value, 0.5);
        Assert.False(pending.IsCompleted);
        owner.Close();
    }
}
