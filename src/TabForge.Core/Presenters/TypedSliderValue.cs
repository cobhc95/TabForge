using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TabForge.Presenters;

// Owns: turning a number typed over a slider's value into the slider's position. The slider's own text function says what each position reads
//   ("50%", "-18.0 dB", "1.25 kHz", "L3"), so any scale works, a logarithmic one too, without a second formula for the way back.
// Does not own: the box the number is typed in (Avalonia SliderNumberEntry) or what the value does.
// Tests: TabForge.Avalonia.Tests.TypedSliderValueTests.
// Threads: any; no state.
/// <summary>Finds the slider position that reads as a typed number.</summary>
public static partial class TypedSliderValue
{
    private const int Halvings = 60;

    [GeneratedRegex(@"([-+\u2212\u2013]?)\s*(\d+(?:[.,]\d*)?|[.,]\d+)\s*(\p{L}*)")]
    private static partial Regex Number();

    /// <summary>
    /// The position from <paramref name="min"/> to <paramref name="max"/> that reads closest to <paramref name="typed"/>, or null when no number was typed.
    /// A number without a unit is in the unit shown now, and one past the end stops there. <paramref name="step"/> above 0 allows only whole steps from the minimum.
    /// </summary>
    public static double? Find(string? typed, double min, double max, double step, double current, Func<double, string> format)
    {
        if (Read(typed) is not { } wanted || max <= min) return null;
        double At(double position) => Read(format(position)) is { } read ? read.Number * read.Scale : double.NegativeInfinity;   // "-inf dB"
        var (first, last) = (At(min), At(max));
        if (double.IsNegativeInfinity(last)) return null;
        var (low, high) = (Math.Min(first, last), Math.Max(first, last));
        var target = wanted.Number * wanted.Scale;
        if (!wanted.HasUnit && Read(format(current)) is { } shown && target * shown.Scale <= high) target *= shown.Scale;
        if (!wanted.HasSign && target > 0 && high <= 0) target = -target;   // "18" over "-18.0 dB"
        if (target <= low) return first <= last ? min : max;
        if (target >= high) return first <= last ? max : min;
        if (step > 0) return NearestStep(min, max, step, target, At);

        // A run of positions reads the same (0.496 to 0.505 all read "50%"): the middle of the run is meant. A finer number lies between two runs.
        var rises = last > first;
        double Start(Func<double, bool> reached)
        {
            var (before, after) = (min, max);
            for (var i = 0; i < Halvings; i++) { var half = (before + after) / 2; if (reached(half)) after = half; else before = half; }
            return after;
        }
        double From(double value) => Start(p => rises ? At(p) >= value : At(p) <= value);
        double Past(double value) => Start(p => rises ? At(p) > value : At(p) < value);
        double Middle(double value) => (From(value) + Past(value)) / 2;
        var edge = From(target);
        var above = At(edge);
        if (above.Equals(target)) return Middle(target);
        var below = At(Math.Max(min, edge - (max - min) * 1e-9));
        if (double.IsInfinity(below) || below.Equals(above)) return edge;
        var (from, to) = (Middle(below), Middle(above));
        return Math.Clamp(from + (target - below) / (above - below) * (to - from), min, max);
    }

    private static double NearestStep(double min, double max, double step, double target, Func<double, double> at)
    {
        var (best, gap) = (min, double.PositiveInfinity);
        for (var i = 0; min + i * step <= max + step * 1e-6; i++)
        {
            var position = Math.Min(max, min + i * step);
            var distance = Math.Abs(at(position) - target);
            if (distance < gap) (best, gap) = (position, distance);
        }
        return best;
    }

    private readonly record struct Reading(double Number, double Scale, bool HasUnit, bool HasSign);

    private static Reading? Read(string? text)
    {
        text = (text ?? "").Trim();
        if (text is "C" or "c") return new Reading(0, 1, false, false);   // a pan in the middle; "L3" and "R5" are its sides
        var side = text.Length > 1 && char.IsDigit(text[1]) ? char.ToUpperInvariant(text[0]) : ' ';
        var found = Number().Match(text);
        if (!found.Success || !double.TryParse(found.Groups[2].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return null;
        var sign = found.Groups[1].Value;
        if (side == 'L' || (sign.Length > 0 && sign != "+")) number = -number;
        var unit = found.Groups[3].Value;
        var scale = unit.StartsWith("k", StringComparison.OrdinalIgnoreCase) || unit.Equals("s", StringComparison.OrdinalIgnoreCase) ? 1000.0 : 1.0;   // kHz over Hz, s over ms
        return new Reading(number, scale, unit.Length > 0, sign.Length > 0 || side is 'L' or 'R');
    }
}
