using TabForge.Avalonia.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using TabForge.Avalonia.Platform;
using TabForge.Features.Recording.Rules;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Presenters;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

/// <summary>
/// The timeline's playhead state: the played bar and the fraction through it, its x, and the section-bracket option that marks the section
/// holding it. Every frame moves the overlay at sub-pixel precision; the body redraws only when the bar changes.
/// Owns: the playhead position and its x. Does not own: the playhead's moving layers (TimelinePlayheadLayer), the drawing of the brackets
/// (TimelineView.Drawing) or the clock that moves it (the arrangement's playhead subscription).
/// Tests: TabForge.Avalonia.Tests.TimelineViewTests.
/// </summary>
public sealed partial class TimelineView
{
    /// <summary>The bar the playhead sits in; -1 hides it.</summary>
    public int PlayheadBar { get; private set; }

    /// <summary>How far through <see cref="PlayheadBar"/> the playhead is, 0 to 1 (the line sits at that point of the bar).</summary>
    public double PlayheadFraction { get; private set; }

    /// <summary>Which play (1-based pass) of <see cref="PlayheadBar"/> the playhead is on; 1 outside repeats.</summary>
    public int PlayheadPass { get; private set; } = 1;

    /// <summary>
    /// Moves the playhead to <paramref name="bar"/> and <paramref name="fraction"/> with a transform, even for a fractional-pixel move.
    /// The timeline body repaints only when a body visual would change: the active section (brackets/glow), the bar-marker cell, or the hidden bar number.
    /// </summary>
    public void SetPlayhead(int bar, double fraction, int pass = 1)
    {
        var oldBar = PlayheadBar;
        var barChanged = bar != oldBar;
        var passChanged = Math.Max(1, pass) != PlayheadPass;
        var oldActive = oldBar >= 0 ? ActiveSectionIndex(oldBar) : -1;
        var newActive = bar >= 0 ? ActiveSectionIndex(bar) : -1;
        PlayheadBar = bar;
        PlayheadFraction = fraction;
        PlayheadPass = Math.Max(1, pass);
        var bodyNeedsRedraw = (ShowSectionBrackets && oldActive != newActive)
            || (PlayheadStyles.ShowsBarMarker(_playheadStyle) && barChanged)
            || ((oldBar < 0) != (bar < 0) && (ShowSectionBrackets || PlayheadStyles.ShowsBarMarker(_playheadStyle)));
        if (bodyNeedsRedraw) InvalidateVisual();
        if (passChanged) PlayheadLayer.Redraw();
        PlayheadLayer.Place();
    }

    /// <summary>The playhead's x in DIPs, or NaN while it is hidden.</summary>
    internal double PlayheadX() => XAt(PlayheadBar, PlayheadFraction);

    /// <summary>The x in DIPs of <paramref name="fraction"/> through <paramref name="bar"/>, or NaN outside the bars.</summary>
    internal double XAt(int bar, double fraction)
    {
        if (bar < 0 || bar >= BarCount || double.IsNaN(fraction)) return double.NaN;
        var barLeft = BarX(bar);
        return barLeft + (_boundaries[bar + 1] - barLeft) * Math.Clamp(fraction, 0, 1);
    }

    /// <summary>How far through <paramref name="bar"/> (0 to 1) the x is, or null when it is not in that bar.</summary>
    internal double? FractionOfBarAt(int bar, double x)
    {
        if (bar < 0 || bar >= BarCount || !double.IsFinite(x)) return null;
        double left = BarX(bar), width = _boundaries[bar + 1] - left;
        return width > 0 && x >= left && x <= left + width ? (x - left) / width : null;
    }

    /// <summary>Whether the [ ] brackets mark the section that holds the playhead (the "section brackets" option, on by default).</summary>
    public bool ShowSectionBrackets { get => _showSectionBrackets; set => Redraw(ref _showSectionBrackets, value); }
    private bool _showSectionBrackets = true;
}
