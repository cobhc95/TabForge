using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using TabForge.Models;
using TabForge.Score;

namespace TabForge.Avalonia.Platform;

// Owns: the score view's pointer and key input on the editor surface: a press places the cursor (playback follows it on press), a drag selects
//   (also when it starts on a note: notes are never moved by the mouse) and shows the marquee from the press to the pointer, a release places the cursor
//   at the start of a dragged range, hides the marquee and reports the finished selection (the loop link loops it), a pointer without a button sets the hover, and the editor's keys and Escape.
//   A selection drag that leaves the score above or below (into the timeline under it, say) scrolls the score that way (EdgeAutoScroll).
// Does not own: the drawing, the zoom and the wheel (ScorePreviewView), the edit rules (ScorePreviewEditor), the key mapping (AvaloniaEditorKeys),
//   the section heading hit test (ScoreSectionLinks).
// Tests: TabForge.Avalonia.Tests.ScorePreviewEditorTests, TabForge.Avalonia.Tests.ScoreCursorNoteboxTests.
// Threads: UI thread only.

/// <summary>The score view's pointer and key input, forwarded to the Core editor; the view's overrides call these.</summary>
internal sealed partial class ScorePreviewInput
{
    private readonly ScorePreviewView _view;

    // True from a press that places the cursor (no Shift) until its release.
    private bool _pressPlacesCursor;

    // The bar and cell the last cursor placement reported, or null after a press; a release reports again only when a drag moved the range start.
    private (int Bar, int Cell)? _lastPlacedCursor;

    // Where the left press was, in view coordinates (the marquee's fixed corner); null while no press is held.
    private Point? _pressAt;

    // True once the held press moved the selection (a drag), so the release is not a plain click.
    private bool _dragged;

    // Where the left press was in window coordinates: the click slop is measured there, because the score can scroll under a pointer that
    // stays still (a page turn while playing) and in view coordinates that looked like a drag that selected several bars.
    private Point _pressInWindow;

    /// <summary>How far (px) a held press may wobble and still be a plain click.</summary>
    private const double ClickSlop = 3;

    // The held pointer of a selection drag, in view coordinates, and the scroll that runs while it is above or below the score's viewer.
    private Point _heldAt;
    private readonly EdgeAutoScroll _edgeScroll;

    internal ScorePreviewInput(ScorePreviewView view)
    {
        _view = view;
        _edgeScroll = new EdgeAutoScroll(ScrollViewerBy, FollowScroll);
    }

    /// <summary>True while a selection drag past the score's edge holds the playhead follow (EdgeAutoScroll.HoldsFollow).</summary>
    internal bool EdgeScrollHoldsFollow => _edgeScroll.HoldsFollow;

    private ScrollViewer? Viewer => _view.FindAncestorOfType<ScrollViewer>();

    // Scrolls the score's viewer down by dy (up when negative) inside its extent; returns what it moved.
    private double ScrollViewerBy(double dy)
    {
        if (Viewer is not { } viewer) return 0;
        var moved = EdgeAutoScroll.Clamped(viewer.Offset.Y, dy, viewer.Extent.Height - viewer.Viewport.Height);
        if (moved != 0) viewer.Offset = new Vector(viewer.Offset.X, viewer.Offset.Y + moved);
        return moved;
    }

    // The held pointer stays on the screen while the score moves under it: the selection extends to the point now under it.
    private void FollowScroll(double moved)
    {
        _heldAt = new Point(_heldAt.X, _heldAt.Y + moved);
        var p = _view.PagePoint(_heldAt);
        _view.Editor.DragTo(p.X, p.Y);
        _view.InvalidateVisual();
    }

    /// <summary>A left press: a section heading, or the cursor at the press point (playback follows it on press).</summary>
    internal void Press(PointerPressedEventArgs e)
    {
        CancelRightHold();
        var p = _view.PagePoint(e.GetPosition(_view));
        if (ScoreSectionLinks.HeadingAt(_view.Probe, p.X, p.Y) is { } section)
        {
            _view.RaiseSectionHeadingClicked(section, e.KeyModifiers.HasPrimary());
            e.Handled = true;
            return;
        }
        _pressAt = e.GetPosition(_view);
        _pressInWindow = e.GetPosition(TopLevel.GetTopLevel(_view));
        _dragged = false;
        var extendsSelection = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _view.Editor.Click(p.X, p.Y, extendsSelection);
        _pressPlacesCursor = !extendsSelection;
        if (_pressPlacesCursor) _view.ResumeFollow();   // the reader placed the cursor: the follow resumes after a hand scroll
        e.Pointer.Capture(_view);
        _view.InvalidateVisual();
        _view.RaiseCursorChanged();
        if (_pressPlacesCursor)
        {
            // Playback moves on the press, not the release, so a click does not wait for the button to come up.
            _lastPlacedCursor = null;
            PlaceCursorForPlayback();
        }
        e.Handled = true;
    }

