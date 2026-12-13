using System;
using System.Diagnostics;
using Avalonia.Controls;
using TabForge.Playback;
using TabForge.Playback.Models;
using TabForge.Presenters;

namespace TabForge.Avalonia.Platform;

// Owns: the finite frame loop for auditioned notes, the vibration drawn at the current playback time, and the strings' technique movement then
//   (bends, vibrato and tremolo bar dives, from each sounding note's own pitch curve: FretboardStringMotion).
// Tests: TabForge.Avalonia.Tests.InstrumentPanelViewTests.
// Threads: UI thread only.
public sealed partial class InstrumentPanelView
{
    // Negative while the fretboard is showing a stationary preview.
    private double _vibratePhaseMs = -1;
    private bool _frameQueued;
    private Action<TimeSpan>? _onFrame;
    private readonly (long Started, int Fret)[] _previewRings = new (long, int)[12];

    internal void StartPreviewVibration(InstrumentNotePick pick)
    {
        if (pick.StringIndex is not { } s || pick.Fret is not { } fret || s < 0 || s >= _previewRings.Length) return;
        _previewRings[s] = (Stopwatch.GetTimestamp(), fret);
        KickVibration();
        InvalidateVisual();
    }

    private (double Offset, int Fret, double Blur)? PreviewVibration(int stringIndex)
    {
        if (stringIndex < 0 || stringIndex >= _previewRings.Length) return null;
        var ring = _previewRings[stringIndex];
        if (ring.Started == 0) return null;
        var elapsed = Stopwatch.GetElapsedTime(ring.Started).TotalMilliseconds * _look.VibrationRate;
        if (elapsed >= StringVibration.RingMs) { _previewRings[stringIndex] = default; return null; }
        return (FretboardStringRing.Motion(elapsed, _look.VibrationPeak), ring.Fret, FretboardStringRing.Blur(elapsed, StringVibration.RingMs, _look.VibrationPeak));
    }

    private bool HasPreviewVibration()
    {
        for (var i = 0; i < _previewRings.Length; i++)
            if (PreviewVibration(i) is not null) return true;
        return false;
    }

    private void KickVibration()
    {
        if (_frameQueued || !IsEffectivelyVisible || _kind != InstrumentPanelKind.Fretboard || _look.VibrationPeak <= 0
            || !HasPreviewVibration() || TopLevel.GetTopLevel(this) is not { } top) return;
        _frameQueued = true;
        top.RequestAnimationFrame(_onFrame ??= OnVibrateFrame);
    }

    private void OnVibrateFrame(TimeSpan _)
    {
        _frameQueued = false;
        if (IsEffectivelyVisible) InvalidateVisual();   // clear the last blur even when the preview has just ended
        KickVibration();
    }

    /// <summary>The string's very slight sideways offset for a sounding note, over the note's
    /// duration only (zero before its onset and after it ends), driven by the latest frame's phase.</summary>
    private double VibrationOffset(NoteEvent note)
    {
        if (_vibratePhaseMs < 0) return 0;
        var elapsed = (_playbackNowMs - note.OnsetMs) + _vibratePhaseMs;
        if (elapsed < 0 || elapsed > note.DurationMs || _look.VibrationPeak <= 0) return 0;
        var curveMs = elapsed * _look.VibrationRate;
        var muted = note.PalmMuted || note.Technique == TechniqueTag.PalmMute;
        var damping = muted ? Math.Max(0, 1 - curveMs / 140) : 1;
        return FretboardStringRing.Motion(curveMs, _look.VibrationPeak) * damping;
    }

    /// <summary>The string's blur for a sounding note, from the note's own length and whether it is palm-muted (either spelling, whatever its tag shows).</summary>
    private double RingBlur(NoteEvent note)
    {
        if (_vibratePhaseMs < 0) return 0;
        var palmMuted = note.PalmMuted || note.Technique == TechniqueTag.PalmMute;
        return FretboardStringRing.Blur((_playbackNowMs - note.OnsetMs) + _vibratePhaseMs, note.DurationMs, _look.VibrationPeak, _look.VibrationRate, palmMuted);
    }

    /// <summary>Whether playback frames move the strings at all: the ring's vibration or the techniques' movement is on.</summary>
    private bool StringsAnimate => _look.VibrationPeak > 0 || _look.TechniqueMotion;

