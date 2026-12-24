using System;
using System.Globalization;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Services.Music;
using TabForge.Services.Timeline;

namespace TabForge.Avalonia.Platform;

// Owns: what the ruler and the lanes show between the bar lines once the timeline is zoomed in to the audio: beat lines with their numbers (2.3 = bar 2, beat 3),
//       sixteenth ticks, and the song time in steps down to a millisecond.
// Does not own: the bar numbers and bar lines (TimelineView.Drawing) or the zoom (TimelineZoomRules). Up to the overview zoom nothing here draws.
// Tests: TabForge.Avalonia.Tests.TimelineDeepZoomTests.
public sealed partial class TimelineView
{
    private const double MinTimeLabelGap = 80;
    private const double BeatLineOpacity = 0.55, BeatNumberSize = 10, TimeLabelSize = 9.5, TimeLabelTop = 25;
    private const double BeatTick = 5, SixteenthTick = 3;

    /// <summary>The time steps the ruler labels, in seconds, ascending.</summary>
    private static ReadOnlySpan<double> TimeSteps => [0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2];

    /// <summary>The step whose labels lie at least <see cref="MinTimeLabelGap"/> apart at <paramref name="pixelsPerSecond"/>, or 0 when none does.</summary>
    internal static double TimeStepFor(double pixelsPerSecond)
    {
        foreach (var step in TimeSteps) if (step * pixelsPerSecond >= MinTimeLabelGap) return step;
        return 0;
    }

    /// <summary>A song time as the ruler writes it, with the decimals its <paramref name="step"/> needs: 0:19, 0:19.8, 0:19.812.</summary>
    internal static string TimeLabel(double seconds, double step)
    {
        var decimals = step >= 1 ? 0 : step >= 0.1 ? 1 : step >= 0.01 ? 2 : 3;
        seconds = Math.Round(seconds, decimals);
        var minutes = (int)(seconds / 60);
        return minutes.ToString(CultureInfo.InvariantCulture) + ":" + (seconds - minutes * 60).ToString((decimals == 0 ? "00" : "00." + new string('0', decimals)), CultureInfo.InvariantCulture);
    }

    private void DrawRulerDetail(IDrawContext d, Func<string, UiColor> ink, UiStroke edge, int firstBar, int endBar)
    {
        if (_zoomFactor <= TimelineZoomRules.OverviewMaxFactor || BarCount == 0) return;
        var (from, viewWidth) = VisibleSpan;
        if (double.IsNaN(from)) return;   // in no viewer there is no visible part to label
        var to = from + viewWidth;
        var timing = RenderTiming();
        var faint = edge with { Colour = edge.Colour.WithOpacity(BeatLineOpacity) };
        var muted = ink("TextMuted");
        var measures = _song.MasterBarTrack?.Measures;
        var denominator = 4;   // a bar without its own time signature keeps the one before it
        for (var bar = Math.Min(firstBar, measures?.Count ?? 0) - 1; bar >= 0; bar--)
            if (measures![bar].TimeSigDenom is { } before) { denominator = before; break; }
        for (var bar = firstBar; bar < endBar; bar++)
        {
            if (measures is not null && bar < measures.Count && measures[bar].TimeSigDenom is { } written) denominator = written;
            var left = BarX(bar);
            var width = _boundaries[bar + 1] - left;
            if (left > to || left + width < from) continue;
            var slots = Math.Max(1, MusicTime.BarSlots(_song, bar));
            var beatSlots = 16.0 / Math.Max(1, denominator);
            var slotWidth = width / slots;
            if (slotWidth >= ChromeMetrics.RulerMinSixteenthWidth)
                for (var slot = 1; slot < slots; slot++)
                {
                    var x = Math.Round(left + slot * slotWidth) + 0.5;
                    if (x >= from && x <= to) d.Line(faint, x, RulerHeight - SixteenthTick, x, RulerHeight - 0.5);
                }
            if (beatSlots * slotWidth >= ChromeMetrics.RulerMinBeatWidth)
                for (var beat = 1; beat * beatSlots < slots; beat++)
                {
                    var x = left + beat * beatSlots * slotWidth;
                    if (x < from - ChromeMetrics.RulerMinBeatWidth || x > to) continue;
                    var line = Math.Round(x) + 0.5;
                    d.Line(edge, line, RulerHeight - BeatTick, line, RulerHeight - 0.5);
                    d.Line(faint, line, RulerHeight + SectionHeight, line, Bounds.Height);
                    if (_showBarNumbers) d.DrawText(d.Text($"{bar + 1}.{beat + 1}", Font, BeatNumberSize, muted, d.PixelsPerDip), x + 3, TimelinePlayheadMarks.BarNumberTop + 1);
                }
            var start = AudioClipTimelineRules.SecondsAtBar(timing, bar, 0);
            var length = AudioClipTimelineRules.SecondsAtBar(timing, bar, 1) - start;
            if (length <= 0 || TimeStepFor(width / length) is not (> 0 and var step)) continue;
            var first = Math.Max(Math.Ceiling(start / step - 1e-6), Math.Floor((start + (from - left) / width * length) / step));
            for (var k = first; k * step < start + length - 1e-9; k++)
            {
                var x = left + (k * step - start) / length * width;
                if (x > to) break;
                var tick = Math.Round(x) + 0.5;
                d.Line(faint, tick, RulerHeight - BeatTick, tick, RulerHeight - 0.5);
                d.DrawText(d.Text(TimeLabel(k * step, step), Font, TimeLabelSize, muted, d.PixelsPerDip), x + 3, TimeLabelTop);
            }
        }
    }
}
