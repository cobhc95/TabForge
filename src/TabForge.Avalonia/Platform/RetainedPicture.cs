using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace TabForge.Avalonia.Platform;

// Owns: recording a control's static drawing once into a native Skia picture and adding it to the control's render data as one
//     operation. The compositor replays a control's whole render data whenever anything over it changes (every frame under a moving playhead); Avalonia's
//     managed replay of thousands of lines and glyph runs was most of the render thread's time, the picture's native replay culls to the changed area.
// Does not own: what is drawn (the caller's callback, through the same Avalonia drawing code, so the look is unchanged), when the control repaints.
//     On a GPU the raster is also kept as textures (PictureTileCache), so a frame redrawing part of it copies pixels instead of rasterising again.
// Threads: recorded on the UI thread, replayed on the render thread (a picture is immutable). The picture and its tiles are freed when the last
//     reference goes: the caller's handle (UI thread) and one per operation the render data holds (dropped on either thread), counted under one gate.
// Reflection: the Avalonia/Skia members are looked up once, on first use; a missing one is logged and the control draws directly, without a picture.
// Tests: TabForge.Avalonia.Tests.RetainedPictureBridgeTests and the score render tests.
internal static class RetainedPicture
{
    /// <summary>Records <paramref name="draw"/> (control coordinates, clipped to <paramref name="bounds"/>) and adds the picture to <paramref name="context"/>.
    /// Without <paramref name="tiles"/> the picture is always replayed directly (no GPU tiles; <paramref name="retired"/> may be null).</summary>
    public static void Draw(DrawingContext context, Rect bounds, DrawOptions options, RetiredTextures? retired, Action<DrawingContext> draw, bool tiles = true)
    {
        if (!IsAvailable) { DrawDirect(context, bounds, options, draw); return; }
        using var picture = Record(bounds, options, retired, draw, tiles);
        picture?.AddTo(context);
    }