    /// <summary>
    /// One string's technique movement in string gaps at the current playback time: the bend or vibrato of the note it sounds, and the sway every
    /// string takes while a sounding note dives the tremolo bar. Still when the movement is off or nothing plays.
    /// </summary>
    internal (double Bend, double Sway) StringMotion(int stringIndex)
    {
        if (!_look.TechniqueMotion || !_playbackShown || _kind != InstrumentPanelKind.Fretboard) return default;
        var now = _playbackNowMs + Math.Max(0, _vibratePhaseMs);
        double finger = 0, bar = 0, vibrato = 0;
        for (var i = 0; i < _playing.Now.Count; i++)
        {
            var sounding = _playing.Now[i];
            if (sounding.Motion is null) continue;
            var (f, b, v) = FretboardStringMotion.Eased(sounding.Motion, now, sounding.EndMs);
            if (sounding.StringIndex == stringIndex) (finger, vibrato) = (f, v);
            bar = Math.Min(bar, b);   // the bar slackens every string, sounding or not
        }
        if (finger == 0 && bar == 0 && vibrato == 0) return default;
        return (FretboardStringMotion.BendReach(finger) + FretboardStringMotion.VibratoReach(vibrato), FretboardStringMotion.Sway(bar, now, stringIndex, _lastStrings));
    }

    // Each string's offset, fret and blur, and its technique movement, as last drawn, and the device pixels per board unit then: playback frames
    // repaint only when one would visibly move.
    private readonly (double Offset, int Fret, double Blur)[] _drawnWobble = new (double, int, double)[12];
    private readonly (double Bend, double Sway)[] _drawnMotion = new (double, double)[12];
    // The string gap (board units) and string count of the last painted board.
    private double _lastStringGap;
    private int _lastStrings = 6;
    private double _drawnScale;

    // Below a quarter of a device pixel a string's move or blur change cannot be seen.
    private const double VisibleWobbleStepPx = 0.25;

    private void RememberDrawnWobble(int strings)
    {
        var count = Math.Min(strings, _drawnWobble.Length);
        for (var i = 0; i < count; i++) { _drawnWobble[i] = StringWobble(i); _drawnMotion[i] = StringMotion(i); }
        _drawnScale = FretboardScale() * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private (double Offset, int Fret, double Blur) CachedWobble(int stringIndex) =>
        (uint)stringIndex < (uint)_drawnWobble.Length ? _drawnWobble[stringIndex] : default;

    private (double Bend, double Sway) CachedMotion(int stringIndex) =>
        (uint)stringIndex < (uint)_drawnMotion.Length ? _drawnMotion[stringIndex] : default;

    /// <summary>True when a string now differs visibly from its last drawing: another fret, a ring that starts or ends, or a quarter device pixel of offset or blur.</summary>
    private bool WobbleVisiblyChanged()
    {
        if (_kind != InstrumentPanelKind.Fretboard) return false;   // only the fretboard draws strings
        var count = Math.Min(_lastStrings, _drawnWobble.Length);
        for (var i = 0; i < count; i++)
        {
            var now = StringWobble(i);
            var drawn = _drawnWobble[i];
            var moved = StringMotion(i);
            var movedDrawn = _drawnMotion[i];
            var gap = _lastStringGap * _drawnScale;   // a technique moves in string gaps
            if (now.Fret != drawn.Fret || (now.Blur == 0) != (drawn.Blur == 0) || (now.Offset == 0) != (drawn.Offset == 0)
                || Math.Abs(now.Offset - drawn.Offset) * _drawnScale >= VisibleWobbleStepPx || Math.Abs(now.Blur - drawn.Blur) * _drawnScale >= VisibleWobbleStepPx
                || (moved.Bend == 0) != (movedDrawn.Bend == 0) || (moved.Sway == 0) != (movedDrawn.Sway == 0)
                || Math.Abs(moved.Bend - movedDrawn.Bend) * gap >= VisibleWobbleStepPx || Math.Abs(moved.Sway - movedDrawn.Sway) * gap >= VisibleWobbleStepPx)
            {
                // A hidden pane does not draw: this one repaint request stands for the drawing, so it is not asked again every frame.
                if (!IsEffectivelyVisible) RememberDrawnWobble(_lastStrings);
                return true;
            }
        }
        return false;
    }

    /// <summary>Sets the frame phase directly; tests drive it without a display frame.</summary>
    internal void TestSetVibrationPhase(double phaseMs) => _vibratePhaseMs = phaseMs;
}
