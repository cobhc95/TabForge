using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Playback;
using TabForge.Presenters;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

/// <summary>
/// The fretboard drawing of the instrument panel: the scaled board with its fret wires, nut, inlays, fret and string labels and colour legend,
/// the scale marks, the lit and pointer-hover markers, and the playing notes in their five roles, with the drawing sizes they use.
/// Owns: the fretboard drawing and its marker, legend and scale-mark helpers.
/// Does not own: the panel's kind, look, picking and layout (InstrumentPanelView.cs), the labels (InstrumentPanelView.Labels.cs), the keyboard
/// and drum layouts (InstrumentPanelView.Layouts.cs) or the playing note lists (InstrumentPanelView.Playback.cs).
/// Tests: TabForge.Avalonia.Tests.InstrumentPanelViewTests, TabForge.Avalonia.Tests.InstrumentFretNumberTests, TabForge.Avalonia.Tests.FretboardPlaybackMarkerTests,
/// TabForge.Avalonia.Tests.FretboardPlaybackFrameTests (a sliding note), TabForge.Avalonia.Tests.FretboardDeadNoteTests (the dead-note X in playback).
/// </summary>
public sealed partial class InstrumentPanelView
{
    // Fretboard drawing sizes (virtual DIPs).
    /// <summary>The room a fret number needs beyond its own width inside its cell, in DIPs.</summary>
    private const double FretLabelClearance = 4;
    private const double FretNumberTop = 5;
    /// <summary>How solid the ghost dot under the pointer is: a click on it would write a note there.</summary>
    private const double HoverGhostOpacity = 0.4;
    private const double StringLabelFontSize = 14.5;
    private const double StringLabelInset = 12;
    private const double StringLabelLift = 7;

    // The wood, binding and capo drawing lives in InstrumentPanelView.FretboardWood.cs (decoded once for all
    // panels; missing or unreadable resources leave the themed flat fill in place).

    /// <summary>The fretboard in its virtual space, scaled up to the pane.</summary>
    private void DrawScaledFretboard(IDrawContext d, Func<string, UiColor> ink)
    {
        var s = FretboardScale();
        d.PushScale(s, s);
        DrawFretboard(d, ink);
        d.Pop();
    }

    private void DrawFretboard(IDrawContext d, Func<string, UiColor> ink)
    {
        var layout = FretboardLayout();
        (_lastStringGap, _lastStrings) = (layout.StringGap, layout.Strings);   // the technique movement's units, for the frames between paints
        var scene = new FretboardScene(d, ink, layout, _look.Style, FretInput.Bass, _assets, _inlays, _look.MarkerBrightness);
        var cached = DrawCachedBoard(d, ink, layout);
        if (!cached)
        {
            FretboardArtist.DrawBackdrop(scene);
            FretboardArtist.DrawInlays(scene);
            FretboardArtist.DrawWires(scene);
            DrawStaticLabels(d, ink, layout);
        }
        // Sounding strings vibrate for their note's duration (frame-driven phase; labels stay put), as far and as fast as the settings allow.
        RememberDrawnWobble(layout.Strings);
        FretboardArtist.DrawStrings(scene, _wobble ??= CachedWobble, _look.TechniqueMotion ? _motion ??= CachedMotion : null);
        DrawBehindCapo(d, ink, layout, FretboardArtist.Wood(layout, scene.Bass));
        DrawCapo(d, ink, layout);
        FretboardArtist.DrawBrightness(scene, _look.BoardBrightness);
        DrawShadedCells(d, ink, layout);
        var noteInk = NoteInk(ink);
        DrawCachedLegend(d, noteInk, FretboardArtist.Frame(layout, scene.Bass, _look.Style));   // as tall as the whole neck, binding included
        DrawScaleMarks(d, ink, layout, Math.Min(ScaleMarkMaxRadius, layout.StringGap * FretboardMarkerSizeRules.MaxRadiusShareOfGap));
        var radius = MarkerGeometry(PlaybackMarkerRole.Now, layout).Radius;
        if (_playbackShown)
        {
            DrawPlayingNotes(d, noteInk, layout);
            DrawHoverGhost(d, ink, layout, radius);   // the write preview shows over the playback dots too
            return;
        }
        foreach (var n in _lit)
        {
            if (n.Dead) MarkDead(d, noteInk, layout, n.StringIndex, n.Fret, radius);
            else MarkWrittenRing(d, ink, layout, n.StringIndex, n.Fret, radius);
        }
        DrawHoverGhost(d, ink, layout, radius);
        DrawLandingPreview(d, ink);
    }

