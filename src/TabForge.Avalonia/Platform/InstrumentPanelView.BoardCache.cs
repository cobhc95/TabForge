using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

// Owns: the fretboard's still part (wood, binding, inlays, wires, fret numbers and string labels) kept as one bitmap at device pixels, so a ringing
//   string redraws its strings and notes over it instead of the whole neck on every screen refresh. Rebuilt only when the size, scale, look, frets,
//   tuning, theme or DPI change.
// Does not own: the drawing itself (FretboardArtist), the live parts on top (InstrumentPanelView.Fretboard.cs).
//   Recording contexts (tests) and the video path (clips skipped) always draw live.
// Tests: TabForge.Avalonia.Tests.InstrumentPanelViewTests.
// Threads: UI thread only.
public sealed partial class InstrumentPanelView
{
    private readonly record struct BoardKey(Size Bounds, double Pixels, double Scale, FretboardGeometryRules.Layout Layout, FretboardStyles.Look Style, double MarkerBrightness, bool Bass, bool Light,
        int Palette, double FretNumberScale, bool StringNumbers, bool ShowNoteNames, int TuningHash);

    /// <summary>How many times the still board bitmap was built; a vibration frame never rebuilds it (a test/dev counter).</summary>
    internal int BoardBuildCount { get; private set; }

    // Share shaped fret labels across a resize burst, then drop them with the source textures.
    private AvaloniaDrawContext? _resizeDraw;
    private BoardKey? _boardKey;
    private RenderTargetBitmap? _boardBitmap;
    private AvaloniaImage? _boardImage;
    private DispatcherTimer? _textureRelease;

    /// <summary>Draws the still board from its bitmap, building it when its key changed; false when this surface draws it live.</summary>
    private bool DrawCachedBoard(IDrawContext d, Func<string, UiColor> ink, FretboardGeometryRules.Layout layout)
    {
        if (d is not AvaloniaDrawContext || AvaloniaDrawContext.ClipsAreSkipped || TopLevel.GetTopLevel(this) is not { } top) return false;
        var pixels = top.RenderScaling;
        var scale = FretboardScale();
        if (Bounds.Width <= 0 || Bounds.Height <= 0 || scale <= 0) return false;
        // The capo is drawn live and does not touch the still board, so dragging one never rebuilds it.
        var tuningHash = 0;
        foreach (var pitch in Tuning) unchecked { tuningHash = tuningHash * 31 + pitch; }
        unchecked { tuningHash = tuningHash * 31 + Tuning.Count; }
        var key = new BoardKey(Bounds.Size, pixels, scale, layout with { CapoByString = 0 }, _look.Style, _look.MarkerBrightness, FretInput.Bass,
            ActualThemeVariant == global::Avalonia.Styling.ThemeVariant.Light, AvaloniaPalette.PublishVersion, _look.FretNumberScale, _look.StringNumbers, _look.ShowNoteNames, tuningHash);
        if (_boardKey != key || _boardImage is null)
        {
            ReleaseBoardBitmap(resizing: true);
            try { BuildBoardBitmap(ink, layout, pixels, scale); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                TabForge.Services.Log.Trace.Error(TabForge.Services.Log.Trace.Ui, "fretboard bitmap: " + ex.Message);
                ReleaseBoardBitmap();
                return false;
            }
            _boardKey = key;
            RestartTextureRelease();
        }
        d.Image(_boardImage!, 0, 0, Bounds.Width / scale, Bounds.Height / scale);   // inside the panel's drawing scale: exactly the panel, pixel for pixel
        return true;
    }

