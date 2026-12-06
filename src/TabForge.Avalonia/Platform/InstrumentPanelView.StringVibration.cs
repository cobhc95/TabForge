using System;
using System.Diagnostics;
using Avalonia.Controls;
using TabForge.Playback;
using TabForge.Playback.Models;
using TabForge.Presenters;

namespace TabForge.Avalonia.Platform;

// Owns: the finite frame loop for auditioned notes and the vibration drawn at the current playback time.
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
        return FretboardStringRing.Motion(curveMs, _look.VibrationPeak);
    }

    /// <summary>The string's blur for a sounding note, from the note's own length and whether it is palm-muted (either spelling, whatever its tag shows).</summary>
    private double RingBlur(NoteEvent note)
    {
        if (_vibratePhaseMs < 0) return 0;
        var palmMuted = note.PalmMuted || note.Technique == TechniqueTag.PalmMute;
        return FretboardStringRing.Blur((_playbackNowMs - note.OnsetMs) + _vibratePhaseMs, note.DurationMs, _look.VibrationPeak, _look.VibrationRate, palmMuted);
    }

    // Each string's offset, fret and blur as last drawn, and the device pixels per board unit then: playback frames repaint only when one would visibly move.
    private readonly (double Offset, int Fret, double Blur)[] _drawnWobble = new (double, int, double)[12];
    private double _drawnScale;

    // Below a quarter of a device pixel a string's move or blur change cannot be seen.
    private const double VisibleWobbleStepPx = 0.25;

    private void RememberDrawnWobble()
    {
        for (var i = 0; i < _drawnWobble.Length; i++) _drawnWobble[i] = StringWobble(i);
        _drawnScale = FretboardScale() * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    /// <summary>True when a string now differs visibly from its last drawing: another fret, a ring that starts or ends, or a quarter device pixel of offset or blur.</summary>
    private bool WobbleVisiblyChanged()
    {
        if (_kind != InstrumentPanelKind.Fretboard) return false;   // only the fretboard draws strings
        for (var i = 0; i < _drawnWobble.Length; i++)
        {
            var now = StringWobble(i);
            var drawn = _drawnWobble[i];
            if (now.Fret != drawn.Fret || (now.Blur == 0) != (drawn.Blur == 0) || (now.Offset == 0) != (drawn.Offset == 0)
                || Math.Abs(now.Offset - drawn.Offset) * _drawnScale >= VisibleWobbleStepPx || Math.Abs(now.Blur - drawn.Blur) * _drawnScale >= VisibleWobbleStepPx)
            {
                // A hidden pane does not draw: this one repaint request stands for the drawing, so it is not asked again every frame.
                if (!IsEffectivelyVisible) RememberDrawnWobble();
                return true;
            }
        }
        return false;
    }

    /// <summary>Sets the frame phase directly; tests drive it without a display frame.</summary>
    internal void TestSetVibrationPhase(double phaseMs) => _vibratePhaseMs = phaseMs;
}