    /// <summary>The still labels under and beside the wood: fret numbers and string numbers. Retained in the board bitmap when the bitmap is used; drawn live otherwise.</summary>
    private void DrawStaticLabels(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout)
    {
        // Fret numbers under the wood: fret 1 and every even fret (every fret when the range is short).
        var woodBottom = FretboardArtist.Wood(layout, FretInput.Bass).Bottom;
        for (var fret = layout.FirstFret; fret <= layout.LastFret; fret++)
        {
            var number = d.Text(FretLabel(fret), Font, FretboardSizeRules.FretNumberFontSize(layout.StringGap) * _look.FretNumberScale, ink("FretLabel"), d.PixelsPerDip);
            var cell = Math.Abs(FretboardGeometryRules.WireX(layout, fret) - FretboardGeometryRules.WireX(layout, fret - 1));
            // A number shows when it fits its fret cell; the crowded high frets keep the even ones (and fret 1) as before.
            if (cell < number.Width + FretLabelClearance && (fret % 2 != 0 || cell < number.Width * 0.8) && fret != layout.FirstFret) continue;
            d.DrawText(number, FretboardGeometryRules.FretX(layout, fret) - number.Width / 2, woodBottom + FretNumberTop);
        }
        if (!_look.StringNumbers) return;
        var board = layout.Board;
        for (var s = 0; s < layout.Strings; s++)
        {
            var label = d.Text(StringLabel(s), Font, StringLabelFontSize, ink("FretLabel"), d.PixelsPerDip);
            d.DrawText(label, board.X - StringLabelInset - label.Width - 8, FretboardGeometryRules.StringY(layout, s) - StringLabelLift);
        }
    }

    /// <summary>Dims the neck behind each string's capo: nothing can be played there, and written frets start at the capo.</summary>
    private static void DrawBehindCapo(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout, UiRect wood) =>
        Controls.FretboardBoardPainter.DrawBehindCapo(d, ink, layout, wood);

    /// <summary>The cached vibration and technique delegates: a lambda here would allocate on every frame.</summary>
    private Func<int, (double Offset, int Fret, double Blur)>? _wobble;
    private Func<int, (double Bend, double Sway)>? _motion;

    /// <summary>One string's very slight sideways offset and its blur: its sounding note's vibration when playback shows and vibration is on, else still.
    /// The fret stays known while only the technique movement is on, so a bend still pushes the string at the fret.</summary>
    internal (double Offset, int Fret, double Blur) StringWobble(int stringIndex)
    {
        if (_look.VibrationPeak <= 0 && !_look.TechniqueMotion) return default;
        if (PreviewVibration(stringIndex) is { } preview) return preview;
        if (_playbackShown)
            for (var i = 0; i < _playing.Now.Count; i++)
                if (_playing.Now[i] is var sounding && sounding.StringIndex == stringIndex)
                    return (VibrationOffset(sounding), NowFret(i), RingBlur(sounding));   // the string rings from the fret a slide has moved to
        return default;
    }

    /// <summary>The translucent grey ghost dot under the pointer, with its fret number: where a click writes a note. Grey (the legible-text token), so it never reads as a playback dot.</summary>
    private void DrawHoverGhost(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout, double radius)
    {
        if (_hover is not { } hover) return;
        MarkFret(d, ink, layout, hover.String, hover.Fret, ink("InstrumentLegible").WithOpacity(HoverGhostOpacity), radius, NoteNameOf(hover.String, hover.Fret));
    }

