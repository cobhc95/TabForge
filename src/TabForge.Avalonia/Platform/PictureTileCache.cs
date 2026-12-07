using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Avalonia.Threading;
using SkiaSharp;

namespace TabForge.Avalonia.Platform;

// Owns: one retained picture's raster, kept as GPU textures in device-pixel tiles at the exact scale and sub-pixel offset it is shown at, so a frame
//     that redraws part of it copies tiles instead of rasterising thousands of lines and glyphs again. Textures live in GPU memory, not the process heap.
//     Tiles are made only in a run of frames and dropped about 2 s after it (RetiredTextures), so a still app holds none; both paths draw the same picture.
// Does not own: the picture (RetainedPicture's shared picture), the canvas, when a frame draws.
// Threads: render thread only (Draw), except Release, which only queues the textures; they are freed on the render thread, where the GPU context is current.
// Tests: PictureTileIdleTests, OffThreadDispatcherGuardTests.
internal sealed class PictureTileCache
{
    /// <summary>A tile's side in device pixels.</summary>
    private const int TileSize = 512;

    /// <summary>The most tiles one picture keeps (about 1 MB of GPU memory each); more than a 4K screen's worth, so a full view never thrashes.</summary>
    private const int MaxTiles = 64;

    private readonly RetiredTextures _retired;

    // Sub-pixel text as the window's own layer draws it; a surface without a pixel geometry draws text in grey.
    private static readonly SKSurfaceProperties LcdText = new(SKPixelGeometry.RgbHorizontal);

    /// <summary>The longest gap between two draws of one run of frames (a playhead, a scroll, a drag).</summary>
    private static readonly long RunGap = Stopwatch.Frequency / 2;   // half a second: a slow remote session (4 frames a second) still counts as a run

    private readonly Dictionary<(int X, int Y), SKImage> _tiles = new();
    private GRContext? _gr;
    private float _scale, _offsetX, _offsetY;
    private bool _keyed;
    private long _lastDraw = long.MinValue / 2;
    private int _streak;

    /// <param name="retired">The owning view's bin: a later draw of that view frees the textures this cache drops.</param>
    public PictureTileCache(RetiredTextures retired) => _retired = retired;

    /// <summary>Counts a draw at <paramref name="now"/> (Stopwatch ticks) into its run; true from the run's third frame, when tiles pay for themselves.</summary>
    internal static bool InRun(long now, ref long last, ref int streak)
    {
        streak = now - last <= RunGap ? Math.Min(streak + 1, 2) : 0;
        last = now;
        return streak >= 2;
    }

    /// <summary>Draws <paramref name="picture"/> through the tiles; false when the transform cannot be cached (the caller then draws the picture itself).</summary>
    public bool Draw(SKCanvas canvas, GRContext gr, SKPicture picture, SKRect bounds, SKSurfaceProperties? props)
    {
        _retired.Free();
        var now = Stopwatch.GetTimestamp();
        var run = InRun(now, ref _lastDraw, ref _streak);
        var m = canvas.TotalMatrix;
        if (m.SkewX != 0 || m.SkewY != 0 || m.Persp0 != 0 || m.Persp1 != 0 || m.ScaleX <= 0 || Math.Abs(m.ScaleX - m.ScaleY) > 1e-4f) return false;
        var scale = m.ScaleX;
        var originX = MathF.Floor(m.TransX);
        var originY = MathF.Floor(m.TransY);
        var offsetX = m.TransX - originX;
        var offsetY = m.TransY - originY;
        // A new scale or sub-pixel offset (a zoom, a smooth scroll step) needs new tiles; while it keeps changing, the picture draws directly.
        if (!_keyed || !ReferenceEquals(gr, _gr) || Math.Abs(scale - _scale) > 1e-5f || Math.Abs(offsetX - _offsetX) > 1e-3f || Math.Abs(offsetY - _offsetY) > 1e-3f)
        {
            var wasKeyed = _keyed;
            Release();
            (_gr, _scale, _offsetX, _offsetY, _keyed) = (gr, scale, offsetX, offsetY, true);
            if (wasKeyed) return false;
        }
        // The tiles the frame's clip touches, in the picture's device grid (device pixels less the integer origin).
        var clip = canvas.DeviceClipBounds;
        var extent = new SKRect(bounds.Left * scale + offsetX, bounds.Top * scale + offsetY, bounds.Right * scale + offsetX, bounds.Bottom * scale + offsetY);
        var left = Math.Max(clip.Left - originX, extent.Left);
        var top = Math.Max(clip.Top - originY, extent.Top);
        var right = Math.Min(clip.Right - originX, extent.Right);
        var bottom = Math.Min(clip.Bottom - originY, extent.Bottom);
        if (right <= left || bottom <= top) return true;
        int x0 = (int)MathF.Floor(left / TileSize), y0 = (int)MathF.Floor(top / TileSize), x1 = (int)MathF.Floor((right - 1) / TileSize), y1 = (int)MathF.Floor((bottom - 1) / TileSize);
        if ((x1 - x0 + 1) * (y1 - y0 + 1) > MaxTiles) return false;
        // A still app's paint (one frame, then nothing) draws directly: tiles are made only once a run of frames is under way, so they are not held idle.
        if (!run)
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                    if (!_tiles.ContainsKey((x, y))) return false;
        canvas.Save();
        canvas.ResetMatrix();
        try
        {
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    if (Tile(gr, picture, x, y, props) is not { } image) return false;
                    canvas.DrawImage(image, originX + x * TileSize, originY + y * TileSize);
                }
        }
        finally { canvas.Restore(); }
        _retired.Touch(now);
        return true;
    }

    private SKImage? Tile(GRContext gr, SKPicture picture, int x, int y, SKSurfaceProperties? props)
    {
        if (_tiles.TryGetValue((x, y), out var image)) return image;
        if (_tiles.Count >= MaxTiles) Release();
        var info = new SKImageInfo(TileSize, TileSize, SKImageInfo.PlatformColorType, SKAlphaType.Premul);
        // Unbudgeted: tiles are held on purpose, so inside Skia's resource budget they would only push its reusable scratch textures out.
        using var surface = SKSurface.Create(gr, false, info, props ?? LcdText);
        if (surface is null) return null;
        _retired.Created();
        var canvas = surface.Canvas;
        canvas.Clear();
        canvas.Translate(_offsetX - x * TileSize, _offsetY - y * TileSize);
        canvas.Scale(_scale);
        canvas.DrawPicture(picture);
        image = surface.Snapshot();
        _tiles[(x, y)] = image;
        return image;
    }

    /// <summary>Drops every tile; the textures are freed by the next render-thread draw.</summary>
    public void Release()
    {
        foreach (var image in _tiles.Values) _retired.Add(image);
        _tiles.Clear();
        _keyed = false;
    }

}