    private void BuildBoardBitmap(Func<string, UiColor> ink, FretboardGeometryRules.Layout layout, double pixels, double scale)
    {
        var size = new PixelSize(Math.Max(1, (int)Math.Round(Bounds.Width * pixels)), Math.Max(1, (int)Math.Round(Bounds.Height * pixels)));
        var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));   // 96 with the scale drawn in below: a bitmap at another dpi misplaces images and loses what follows a clip
        _boardBitmap = bitmap;
        using (var context = bitmap.CreateDrawingContext())
        {
            var draw = (_resizeDraw ??= new AvaloniaDrawContext()).Use(context);
            draw.PushScale(scale * pixels, scale * pixels);
            var scene = new FretboardScene(draw, ink, layout, _look.Style, FretInput.Bass, _assets, _inlays, _look.MarkerBrightness);
            FretboardArtist.DrawBackdrop(scene);
            FretboardArtist.DrawInlays(scene);
            FretboardArtist.DrawWires(scene);
            DrawStaticLabels(draw, ink, layout);
            draw.Pop();
        }
        _boardImage = new AvaloniaImage(bitmap);
        BoardBuildCount++;
    }

    /// <summary>The still board's bitmap as the given display scale makes it (tests: headless windows are always at 1).</summary>
    internal RenderTargetBitmap BoardBitmapAt(double pixels, Func<string, UiColor> ink)
    {
        BuildBoardBitmap(ink, FretboardLayout(), pixels, FretboardScale());
        return _boardBitmap!;
    }

    // The textures are read only while the still board is built; a rebuild within the delay (an interactive resize) reuses them.
    private void RestartTextureRelease()
    {
        if (_textureRelease is null)
        {
            _textureRelease = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _textureRelease.Tick += (_, _) => ReleaseStillTextures();
        }
        _textureRelease.Stop();
        _textureRelease.Start();
    }

    /// <summary>Lets the decoded wood, binding and inlay go once the still board holds them (the release timer's tick; tests call it directly).</summary>
    internal void ReleaseStillTextures()
    {
        _textureRelease?.Stop();
        _resizeDraw = null;
        _assets.ReleaseStill();
    }

    /// <summary>Whether a texture release is scheduled, and whether the textures are still held (test readers).</summary>
    internal bool TextureReleasePending => _textureRelease?.IsEnabled == true;
    internal bool HoldsStillTextures => _assets.HoldsStill;

    private readonly record struct LegendKey(Size Bounds, double Pixels, double Scale, UiRect Board, InstrumentPanelKind Kind, bool Light, int Palette,
        int PreviewHorizon, bool PreviewPrevious, bool LegendMinimised, int NoteBrightness, TabForge.Platform.UiColor? NowColour,
        TabForge.Platform.UiColor? NextColour, TabForge.Platform.UiColor? UpcomingColour, bool NextFollowUpcoming, bool ShowsActions);

    private readonly record struct KeybedKey(Size Bounds, double Pixels, UiRect Area, int Lowest, int Highest, bool Light, int Palette,
        string WhiteKeyKey, bool ShowNoteNames, int ScaleRoot, string ScalePitches, string ScaleStyle, string ScaleColourKey,
        TabForge.Platform.UiColor? ScaleCustom, double ScaleStrength, double ScaleOpacity, bool ScaleEmphasiseRoot, bool ScaleDimOutside);

    private LegendKey? _legendKey;
    private RenderTargetBitmap? _legendBitmap;
    private AvaloniaImage? _legendImage;
    private double _legendLeft, _legendTop, _legendWidth, _legendHeight;

    private KeybedKey? _keybedKey;
    private RenderTargetBitmap? _keybedBitmap;
    private AvaloniaImage? _keybedImage;

    private void DrawCachedLegend(IDrawContext d, Func<string, UiColor> ink, UiRect board)
    {
        if (_look.LegendMinimised) return;
        if (d is not AvaloniaDrawContext || AvaloniaDrawContext.ClipsAreSkipped || TopLevel.GetTopLevel(this) is not { } top)
        {
            DrawLegend(d, ink, board);
            return;
        }
        var pixels = top.RenderScaling;
        var scale = LegendScale();
        if (Bounds.Width <= 0 || Bounds.Height <= 0 || scale <= 0 || pixels <= 0) return;
        var key = new LegendKey(Bounds.Size, pixels, scale, board, _kind, ActualThemeVariant == global::Avalonia.Styling.ThemeVariant.Light,
            AvaloniaPalette.PublishVersion, _look.PreviewHorizon >= 0 ? 1 : -1, _look.PreviewPrevious, _look.LegendMinimised,
            _look.NoteBrightness, _look.NowColour, _look.NextColour, _look.UpcomingColour, _look.NextFollowUpcoming, ShowsLegendActions);
        if (_legendKey != key || _legendImage is null)
        {
            ReleaseLegendBitmap();
            try { BuildLegendBitmap(ink, board, pixels, scale); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                ReleaseLegendBitmap();
                DrawLegend(d, ink, board);
                return;
            }
            _legendKey = key;
        }
        if (_legendImage is not null) d.Image(_legendImage, _legendLeft, _legendTop, _legendWidth, _legendHeight);
    }

    private void BuildLegendBitmap(Func<string, UiColor> ink, UiRect board, double pixels, double scale)
    {
        var box = LegendFrame(board);
        var totalScale = scale * pixels;
        var pad = 2.0 / totalScale;
        _legendLeft = box.Left - pad;
        _legendTop = box.Top - pad;
        var w = LegendCardWidth * box.Unit + pad * 2;
        var h = box.Height + pad * 2;
        var pw = Math.Max(1, (int)Math.Ceiling(w * totalScale));
        var ph = Math.Max(1, (int)Math.Ceiling(h * totalScale));
        _legendWidth = pw / totalScale;
        _legendHeight = ph / totalScale;
        var bitmap = new RenderTargetBitmap(new PixelSize(pw, ph), new Vector(96, 96));
        _legendBitmap = bitmap;
        using (var context = bitmap.CreateDrawingContext())
        {
            var draw = (_resizeDraw ??= new AvaloniaDrawContext()).Use(context);
            draw.PushScale(totalScale, totalScale);
            draw.PushTranslate(-_legendLeft, -_legendTop);
            DrawLegend(draw, ink, board);
            draw.Pop();
            draw.Pop();
        }
        _legendImage = new AvaloniaImage(bitmap);
    }

    private bool DrawCachedKeybed(IDrawContext d, Func<string, UiColor> ink, UiRect area, int lowest, int highest, double keyWidth, TopLevel? host)
    {
        if (d is not AvaloniaDrawContext || AvaloniaDrawContext.ClipsAreSkipped || host is null) return false;
        var pixels = host.RenderScaling;
        if (Bounds.Width <= 0 || Bounds.Height <= 0 || pixels <= 0) return false;
        var key = new KeybedKey(Bounds.Size, pixels, area, lowest, highest, ActualThemeVariant == global::Avalonia.Styling.ThemeVariant.Light,
            AvaloniaPalette.PublishVersion, _look.WhiteKeyKey, _look.ShowNoteNames, _look.ScaleRoot, _look.ScalePitches, _look.ScaleStyle,
            _look.ScaleColourKey, _look.ScaleCustom, _look.ScaleStrength, _look.ScaleOpacity, _look.ScaleEmphasiseRoot, _look.ScaleDimOutside);
        if (_keybedKey != key || _keybedImage is null)
        {
            ReleaseKeybedBitmap();
            try { BuildKeybedBitmap(ink, area, lowest, highest, keyWidth, pixels, host); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                ReleaseKeybedBitmap();
                return false;
            }
            _keybedKey = key;
        }
        d.Image(_keybedImage!, 0, 0, Bounds.Width, Bounds.Height);
        return true;
    }

    private void BuildKeybedBitmap(Func<string, UiColor> ink, UiRect area, int lowest, int highest, double keyWidth, double pixels, TopLevel host)
    {
        var size = new PixelSize(Math.Max(1, (int)Math.Round(Bounds.Width * pixels)), Math.Max(1, (int)Math.Round(Bounds.Height * pixels)));
        var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        _keybedBitmap = bitmap;
        using (var context = bitmap.CreateDrawingContext())
        {
            var draw = (_resizeDraw ??= new AvaloniaDrawContext()).Use(context);
            draw.PushScale(pixels, pixels);
            var whiteIndex = 0;
            for (var midi = lowest; midi <= highest; midi++)
            {
                if (!TabForge.Services.Instruments.KeyboardGeometryRules.IsWhite(midi)) continue;
                var r = TabForge.Services.Instruments.KeyboardGeometryRules.WhiteKeyRect(area, keyWidth, whiteIndex++);
                DrawKey(draw, ink, midi, r, false, 0, host, restOnly: true);
                ScaleKeyMark(draw, ink, midi, r, ignoreLit: true);
                if (midi % 12 != 0 && !(_look.ShowNoteNames && keyWidth >= KeyNameMinWidth)) continue;
                var label = draw.Text(KeyName(midi), Font, KeyNameFontSize, ink("KeyboardKeyLabel"), draw.PixelsPerDip);
                var labelLift = Math.Clamp(r.Height * .082, 3.0, 14.0) + 12;
                draw.DrawText(label, r.X + r.Width / 2 - label.Width / 2, r.Bottom - labelLift);
            }
            whiteIndex = 0;
            for (var midi = lowest; midi <= highest; midi++)
            {
                if (TabForge.Services.Instruments.KeyboardGeometryRules.IsWhite(midi)) { whiteIndex++; continue; }
                var r = TabForge.Services.Instruments.KeyboardGeometryRules.BlackKeyRect(area, keyWidth, whiteIndex);
                DrawKey(draw, ink, midi, r, true, 0, host, restOnly: true);
            }
            var felt = Math.Min(5, area.Height * .04);
            draw.Rect(ink("PianoFelt"), null, area.X, area.Y, area.Width, felt);
            draw.Rect(KeyLight.Felt, null, area.X, area.Y, area.Width, felt);
            draw.Pop();
        }
        _keybedImage = new AvaloniaImage(bitmap);
    }

    private void ReleaseLegendBitmap()
    {
        _legendBitmap?.Dispose();
        _legendBitmap = null;
        _legendImage = null;
        _legendKey = null;
    }

    private void ReleaseKeybedBitmap()
    {
        _keybedBitmap?.Dispose();
        _keybedBitmap = null;
        _keybedImage = null;
        _keybedKey = null;
    }

    private void ReleaseBoardBitmap(bool resizing = false)
    {
        if (!resizing) _resizeDraw = null;
        _textureRelease?.Stop();
        _boardBitmap?.Dispose();
        _boardBitmap = null;
        _boardImage = null;
        _boardKey = null;
        ReleaseLegendBitmap();
        ReleaseKeybedBitmap();
    }
}