    /// <summary>The playing notes on the board: recent faint, the sounding notes (or the released one at a rest) on top;
    /// the next movement, the upcoming moves, their let-ring tags and (when switched on) the hand's movement line only while previewing.
    /// Each marker sits at the fret its note shows: a slide without a new attack moves a sounding note to the slid-to fret when its glide ends, a
    /// released note stays where it ended, and each slide landing ahead is drawn with the movement it belongs to (Next or Upcoming).
    /// A dead note is drawn as the dead-note X in its role's colour while it sounds, rests or fades.</summary>
    private void DrawPlayingNotes(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout)
    {
        var preview = _look.PreviewHorizon >= 0;
        if (preview && _look.MovementLine) foreach (var move in _movement) FretboardPlaybackMarkers.DrawMovement(d, ink, layout, move.From, move.To);
        if (_look.PreviewPrevious) foreach (var n in _playing.Recent)
        {
            var g = MarkerGeometry(PlaybackMarkerRole.Recent, layout);
            var fret = FretboardSlideRules.LastFret(n);
            if (n.Dead) MarkDead(d, ink, layout, n.StringIndex, fret, g.Radius, ink("InstrumentPast").WithOpacity(RecentBrightness(n)));
            else FretboardPlaybackMarkers.DrawRecent(d, ink, layout, n.StringIndex, fret, LabelOf(n.StringIndex, fret), g, NumberSize(PlaybackMarkerRole.Recent, g), RecentBrightness(n));
        }
        if (preview)
        {
            for (var i = 0; i < _playing.Upcoming.Count; i++)
            {
                var n = _playing.Upcoming[i];
                var g = MarkerGeometry(PlaybackMarkerRole.Upcoming, layout);
                FretboardPlaybackMarkers.DrawUpcoming(d, ink, layout, n.StringIndex, n.Fret, LabelOf(n.StringIndex, n.Fret), g, NumberSize(PlaybackMarkerRole.Upcoming, g),
                    UpcomingBrightness(_playing.UpcomingDepth[i]), _look.RingDots);
            }
            foreach (var cue in _playing.Cues)
            {
                if (cue.Depth == 0) continue;
                var g = MarkerGeometry(PlaybackMarkerRole.Upcoming, layout);
                FretboardPlaybackMarkers.DrawUpcoming(d, ink, layout, cue.String, cue.Fret, LabelOf(cue.String, cue.Fret), g, NumberSize(PlaybackMarkerRole.Upcoming, g),
                    UpcomingBrightness(cue.Depth), _look.RingDots);
            }
            foreach (var n in _playing.Next)
            {
                if (FretboardMovementRules.Repeats(_playing.Now, _playing.NowFrets, n)) continue;
                var role = _look.NextFollowUpcoming ? PlaybackMarkerRole.Upcoming : PlaybackMarkerRole.Next;
                var g = MarkerGeometry(role, layout);
                if (_look.NextFollowUpcoming) FretboardPlaybackMarkers.DrawUpcoming(d, ink, layout, n.StringIndex, n.Fret,
                    LabelOf(n.StringIndex, n.Fret), g, NumberSize(role, g), 1.0, _look.RingDots, "InstrumentNext");
                else FretboardPlaybackMarkers.DrawNext(d, ink, layout, n.StringIndex, n.Fret, LabelOf(n.StringIndex, n.Fret), g, NumberSize(role, g), _look.RingDots);
                if (_look.TechniqueTags) FretboardPlaybackMarkers.DrawTag(d, ink, layout, n, n.Fret, g, _look.FretNumberScale, ink("InstrumentNext"));
            }
            foreach (var cue in _playing.Cues)
            {
                if (cue.Depth != 0) continue;
                var role = _look.NextFollowUpcoming ? PlaybackMarkerRole.Upcoming : PlaybackMarkerRole.Next;
                var g = MarkerGeometry(role, layout);
                if (_look.NextFollowUpcoming) FretboardPlaybackMarkers.DrawUpcoming(d, ink, layout, cue.String, cue.Fret,
                    LabelOf(cue.String, cue.Fret), g, NumberSize(role, g), 1.0, _look.RingDots, "InstrumentNext");
                else FretboardPlaybackMarkers.DrawNext(d, ink, layout, cue.String, cue.Fret, LabelOf(cue.String, cue.Fret), g, NumberSize(role, g), _look.RingDots);
            }
        }
        for (var i = 0; i < _playing.Now.Count; i++)
        {
            var n = _playing.Now[i];
            var fret = NowFret(i);
            var g = MarkerGeometry(PlaybackMarkerRole.Now, layout);
            if (n.Dead) MarkDead(d, ink, layout, n.StringIndex, fret, g.Radius);
            else FretboardPlaybackMarkers.DrawNow(d, ink, layout, n.StringIndex, fret, LabelOf(n.StringIndex, fret), g, NumberSize(PlaybackMarkerRole.Now, g), _look.RingDots, _look.GlowIntensity, _look.GlowRadius);
            if (_look.TechniqueTags) FretboardPlaybackMarkers.DrawTag(d, ink, layout, n, fret, g, _look.FretNumberScale, ink("InstrumentCurrent"));
        }
        foreach (var n in _playing.Released)
        {
            var g = MarkerGeometry(PlaybackMarkerRole.ReleasedNow, layout);
            var fret = FretboardSlideRules.LastFret(n);
            if (n.Dead) MarkDead(d, ink, layout, n.StringIndex, fret, g.Radius, ink("InstrumentPast").WithOpacity(FretboardPlaybackMarkers.ReleasedRingOpacity));
            else FretboardPlaybackMarkers.DrawReleasedNow(d, ink, layout, n.StringIndex, fret, LabelOf(n.StringIndex, fret), g, NumberSize(PlaybackMarkerRole.ReleasedNow, g));
        }
    }