/// <summary>
/// GPU textures a view's retained pictures dropped; freed by the view's next render-thread draw, where the GPU context is current. Also the view's
/// idle drop: about 2 s after the last frame drawn from tiles, <c>drop</c> makes the view's pictures let go of their tiles (a repaint recording a new
/// picture, or a kept picture's <see cref="RetainedPicture.Handle.DropTiles"/> and a repaint), and the next draw frees them and draws directly.
/// </summary>
internal sealed class RetiredTextures
{
    private static readonly long SignalGap = Stopwatch.Frequency / 2;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(2);

    private readonly ConcurrentQueue<SKImage> _images = new();
    private readonly Action _drop;
    private readonly Action _arm;   // cached, so a signal allocates only the dispatcher's own operation
    // Taken where the view makes this (UI thread): Touch runs on the render thread, where reading Dispatcher.UIThread could make that thread the UI one.
    private readonly Dispatcher _ui = Dispatcher.UIThread;
    private long _lastSignal = long.MinValue / 2;   // render thread only
    private int _live;
    private DispatcherTimer? _idle;   // UI thread only; made on the first frame drawn from tiles

    /// <param name="drop">Drops the view's tiles and repaints it (UI thread); the dropped textures are freed by the next draw.</param>
    public RetiredTextures(Action drop)
    {
        _drop = drop;
        _arm = Arm;
    }

    /// <summary>The tiles the view's pictures hold now (0 without a GPU, as in headless rendering).</summary>
    internal int LiveTiles => Volatile.Read(ref _live);

    /// <summary>A tile was made.</summary>
    internal void Created() => Interlocked.Increment(ref _live);

    /// <summary>A tile its cache dropped.</summary>
    public void Add(SKImage image)
    {
        Interlocked.Decrement(ref _live);
        _images.Enqueue(image);
    }

    public void Free()
    {
        while (_images.TryDequeue(out var image)) image.Dispose();
    }

    /// <summary>Render thread, each frame drawn from tiles: restarts the idle wait, through the UI thread at most twice a second (never per frame).</summary>
    public void Touch(long now)
    {
        if (Due(now)) _ui.Post(_arm, DispatcherPriority.Background);
    }

    /// <summary>True when <paramref name="now"/> (Stopwatch ticks) is half a second or more after the last signal, which it becomes.</summary>
    internal bool Due(long now)
    {
        if (now - _lastSignal < SignalGap) return false;
        _lastSignal = now;
        return true;
    }

    private void Arm()
    {
        _idle ??= new DispatcherTimer(IdleDelay, DispatcherPriority.Background, (_, _) => Idle());
        _idle.Stop();
        _idle.Start();
    }

    /// <summary>The idle wait ended (UI thread): tiles still held are dropped through one more paint.</summary>
    internal void Idle()
    {
        _idle?.Stop();
        if (LiveTiles > 0) _drop();
    }
}