    /// <summary>Records <paramref name="draw"/> as <see cref="Draw"/> does into a picture the caller keeps for later frames (null for empty bounds).</summary>
    public static Handle? Record(Rect bounds, DrawOptions options, RetiredTextures? retired, Action<DrawingContext> draw, bool tiles = true)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || Reflected.Value is not { } bridge) return null;
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom));
        var impl = (IDrawingContextImpl)bridge.WrapCanvas.Invoke(null, BindingFlags.DoNotWrapExceptions, null, new object[] { canvas, new Vector(96, 96) }, null)!;
        bridge.SubpixelText?.SetValue(impl, false);   // the wrapper turns sub-pixel text off for a canvas it cannot see; the window's layer draws it on
        using (var recording = (DrawingContext)bridge.Context.Invoke(BindingFlags.DoNotWrapExceptions, null, new object[] { impl, true }, null))
        using (recording.PushRenderOptions(options.Render))
        using (recording.PushTextOptions(options.Text))
            draw(recording);
        return new Handle(new SharedPicture(recorder.EndRecording(), tiles ? new PictureTileCache(retired!) : null), bounds);
    }

    /// <summary>The text, edge and bitmap options <paramref name="visual"/> draws with, so a recorded picture matches its direct drawing.</summary>
    public static DrawOptions OptionsOf(Visual visual) => new(new RenderOptions
    {
        EdgeMode = RenderOptions.GetEdgeMode(visual),
        BitmapInterpolationMode = RenderOptions.GetBitmapInterpolationMode(visual),
        BitmapBlendingMode = RenderOptions.GetBitmapBlendingMode(visual),
    }, TextOptions.GetTextOptions(visual));

    /// <summary>The edge and bitmap options and the text options (the text mode) a picture is recorded with; equal options record the same picture.</summary>
    public readonly record struct DrawOptions(RenderOptions Render, TextOptions Text);

    /// <summary>False when this Avalonia lacks the internal members a picture is recorded through: every drawing is then drawn directly (no retention).</summary>
    public static bool IsAvailable => Reflected.Value is not null;

    /// <summary>Draws <paramref name="draw"/> straight into <paramref name="context"/> with the options and clip a recording would have (the fallback).</summary>
    public static void DrawDirect(DrawingContext context, Rect bounds, DrawOptions options, Action<DrawingContext> draw)
    {
        using (context.PushClip(bounds))
        using (context.PushRenderOptions(options.Render))
        using (context.PushTextOptions(options.Text))
            draw(context);
    }

    /// <summary>Avalonia's internal members a recording needs: the Skia canvas wrapper, the DrawingContext over it, and the sub-pixel text switch.</summary>
    internal sealed record Bridge(MethodInfo WrapCanvas, ConstructorInfo Context, FieldInfo? SubpixelText);

    // Looked up on first use, not in a type initializer: a member missing after an Avalonia update leaves the pictures off (logged once)
    // instead of a TypeInitializationException on every frame.
    private static readonly Lazy<Bridge?> Reflected = new(() => Resolve(typeof(global::Avalonia.Skia.Helpers.DrawingContextHelper), typeof(DrawingContext).Assembly));

    // The public helper that wrapped a Skia canvas in Avalonia's drawing context became internal in Avalonia 12; it is called by name, and so is
    // the internal DrawingContext wrapper over the platform context.
    [DynamicDependency("WrapSkiaCanvas(SkiaSharp.SKCanvas,Avalonia.Vector)", typeof(global::Avalonia.Skia.Helpers.DrawingContextHelper))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors, "Avalonia.Media.PlatformDrawingContext", "Avalonia.Base")]
    internal static Bridge? Resolve(Type helper, Assembly media)
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var wrap = helper.GetMethod("WrapSkiaCanvas", any, new[] { typeof(SKCanvas), typeof(Vector) });
        var context = media.GetType("Avalonia.Media.PlatformDrawingContext")?.GetConstructor(any, new[] { typeof(IDrawingContextImpl), typeof(bool) });
        if (wrap is null || context is null)
        {
            TabForge.Services.Log.Trace.Error(TabForge.Services.Log.Trace.Ui, "retained pictures off: Avalonia's WrapSkiaCanvas or PlatformDrawingContext is missing; drawing directly");
            return null;
        }
        var subpixel = helper.Assembly.GetType("Avalonia.Skia.DrawingContextImpl")?.GetField("_disableSubpixelTextRendering", BindingFlags.Instance | BindingFlags.NonPublic);
        return new Bridge(wrap, context, subpixel);
    }

    /// <summary>The caller's reference to a recorded picture: each <see cref="AddTo"/> draws the same picture and its tiles again; disposing lets it go.</summary>
    internal sealed class Handle : IDisposable
    {
        private readonly SharedPicture _picture;
        private readonly Rect _bounds;
        private int _disposed;

        internal Handle(SharedPicture picture, Rect bounds) => (_picture, _bounds) = (picture, bounds);

        /// <summary>The recorded picture, for a test that compares it with a fresh record.</summary>
        internal SKPicture Picture => _picture.Picture;

        /// <summary>Adds the picture to <paramref name="context"/> as one operation, which holds its own reference until the render data drops it.</summary>
        public void AddTo(DrawingContext context)
        {
            _picture.AddRef();
            context.Custom(new PictureOperation(_picture, _bounds));
        }

        /// <summary>Drops the picture's GPU tiles now (they are freed by its next draw, which rasterises it directly until a new run of frames).</summary>
        public void DropTiles() => _picture.DropTiles();

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0) _picture.Release();
        }
    }

    /// <summary>One recorded picture and its tiles, shared by the handle and the operations over it; freed when the last reference goes.</summary>
    internal sealed class SharedPicture(SKPicture picture, PictureTileCache? tiles)
    {
        private readonly PictureTileCache? _tiles = tiles;
        private readonly object _gate = new();   // the render thread draws while the UI thread or the render data may drop a reference
        private int _references = 1;

        internal SKPicture Picture => picture;

        public void AddRef()
        {
            lock (_gate) _references++;
        }

        public void Release()
        {
            lock (_gate)
            {
                if (--_references > 0) return;
                _tiles?.Release();
                picture.Dispose();
            }
        }

        public void DropTiles()
        {
            lock (_gate) if (_references > 0) _tiles?.Release();
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            lock (_gate)
            {
                if (_references <= 0) return;
                var canvas = lease.SkCanvas;
                if (lease.CurrentOpacity >= 1 && lease.GrContext is { } gr && _tiles is not null
                    && _tiles.Draw(canvas, gr, picture, picture.CullRect, lease.SkSurface?.SurfaceProperties)) return;
                if (lease.CurrentOpacity >= 1) { canvas.DrawPicture(picture); return; }
                using var paint = new SKPaint { Color = new SKColor(255, 255, 255, (byte)Math.Round(lease.CurrentOpacity * 255)) };
                canvas.DrawPicture(picture, paint);
            }
        }
    }

    private sealed class PictureOperation(SharedPicture picture, Rect bounds) : ICustomDrawOperation
    {
        private int _disposed;

        public Rect Bounds => bounds;

        // The whole area counts as drawn, so the control stays hit-testable as it was with its paper or backdrop.
        public bool HitTest(Point p) => bounds.Contains(p);

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Render(ImmediateDrawingContext context)
        {
            if (System.Threading.Volatile.Read(ref _disposed) == 0) picture.Render(context);
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0) picture.Release();
        }
    }
}