    /// <summary>The fret the sounding note at <paramref name="index"/> of Now shows (filled with the lists; its written fret if the lists predate it).</summary>
    private int NowFret(int index) => index < _playing.NowFrets.Count ? _playing.NowFrets[index] : _playing.Now[index].Fret;

    /// <summary>The radius and size factor of a role's marker on this board, from the number scale and the marker size setting.</summary>
    private FretboardPlaybackMarkers.Geometry MarkerGeometry(PlaybackMarkerRole role, FretboardGeometryRules.Layout layout) =>
        FretboardPlaybackMarkers.GeometryOf(role, layout.FretWidth, _look.FretNumberScale, FretboardMarkerSizeRules.Scale(_look.MarkerSizePercent), layout.StringGap)
            with { Wood = Grey(FretboardStyles.WoodLightness(_look.Style.Wood)) };

    private static UiColor Grey(byte lightness) => new(255, lightness, lightness, lightness);

    private double NumberSize(PlaybackMarkerRole role, FretboardPlaybackMarkers.Geometry g) => FretboardPlaybackMarkers.NumberSizeOf(role, g, _look.FretNumberScale);

    /// <summary>A marker on a sounding note: the note name inside the dot when note names are on, else the fret number.</summary>
    private void MarkDot(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout, int stringIndex, int fret, UiColor fill, double radius)
    {
        if (_look.RingDots && stringIndex >= 0 && stringIndex < layout.Strings)
        {
            var at = FretboardGeometryRules.PositionOfTab(layout, stringIndex, fret);
            d.Ellipse(null, new UiStroke(fill, FretboardPlaybackMarkers.RingDotWidth), at.X, at.Y, radius, radius);
            var text = d.Text(NoteNameOf(stringIndex, fret) ?? (fret + layout.CapoOf(stringIndex)).ToString(), Font, FretboardMarkerSizeRules.LabelFontSize(radius), ThemeColours.InkOn(ink("InstrumentBoard")), d.PixelsPerDip, weight: 700);
            d.DrawText(text, at.X - text.Width / 2, at.Y - text.Height / 2);
            return;
        }
        MarkFret(d, ink, layout, stringIndex, fret, fill, radius, NoteNameOf(stringIndex, fret));
    }

    // A cached delegate avoids allocating in steady playback frames. Only role colours change: background/theme detection and text stay intact.
    private Func<string, UiColor>? _baseNoteInk, _adjustedNoteInk;
    private Func<string, UiColor> NoteInk(Func<string, UiColor> ink)
    {
        _baseNoteInk = ink;
        return _adjustedNoteInk ??= AdjustedNoteColour;
    }

    // The person's own note colours replace the theme's role colours (the legend and every dot read them here), a default colour takes its role's default
    // opacity, then the note brightness applies. A next note that follows the upcoming colour takes only the colour: its opacity stays its own.
    private UiColor AdjustedNoteColour(string key)
    {
        var own = key switch
        {
            "InstrumentCurrent" or "FretNow" => _look.NowColour,
            "InstrumentNext" when _look.NextFollowUpcoming =>
                ThemeColours.WithAlpha(_look.UpcomingColour ?? _baseNoteInk!("InstrumentAccent"), _look.NextColour?.A ?? Alpha(FretNoteRole.Next)),
            "InstrumentNext" => _look.NextColour ?? ThemeColours.WithAlpha(_baseNoteInk!(key), Alpha(FretNoteRole.Next)),
            "InstrumentAccent" => _look.UpcomingColour ?? ThemeColours.WithAlpha(_baseNoteInk!(key), Alpha(FretNoteRole.Upcoming)),
            _ => null,
        };
        var colour = own ?? _baseNoteInk!(key);
        if (key is not ("InstrumentCurrent" or "FretNow" or "InstrumentNext" or "InstrumentAccent" or "InstrumentPast")) return colour;
        if (_look.NoteBrightness == 100) return colour;
        var alpha = FretboardStyles.BrightnessVeil(_look.NoteBrightness);
        if (_look.NoteBrightness >= 100) return ThemeColours.Brighten(colour, alpha);
        return new UiColor(colour.A, (byte)Math.Round(colour.R * (1 - alpha)), (byte)Math.Round(colour.G * (1 - alpha)), (byte)Math.Round(colour.B * (1 - alpha)));
    }