    /// <summary>The release ends a drag; a drag that moved the range start places the cursor there, a plain click leaves it where the press put it.</summary>
    internal void Release(PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Right && EndRightHold(e)) return;
        _view.Editor.Release();
        _edgeScroll.Stop();
        _pressAt = null;
        if (_view.Marquee is not null) { _view.Marquee = null; _view.InvalidateVisual(); }
        if (_pressPlacesCursor && !_dragged) _view.RaisePlainClicked();
        else _view.RaiseSelectionReleased();
        if (_pressPlacesCursor)
        {
            _pressPlacesCursor = false;
            PlaceCursorForPlayback();
        }
        if (e.Pointer.Captured == _view) e.Pointer.Capture(null);
    }

    /// <summary>A pointer move: a drag extends the range, a pointer without a button sets the hover.</summary>
    internal void Move(PointerEventArgs e)
    {
        var p = _view.PagePoint(e.GetPosition(_view));
        var props = e.GetCurrentPoint(_view).Properties;
        if (props.IsRightButtonPressed && !props.IsLeftButtonPressed && MoveRight(e, p)) return;
        if (!props.IsLeftButtonPressed)
        {
            if (_view.Editor.HoverAt(p.X, p.Y)) _view.InvalidateVisual();
            return;
        }
        if (_pressAt is not null)
        {
            var at = e.GetPosition(_view);   // a struct: the marquee costs no allocation per move
            _heldAt = at;
            // Only the hand moving the pointer makes a drag; until then a press is a click and selects nothing more (the score
            // scrolling under a still pointer is no drag), and no edge scroll starts.
            var inWindow = e.GetPosition(TopLevel.GetTopLevel(_view));
            _dragged |= Math.Abs(inWindow.X - _pressInWindow.X) > ClickSlop || Math.Abs(inWindow.Y - _pressInWindow.Y) > ClickSlop;
            if (!_dragged) return;
            if (Viewer is { } viewer) _edgeScroll.Update(e.GetPosition(viewer).Y, 0, viewer.Viewport.Height);
            // disabled 25 Oct: the score uses the old note-selection drag, no marquee box
        }
        _view.Editor.DragTo(p.X, p.Y);
        _view.InvalidateVisual();
    }

    /// <summary>The press ended without a release (capture lost): no marquee.</summary>
    internal void CaptureLost()
    {
        _edgeScroll.Stop();
        _pressAt = null;
        LoseRightCapture();
        if (_view.Marquee is null) return;
        _view.Marquee = null;
        _view.InvalidateVisual();
    }

    /// <summary>The pointer left the score: no hover outline.</summary>
    internal void Exited()
    {
        if (_view.Editor.HoverEnd()) _view.InvalidateVisual();
    }

    /// <summary>A key on the score: Space is left to the window, Escape clears a range first, and the editor takes the rest.</summary>
    internal void KeyDown(KeyEventArgs e)
    {
        var mods = e.KeyModifiers;
        // Space is Transport.PlayPause and Escape clears the score selection first; Space is left to bubble to the window's key table.
        if (e.Key == Key.Space) return;
        if (e.Key == Key.Escape && CancelRightDrag()) { e.Handled = true; return; }
        if (e.Key == Key.Escape) _edgeScroll.Stop();   // Escape ends a selection drag's scroll and its hold on the follow
        if (e.Key == Key.Escape && _view.Editor.HasSelection)
        {
            _view.Editor.ClearSelection();
            _view.InvalidateVisual();
            _view.RaiseCursorChanged();
            e.Handled = true;
            return;
        }
        // Avalonia's key names are the hotkey catalogue's (R, OemPeriod, D1...).
        if (!_view.Editor.Key(AvaloniaEditorKeys.ToEditorKey(e.Key), e.Key.ToString(), mods.HasPrimary(), mods.HasFlag(KeyModifiers.Shift), mods.HasFlag(KeyModifiers.Alt))) return;
        _view.ResumeFollow();
        _view.InvalidateVisual();
        _view.RaiseCursorChanged();
        e.Handled = true;
    }

    private void PlaceCursorForPlayback()
    {
        var (bar, cell, _, _) = _view.Editor.SelectionRange();
        if (_lastPlacedCursor == (bar, cell)) return;
        _lastPlacedCursor = (bar, cell);
        _view.RaiseCursorPlaced(bar, cell);
    }
}
