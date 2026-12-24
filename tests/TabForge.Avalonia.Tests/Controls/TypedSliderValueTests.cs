using System;
using System.Globalization;
using TabForge.Presenters;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: what a number typed over a slider's value means: with and without its unit, past an end, on a logarithmic scale, on whole steps, as a pan side,
///   and text without a number.
/// Does not own: the box it is typed in (SliderNumberEntryTests).
/// Tests: TypedSliderValue.
/// </summary>
public class TypedSliderValueTests
{
    private static string Percent(double v) => $"{Math.Round(v):0}%";
    private static string Decibels(double v) => v.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
    private static string Pan(double v) => v == 0 ? "C" : v < 0 ? "L" + -v : "R" + v;
    private static double Hz(double position) => 20 * Math.Pow(1000, position);
    private static string Hertz(double position) => Hz(position) >= 1000
        ? (Hz(position) / 1000).ToString("0.00", CultureInfo.InvariantCulture) + " kHz" : Hz(position).ToString("0", CultureInfo.InvariantCulture) + " Hz";

    [Theory]
    [InlineData("60", 60)]
    [InlineData("60%", 60)]
    [InlineData(" 37,5 ", 37.5)]
    [InlineData("999", 100)]
    [InlineData("-5", 0)]
    public void APercentIsReadWithOrWithoutItsSignAndStopsAtTheEnds(string typed, double expected) =>
        Assert.Equal(expected, TypedSliderValue.Find(typed, 0, 100, 0, 100, Percent)!.Value, 0.3);

    [Theory]
    [InlineData("")]
    [InlineData("loud")]
    [InlineData(null)]
    public void TextWithoutANumberChangesNothing(string? typed) => Assert.Null(TypedSliderValue.Find(typed, 0, 100, 0, 40, Percent));

    [Theory]
    [InlineData("-18", -18)]
    [InlineData("18 dB", -18)]   // the scale has no positive side, so the minus may be left out
    [InlineData("0", 0)]
    public void ADecibelScaleBelowZeroTakesTheNumberWithoutItsMinus(string typed, double expected) =>
        Assert.Equal(expected, TypedSliderValue.Find(typed, -60, 0, 0, -10, Decibels)!.Value, 0.06);

    [Theory]
    [InlineData("440", 200, 440)]
    [InlineData("2.5 kHz", 200, 2500)]
    [InlineData("2.5", 5000, 2500)]      // kHz is shown, so kHz is meant
    [InlineData("440", 5000, 440)]       // 440 kHz is off the scale, so Hz is meant
    public void ALogarithmicScaleFindsTheFrequency(string typed, double shownHz, double expectedHz) =>
        Assert.Equal(expectedHz, Hz(TypedSliderValue.Find(typed, 0, 1, 0, Math.Log(shownHz / 20) / Math.Log(1000), Hertz)!.Value), expectedHz * 0.01);

    [Theory]
    [InlineData("L3", -3)]
    [InlineData("r5", 5)]
    [InlineData("c", 0)]
    [InlineData("-4", -4)]
    public void APanTakesItsSideOrASign(string typed, double expected) => Assert.Equal(expected, TypedSliderValue.Find(typed, -8, 8, 1, 2, Pan));

    [Fact]
    public void ASteppedSliderLandsOnTheNearestStep() => Assert.Equal(65.0, TypedSliderValue.Find("63", 50, 250, 5, 100, Percent));
}