    private static byte Alpha(FretNoteRole role) => (byte)Math.Round(255 * FretNoteColours.DefaultOpacity(role));

    /// <summary>A neutral hollow ring for notes written at the score cursor when stopped or paused (distinct from live-playing colours).</summary>
    private void MarkWrittenRing(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout, int stringIndex, int fret, double radius)
    {
        if (stringIndex < 0 || stringIndex >= layout.Strings) return;
        var p = FretboardGeometryRules.PositionOfTab(layout, stringIndex, fret);
        var ring = ink("InstrumentText").WithOpacity(KeyboardInk.WrittenRing);
        var fill = ink("InstrumentBoard").WithOpacity(KeyboardInk.WrittenFill);
        d.Ellipse(fill, new UiStroke(ring, 2.2), p.X, p.Y, radius, radius);
        var label = NoteNameOf(stringIndex, fret) ?? (fret + layout.CapoOf(stringIndex)).ToString();
        var text = d.Text(label, Font, FretboardMarkerSizeRules.LabelFontSize(radius), ring, d.PixelsPerDip, weight: 700);
        d.DrawText(text, p.X - text.Width / 2, p.Y - text.Height / 2);
    }

    /// <summary>One fret marker: a filled bubble with its label inside (the fret's real place on the neck, its written fret plus its string's capo, unless a note name is given), inked for contrast on the bubble's colour.
    /// The label's font size follows the radius (see <see cref="FretboardMarkerSizeRules.LabelFontSize"/>), so a two-digit number still fits inside the dot.</summary>
    internal static void MarkFret(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout, int stringIndex, int fret, UiColor fill, double radius, string? label = null)
    {
        if (stringIndex < 0 || stringIndex >= layout.Strings) return;
        var p = FretboardGeometryRules.PositionOfTab(layout, stringIndex, fret);
        d.Ellipse(fill, new UiStroke(ink("InstrumentBackground"), 1.5), p.X, p.Y, radius, radius);
        // The bubble is drawn opaque for the ink choice, so a faded recent dot still gets a legible number.
        var opaque = new UiColor(255, fill.R, fill.G, fill.B);
        var text = d.Text(label ?? (fret + layout.CapoOf(stringIndex)).ToString(), Font, FretboardMarkerSizeRules.LabelFontSize(radius), ThemeColours.InkOn(opaque), d.PixelsPerDip, weight: 700);
        d.DrawText(text, p.X - text.Width / 2, p.Y - text.Height / 2);
    }

    /// <summary>
    /// The legend card's frame beside the board. Unit: 1 at the design size, smaller when the board is shorter so the card never grows taller than the board (never below
    /// <see cref="LegendMinUnit"/>); it sizes the text, the width and the gaps. TileH: the height of the colour tiles and of the Scales and Modify tiles, which also takes up any height the board has beyond the
    /// design size, so the card is as tall as the board at every size. Left and Top: the card's edges, bottom-aligned with the board and never above the board's top strip.
    /// TilesTop: the colour tiles' top edge. ActionH and SwitchH: the Scales and Modify tiles' height and the animation switch row's.
    /// </summary>
    private readonly record struct LegendBox(double Unit, double Left, double Top, double TileH, double Height, double TilesTop, double ActionH, double SwitchH);

