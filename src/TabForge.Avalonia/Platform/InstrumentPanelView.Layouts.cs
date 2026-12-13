using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Playback;
using TabForge.Presenters;
using TabForge.Services.Instruments;
using TabForge.Services.Music;

namespace TabForge.Avalonia.Platform;

// Owns: the keyboard and the drum key-map layouts of the panel (DrawKeyboard, DrawDrums).
// Does not own: the fretboard layout (InstrumentPanelView.cs), the palette (AvaloniaPalette) or the key rules (KeyboardGeometryRules, PercussionKeyMapRules).
// Tests: TabForge.Avalonia.Tests.InstrumentPanelViewTests.
public sealed partial class InstrumentPanelView
{
    /// <summary>The keys' labels: their size, and the narrowest key that carries a name for every key under the note names setting.</summary>
    private const double KeyNameFontSize = 9, KeyNameMinWidth = 12;
    /// <summary>The scale marks on the keys (circles and rings): the radius as a share of the key's width, its bounds, and its distance up from the bottom.</summary>
    private const double KeyMarkWidthShare = 0.28, KeyMarkMinRadius = 2.5, KeyMarkMaxRadius = 7, KeyMarkLift = 30;

    private void DrawKeyboard(IDrawContext d, Func<string, UiColor> ink)
    {
        var area = KeysArea();
        var (lowest, highest) = KeyRange();
        var keyWidth = area.Width / Math.Max(1, KeyboardGeometryRules.WhiteKeysIn(lowest, highest));
        if (area.Height <= 0 || keyWidth <= 0) return;
        var host = d is AvaloniaDrawContext && IsEffectivelyVisible ? TopLevel.GetTopLevel(this) : null;
        var noteInk = NoteInk(ink);
        var now = Environment.TickCount64;
        if (DrawCachedKeybed(d, ink, area, lowest, highest, keyWidth, host))
        {
            DrawActiveKeysOverCache(d, ink, noteInk, area, lowest, highest, keyWidth, now, host);
            if (_look.GlowIntensity > 0) DrawKeyboardGlow(d, noteInk, area, lowest, highest, keyWidth);
            var feltH = Math.Min(5, area.Height * .04);
            d.Rect(ink("PianoFelt"), null, area.X, area.Y, area.Width, feltH);
            if (d is AvaloniaDrawContext liveCached) liveCached.Rect(KeyLight.Felt, null, area.X, area.Y, area.Width, feltH);
            DrawCachedLegend(d, noteInk, area);
            return;
        }
        var whiteIndex = 0;
        for (var midi = lowest; midi <= highest; midi++)
        {
            if (!KeyboardGeometryRules.IsWhite(midi)) continue;
            var r = KeyboardGeometryRules.WhiteKeyRect(area, keyWidth, whiteIndex++);
            DrawKey(d, noteInk, midi, r, false, now, host);
            ScaleKeyMark(d, ink, midi, r);
            if (midi % 12 != 0 && !(_look.ShowNoteNames && keyWidth >= KeyNameMinWidth)) continue;
            var label = d.Text(KeyName(midi), Font, KeyNameFontSize, ink("KeyboardKeyLabel"), d.PixelsPerDip);
            var labelLift = Math.Clamp(r.Height * .082, 3.0, 14.0) + 12;
            d.DrawText(label, r.X + r.Width / 2 - label.Width / 2, r.Bottom - labelLift);
        }
        whiteIndex = 0;
        for (var midi = lowest; midi <= highest; midi++)
        {
            if (KeyboardGeometryRules.IsWhite(midi)) { whiteIndex++; continue; }
            var r = KeyboardGeometryRules.BlackKeyRect(area, keyWidth, whiteIndex);
            DrawKey(d, noteInk, midi, r, true, now, host);
        }
        if (_look.GlowIntensity > 0) DrawKeyboardGlow(d, noteInk, area, lowest, highest, keyWidth);
        var felt = Math.Min(5, area.Height * .04);
        d.Rect(ink("PianoFelt"), null, area.X, area.Y, area.Width, felt);
        if (d is AvaloniaDrawContext live) live.Rect(KeyLight.Felt, null, area.X, area.Y, area.Width, felt);
        DrawCachedLegend(d, noteInk, area);   // the same legend card as the fretboard's, beside the keys
    }

