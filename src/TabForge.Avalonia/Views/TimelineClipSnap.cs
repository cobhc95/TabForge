using System;
using TabForge.Avalonia.Platform;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Services.Music;

namespace TabForge.Avalonia.Views;

// Owns: the snap targets of an audio clip drag on the arrangement, in pixels: the grid line of the bar under the pointer (the grid setting
//       sets the step, straight or triplet, through the shared SnapCore), the start and end of the other clips (not the dragged pass's own take group, whose passes share its times), and the
//       playhead. The nearest target within the snap distance wins (the grid at any distance when that setting is on and the view is not zoomed in to the audio). With snapping off, or
//       Alt held, nothing snaps.
// Does not own: the drag (TimelineClipGestureController), the snap settings (TransportBarView holds them; the timeline reads them), the snap
//       window and the drawing.
// Tests: TabForge.Avalonia.Tests.TimelineAudioClipTests.
internal static class TimelineClipSnap
{
    /// <summary>
    /// The x a clip edge at <paramref name="x"/> snaps to. <paramref name="distancePx"/> is how far it moves, or infinity when no target is in reach
    /// (then the result is <paramref name="x"/>). <paramref name="except"/> is the dragged clip, which never snaps to itself.
    /// </summary>
    public static double SnapX(TimelineView view, double x, AudioClip? except, bool altHeld, out double distancePx)
    {
        distancePx = double.PositiveInfinity;
        var snap = view.Snap;
        if (snap is not { Enabled: true } || altHeld || view.BarCount == 0) return x;
        var best = x;
        var bestDistance = double.PositiveInfinity;
        void Consider(double candidate, double limitPx) =>
            SnapCore.Consider(ref best, ref bestDistance, candidate, Math.Abs(candidate - x), limitPx);
        if (snap.ToItems)
            foreach (var track in view.Song.Tracks)
                foreach (var other in track.AudioClips)
                {
                    // The other passes of the dragged pass's own take group share its start and end: snapping to them
                    // would pin a pass that should move freely.
                    if (ReferenceEquals(other, except) ||
                        (except?.TakeGroupId is { Length: > 0 } group && other.TakeGroupId == group)) continue;
                    Consider(view.XOfSeconds(other.StartSec), snap.DistancePx);
                    Consider(view.XOfSeconds(other.EndSec), snap.DistancePx);
                }
        if (snap.ToPlayhead && view.PlayheadBar >= 0 && view.PlayheadBar < view.BarCount)
            Consider(BarFractionX(view, view.PlayheadBar, view.PlayheadFraction), snap.DistancePx);
        // Zoomed in to the audio, the next grid line can be thousands of pixels away: it then only catches an edge near it, so an edge can go exactly where it is put.
        var anyDistance = snap.GridAtAnyDistance && view.ZoomFactor <= TabForge.Services.Timeline.TimelineZoomRules.OverviewMaxFactor;
        if (snap.ToGrid) Consider(GridX(view, x, snap.Grid), anyDistance ? double.PositiveInfinity : snap.DistancePx);
        distancePx = bestDistance;
        return best;
    }

    /// <summary>The x of a position given as a bar and its fraction of that bar.</summary>
    private static double BarFractionX(TimelineView view, int bar, double fraction)
    {
        var left = view.BarX(bar);
        return left + (view.BarX(bar + 1) - left) * fraction;
    }

    /// <summary>The grid line of the bar under <paramref name="x"/> that is nearest to it; the grid setting gives the step in beat slots.</summary>
    private static double GridX(TimelineView view, double x, string grid)
    {
        var bar = Math.Clamp(view.BarAtX(x), 0, view.BarCount - 1);
        var slots = Math.Max(1, MusicTime.BarSlots(view.Song, bar));
        var left = view.BarX(bar);
        var width = view.BarX(bar + 1) - left;
        if (width <= 0) return x;
        // Past the last bar (a clip dragged out over the ghost bars) the grid goes on in bars as wide as the last one, so it never pulls the clip back to the end.
        // When the song cannot extend (it ends in a jump such as D.S. or Fine) there is no such grid: the end is the only line.
        var end = view.BarX(view.BarCount);
        if (x > end)
        {
            if (!view.ContinuesPastEnd) return end;
            left = end + Math.Floor((x - end) / width) * width;
        }
        return SnapCore.NearestInBar(x, left, width, slots, grid);   // the step (straight or triplet) comes from the shared snap core
    }
}