    private LegendBox LegendFrame(UiRect board)
    {
        var motion = MotionRow;
        var design = LegendTopPad + LegendTitle + LegendRowsHeight + (ShowsLegendActions ? LegendScalesGap + LegendActionHeight : 0)
            + (motion ? LegendTileGap + LegendSwitchHeight : 0) + LegendCardPad;
        var unit = Math.Clamp(board.Height / design, LegendMinUnit, 1);
        var rows = motion ? 3 : 2;   // the board's spare height, shared by the tile rows (and the switch row)
        var stretch = Math.Max(0, board.Height - design * unit) / rows;
        var height = design * unit + rows * stretch;
        var top = Math.Max(LegendTopMinimum, board.Bottom - height);
        var tile = LegendTileHeight * unit + stretch;
        return new LegendBox(unit, board.Right + LegendGap - LegendCardPad, top, tile, height, top + (LegendTopPad + LegendTitle) * unit,
            motion ? LegendActionHeight * unit + stretch : tile, LegendSwitchHeight * unit + stretch);
    }

    /// <summary>
    /// True when the legend ends in the switch that turns the technique animation off and on: a fretboard legend with Scales and Modify, in a panel that can save the
    /// setting (<see cref="ShowsMotionSwitch"/>). The card then has a smaller gap over its title and flat Scales and Modify tiles, so it keeps its height.
    /// </summary>
    private bool MotionRow => ShowsMotionSwitch && ShowsLegendActions && _kind == InstrumentPanelKind.Fretboard;

    /// <summary>Set by the strip when it can save the technique animation setting: the legend then ends in its switch row.</summary>
    internal bool ShowsMotionSwitch { get; set; }

    // The legend's room over its title, the title row's height and the Scales and Modify tiles' height: smaller while the switch row is listed.
    private double LegendTopPad => MotionRow ? LegendCompactTopPad : LegendCardPad;
    private double LegendTitle => MotionRow ? LegendCompactTitleHeight : LegendTitleHeight;
    private double LegendActionHeight => MotionRow ? LegendFlatTileHeight : LegendTileHeight;

    /// <summary>True while Scales and Modify are flat tiles (icon beside the label) to make room for the switch row.</summary>
    internal bool LegendActionsFlat => HasLegend && !_look.LegendMinimised && MotionRow;

    /// <summary>Where the Scales and Modify tiles start: under the colour tiles and the recent row, when it is listed.</summary>
    private double LegendActionsTop(LegendBox box) =>
        box.TilesTop + box.TileH + (_look.PreviewPrevious ? LegendRowHeight * box.Unit : 0) + LegendScalesGap * box.Unit;

    /// <summary>The technique animation switch row under Scales and Modify, as wide as they are together, in panel coordinates, and the legend unit in
    /// real pixels; null when it is not listed.</summary>
    public (UiRect Rect, double Unit)? MotionSwitchBounds()
    {
        if (!HasLegend || _look.LegendMinimised || !MotionRow) return null;
        var s = LegendScale();
        var box = LegendFrame(LegendBoard());
        var y = LegendActionsTop(box) + box.ActionH + LegendTileGap * box.Unit;
        var (x, w) = LegendTileSpan(box.Left, 0, 1, box.Unit);
        return (new UiRect(x * s, y * s, w * s, box.SwitchH * s), box.Unit * s);
    }

    // The legend never shrinks below this fraction of its design size, so its names stay readable.
    private const double LegendMinUnit = 0.45;