    private readonly bool[] _activeKeys = new bool[128];

    private void DrawActiveKeysOverCache(IDrawContext d, Func<string, UiColor> ink, Func<string, UiColor> noteInk,
        UiRect area, int lowest, int highest, double keyWidth, long now, TopLevel? host)
    {
        Array.Clear(_activeKeys);
        var anyActive = false;
        for (var midi = lowest; midi <= highest; midi++)
        {
            var active = _pressedKey == midi || _flashKey == midi || _hoverKey == midi
                || (_playbackShown ? _midiRole[midi] != 0 : IsLit(midi))
                || IsKeyTravelling(midi, now);
            if (!active) continue;
            _activeKeys[midi] = true;
            anyActive = true;
            if (KeyboardGeometryRules.IsWhite(midi))
            {
                if (midi - 1 >= lowest && !KeyboardGeometryRules.IsWhite(midi - 1)) _activeKeys[midi - 1] = true;
                if (midi + 1 <= highest && !KeyboardGeometryRules.IsWhite(midi + 1)) _activeKeys[midi + 1] = true;
            }
        }
        if (!anyActive) return;

        var whiteIndex = 0;
        for (var midi = lowest; midi <= highest; midi++)
        {
            if (!KeyboardGeometryRules.IsWhite(midi)) continue;
            if (_activeKeys[midi])
            {
                var r = KeyboardGeometryRules.WhiteKeyRect(area, keyWidth, whiteIndex);
                DrawKey(d, noteInk, midi, r, false, now, host);
                ScaleKeyMark(d, ink, midi, r);
                if (midi % 12 == 0 || (_look.ShowNoteNames && keyWidth >= KeyNameMinWidth))
                {
                    var label = d.Text(KeyName(midi), Font, KeyNameFontSize, ink("KeyboardKeyLabel"), d.PixelsPerDip);
                    var labelLift = Math.Clamp(r.Height * .082, 3.0, 14.0) + 12;
                    d.DrawText(label, r.X + r.Width / 2 - label.Width / 2, r.Bottom - labelLift);
                }
            }
            whiteIndex++;
        }
        whiteIndex = 0;
        for (var midi = lowest; midi <= highest; midi++)
        {
            if (KeyboardGeometryRules.IsWhite(midi)) { whiteIndex++; continue; }
            if (!_activeKeys[midi]) continue;
            var r = KeyboardGeometryRules.BlackKeyRect(area, keyWidth, whiteIndex);
            DrawKey(d, noteInk, midi, r, true, now, host);
        }
    }

    /// <summary>A key's label: C keys carry their octave; with the note names setting every key carries its name, when the key is wide enough.</summary>
    private static string KeyName(int midi) =>
        midi % 12 == 0 ? MusicTheoryService.NoteName(midi) : MusicTheoryService.NoteNames[midi % 12];

    /// <summary>The drum key map: every GM sound labelled "N - Name" in columns, the lit ones glowing in the current colour.</summary>
    private void DrawDrums(IDrawContext d, Func<string, UiColor> ink)
    {
        var grid = PercussionKeyMapRules.GridFor(Bounds.Width, Bounds.Height);
        var fontSize = PercussionKeyMapRules.LabelFontSize(grid);
        for (var i = 0; i < PercussionKeyMapRules.Names.Count; i++)
        {
            var rect = PercussionKeyMapRules.CellRect(grid, i);
            var midi = PercussionKeyMapRules.FirstNote + i;
            var fill = LitFill(midi, ink);
            var lit = fill is not null;
            if (KeyShade(midi, ink) is { } shade) d.Rect(shade, null, rect.X, rect.Y, rect.Width, rect.Height, 3);
            if (fill is { } f) d.Rect(f.WithOpacity(0.8), new UiStroke(f.WithOpacity(0.9), 1), rect.X, rect.Y, rect.Width, rect.Height, 3);
            var label = d.Text(PercussionKeyMapRules.Label(midi, DrumLabelOf(midi)), Font, fontSize, ink(lit ? "InstrumentText" : "InstrumentMuted"), d.PixelsPerDip, weight: lit ? 700 : 400);
            d.DrawText(label, rect.X + 4, rect.Y + (grid.CellHeight - fontSize * 1.35) / 2);
        }
    }
}
