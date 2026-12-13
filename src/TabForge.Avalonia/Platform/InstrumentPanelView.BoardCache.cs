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

    private void ReleaseBoardBitmap(bool resizing = false)
    {
        if (!resizing) _resizeDraw = null;
        _textureRelease?.Stop();
        _boardBitmap?.Dispose();
        _boardBitmap = null;
        _boardImage = null;
        _boardKey = null;
    }
}