    /// <summary>The colour legend beside the board: now, next, upcoming and recent while previewing, else now and recent only
    /// (the legend lists only what can appear), in the palette colours the legend uses.</summary>
    private void DrawLegend(IDrawContext d, Func<string, UiColor> ink, UiRect board)
    {
        if (_look.LegendMinimised) return;   // only the round restore button shows (FretboardLegendToggle)
        var rows = LegendRowVariants[(_look.PreviewHorizon >= 0 ? 2 : 0) | (_look.PreviewPrevious ? 1 : 0)];
        var box = LegendFrame(board);
        var (u, left, top) = (box.Unit, box.Left, box.Top);
        var x = left + LegendCardPad * u;        // the content's left edge
        var y0 = top + LegendTopPad * u;         // the content's top edge
        // The card: rounded, with its title over a thin rule; the colour tiles and the Scales and Modify tiles sit inside it.
        d.Rect(ink("FretboardCardFill"), new UiStroke(ink("FretboardCardStroke"), 1), left, top, LegendCardWidth * u, box.Height, 8 * u);
        var title = d.Text("Legend", Font, 12.5 * u, ink("FretboardCardTitle"), d.PixelsPerDip, weight: 600);
        d.DrawText(title, x + 2 * u, y0 + (LegendTitle * u - title.Height) / 2 - 2 * u);
        d.Line(new UiStroke(ink("FretboardCardStroke"), 1), left + 6 * u, y0 + (LegendTitle - 3) * u, left + (LegendCardWidth - 6) * u, y0 + (LegendTitle - 3) * u);
        var tiles = rows.Length - (_look.PreviewPrevious ? 1 : 0);
        var ty = box.TilesTop;
        var inner = (box.TileH - LegendTileHeight * u) / 2;   // a taller tile keeps its dot and name centred
        for (var i = 0; i < tiles; i++)
        {
            // One tile per colour: tinted and edged in its own colour, the dot over its name.
            var (tx, tw) = LegendTileSpan(left, i, tiles, u);
            var colour = ink(rows[i].Key);
            d.Rect(new UiColor(LegendTileTint, colour.R, colour.G, colour.B), new UiStroke(new UiColor(LegendTileEdge, colour.R, colour.G, colour.B), 1), tx, ty, tw, box.TileH, LegendTileRadius * u);
            d.Ellipse(colour, new UiStroke(ink("InstrumentWood"), 1.5), tx + tw / 2, ty + inner + 14 * u, (LegendDotRadius + 1) * u, (LegendDotRadius + 1) * u);
            var name = d.Text(rows[i].Label, Font, 11 * u, ink("InstrumentLegible"), d.PixelsPerDip);
            d.DrawText(name, tx + (tw - name.Width) / 2, ty + inner + 25 * u);
        }
        if (!_look.PreviewPrevious) return;
        // The recent colour has no setting, so it stays a plain row under the tiles.
        var y = ty + box.TileH;
        d.Ellipse(ink(rows[^1].Key), new UiStroke(ink("InstrumentWood"), 1.5), x + LegendDotX * u, y + LegendDotY * u, LegendDotRadius * u, LegendDotRadius * u);
        var label = d.Text(rows[^1].Label, Font, 12 * u, ink("InstrumentLegible"), d.PixelsPerDip);
        d.DrawText(label, x + 17 * u, y + (LegendRowHeight * u - label.Height) / 2);
    }

    // Tile alphas: the tint under the dot and name, and its edge.
    private const byte LegendTileTint = 0x33, LegendTileEdge = 0x88;

    /// <summary>The left edge and width of tile <paramref name="index"/> of <paramref name="count"/>, inside a card whose left edge is <paramref name="cardLeft"/>, at legend unit <paramref name="unit"/> (board units).</summary>
    private static (double X, double Width) LegendTileSpan(double cardLeft, int index, int count, double unit)
    {
        var gap = LegendTileGap * unit;
        var width = (LegendCardWidth * unit - 2 * LegendRowInset * unit - gap * (count - 1)) / count;
        return (cardLeft + LegendRowInset * unit + index * (width + gap), width);
    }

    /// <summary>The height of the legend's colour block at the design size: the tile row, and the recent row under it while it is listed.</summary>
    private double LegendRowsHeight => LegendTileHeight + (_look.PreviewPrevious ? LegendRowHeight : 0);

    // Immutable variants; never retain theme colours, sizes or per-panel state in this shared table.
    private static readonly ImmutableArray<ImmutableArray<(string Key, string Label)>> LegendRowVariants =
    [
        [("InstrumentCurrent", "Now")],
        [("InstrumentCurrent", "Now"), ("InstrumentPast", "Recent")],
        [("InstrumentCurrent", "Now"), ("InstrumentNext", "Next"), ("InstrumentAccent", "Upcoming")],
        [("InstrumentCurrent", "Now"), ("InstrumentNext", "Next"), ("InstrumentAccent", "Upcoming"), ("InstrumentPast", "Recent")],
    ];

    // A legend row's dot: its centre from the row's left and top, and its radius (board units).
    private const double LegendDotX = 6, LegendDotY = 7, LegendDotRadius = 4.5;

    // A clickable legend row is inset this far from the card's sides (board units), so it stays inside the card.
    private const double LegendRowInset = 8;

    /// <summary>The neck's whole visible extent (wood and binding), which the legend matches in height.</summary>
    internal UiRect LegendBoard() => _kind == InstrumentPanelKind.Keyboard ? KeysArea() : FretboardArtist.Frame(FretboardLayout(), FretInput.Bass, _look.Style);

    /// <summary>False where no Scales and Modify buttons are laid over the legend (Band view): the card then ends under the colour tiles, with no empty row.</summary>
    internal bool ShowsLegendActions { get; set; } = true;

    /// <summary>True when the panel shows the legend card: the fretboard and the keyboard share one legend (the same card, tiles, settings and buttons).</summary>
    internal bool HasLegend => _kind is InstrumentPanelKind.Fretboard or InstrumentPanelKind.Keyboard;

    /// <summary>The scale from the legend's units to panel pixels: the fretboard's drawing scale; the keyboard is drawn 1:1.</summary>
    private double LegendScale() => _kind == InstrumentPanelKind.Keyboard ? 1 : FretboardScale();

    /// <summary>The width the keyboard sets aside beside its keys for the legend: the open card, or the round restore button when minimised.</summary>
    internal double KeysSideReserve => CloseButtonReserve + KeyboardLegendColumn;

    private double KeyboardLegendColumn => _look.LegendMinimised ? MinimisedLegendReserve : LegendCardWidth + LegendGap - LegendCardPad;

    /// <summary>The legend tile for <paramref name="role"/> in the row of colour tiles, in panel coordinates: null on the keyboard and
    /// drums, and for next and upcoming while the legend does not list them (look-ahead off).</summary>
    public UiRect? LegendRowBounds(FretNoteRole role)
    {
        if (!HasLegend || _look.LegendMinimised) return null;
        var row = role == FretNoteRole.Now ? 0 : _look.PreviewHorizon < 0 ? -1 : role == FretNoteRole.Next ? 1 : 2;
        if (row < 0) return null;
        var board = LegendBoard();
        var s = LegendScale();
        var box = LegendFrame(board);
        var (x, w) = LegendTileSpan(box.Left, row, _look.PreviewHorizon < 0 ? 1 : 3, box.Unit);
        return new UiRect(x * s, box.TilesTop * s, w * s, box.TileH * s);
    }

    /// <summary>Where the Scales and Modify buttons go on a fretboard: two tiles in one row under the colour tiles, the same height and corners, in panel coordinates, and the size of one legend unit
    /// in real pixels (the drawing scale times the legend's own unit), which sizes their icon and text. Null for the keyboard and drums.</summary>
    public (UiRect Scales, UiRect Customize, double Unit)? ActionTileBounds()
    {
        if (!HasLegend || _look.LegendMinimised) return null;
        var board = LegendBoard();
        var s = LegendScale();
        var box = LegendFrame(board);
        var y = LegendActionsTop(box) * s;
        UiRect Tile(int index) { var (x, w) = LegendTileSpan(box.Left, index, 2, box.Unit); return new UiRect(x * s, y, w * s, box.ActionH * s); }
        return (Tile(0), Tile(1), box.Unit * s);
    }

    /// <summary>True while the fretboard's legend is minimised to its round button.</summary>
    internal bool LegendMinimised => HasLegend && _look.LegendMinimised;

    // The minimised legend's round button, in board units at the legend's unit; the minimise button in the title row.
    private const double LegendRestoreSize = 30, LegendMinimiseSize = 18;

    /// <summary>
    /// Where the legend's minimise and restore button goes, in panel coordinates, and the legend unit in real pixels: a small button at the right of the title row while the legend is open,
    /// the round restore button where the card's bottom-left corner was while it is minimised. Null for the keyboard and drums.
    /// </summary>
    public (UiRect Rect, bool Minimised, double Unit)? LegendToggleBounds()
    {
        if (!HasLegend) return null;
        var board = LegendBoard();
        var s = LegendScale();
        var box = LegendFrame(board);
        var (u, left, top) = (box.Unit, box.Left, box.Top);
        if (_look.LegendMinimised)
        {
            var cardBottom = top + box.Height;
            return (new UiRect(left * s, (cardBottom - LegendRestoreSize * u) * s, LegendRestoreSize * u * s, LegendRestoreSize * u * s), true, u * s);
        }
        var size = LegendMinimiseSize * u;
        return (new UiRect((left + LegendCardWidth * u - 6 * u - size) * s, (top + LegendTopPad * u + (LegendTitle * u - size) / 2 - 1.5 * u) * s, size * s, size * s), false, u * s);
    }
}
