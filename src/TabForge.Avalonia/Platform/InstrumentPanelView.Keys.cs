using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using TabForge.Platform;

namespace TabForge.Avalonia.Platform;

public sealed partial class InstrumentPanelView
{
    private struct KeyTravel
    {
        public bool Down;
        public long Changed;
        public double Start;
    }

    private KeyTravel[]? _travel;
    private Action<TimeSpan>? _keyFrame;
    private bool _keyFramePending;

    private double Travel(int midi, bool down, long now, TopLevel? host)
    {
        if (host is null || (uint)midi >= 128) return down ? 1 : 0;
        _travel ??= new KeyTravel[128];
        ref var key = ref _travel[midi];
        var t = Math.Clamp((now - key.Changed) / (key.Down ? 40.0 : 85.0), 0, 1);
        var target = key.Down ? 1 : 0;
        var depth = target + (key.Start - target) * (1 - t) * (1 - t);
        if (down != key.Down)
        {
            key = new KeyTravel { Down = down, Start = depth, Changed = now };
            t = 0;
        }
        if (t < 1 && !_keyFramePending)
        {
            _keyFramePending = true;
            host.RequestAnimationFrame(_keyFrame ??= _ =>
            {
                _keyFramePending = false;
                if (_kind == InstrumentPanelKind.Keyboard && IsEffectivelyVisible) InvalidateVisual();
            });
        }
        return depth;
    }

    // Relative lighting overlays are shared across sizes, themes and all playback colours.
    private static class KeyLight
    {
        internal static readonly AvaloniaPaint Ivory = Light((0,-170),(.12,-40),(.48,0),(.96,22),(1,130));
        internal static readonly AvaloniaPaint Ebony = Light((0,-150),(.18,12),(.69,0),(.82,58),(.84,138),(.88,-60),(1,-160));
        internal static readonly AvaloniaPaint Lip = Light((0,-92),(.7,-55),(1,-125));
        internal static readonly AvaloniaPaint Felt = Light((0,-208),(.42,-100),(.63,32),(1,-130));

        private static AvaloniaPaint Light(params (double Position, int Alpha)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
            foreach (var (position, alpha) in stops)
                brush.GradientStops.Add(new GradientStop(Color.FromUInt32(((uint)Math.Abs(alpha) << 24) | (alpha < 0 ? 0u : 0xffffffu)), position));
            return new AvaloniaPaint(brush.ToImmutable());
        }
    }

    // Three tiny lighting masks per visible keyboard. The live note colour stays beneath the mask.
    private AvaloniaImage? _ivory, _ebony, _lip;

    private bool _maskUnavailable;

    private bool HaveKeyMasks()
    {
        if (_maskUnavailable) return false;
        if (_lip is not null) return true;
        try
        {
            BuildMask(ref _ivory, KeyLight.Ivory, 192);
            BuildMask(ref _ebony, KeyLight.Ebony, 128);
            BuildMask(ref _lip, KeyLight.Lip, 16);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            ReleaseKeyMasks();
            _maskUnavailable = true;
            return false;
        }
    }

    private static void BuildMask(ref AvaloniaImage? saved, AvaloniaPaint light, int height)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(32, height));
        saved = new AvaloniaImage(bitmap);
        using (var dc = bitmap.CreateDrawingContext())
        {
            var corner = height > 16 ? 2 : 0;
            dc.DrawRectangle(light.Brush, null, new Rect(0, 0, 32, height), corner, corner);
        }
    }

    private void ReleaseKeyMasks()
    {
        (_ivory?.Source as RenderTargetBitmap)?.Dispose();
        (_ebony?.Source as RenderTargetBitmap)?.Dispose();
        (_lip?.Source as RenderTargetBitmap)?.Dispose();
        _ivory = _ebony = _lip = null;
        _maskUnavailable = false;
    }

    private void DrawKey(IDrawContext d, Func<string, UiColor> ink, int midi, UiRect r, bool black, long now, TopLevel? host)
    {
        var pressed = _pressedKey == midi || _flashKey == midi;
        var down = pressed || (_playbackShown && AnyMidi(_playing.Now, midi));
        var travel = Travel(midi, down, now, host);
        var lit = pressed ? ink("InstrumentCurrent") : LitFill(midi, ink);
        var baseColour = ink(black ? "KeyboardBlackKey" : _look.WhiteKeyKey);
        var fill = lit ?? ScaleKeyFill(midi, ink, baseColour);
        var lip = Math.Min(r.Width * .26, r.Height * .059);
        var height = r.Height - lip * (1 - .84 * travel);
        var radius = Math.Min(1.7, r.Width * .1);
        var shadow = ink("FretboardWireShadow");
        if (black)
            d.Rect(shadow, null, r.X - radius, r.Y, r.Width + radius * 2.4, height + radius * (2 - travel), radius);
        var edge = new UiStroke(ink("InstrumentBoardEdge"), Math.Min(.9, r.Width * .12));
        d.Rect(baseColour, edge, r.X, r.Y, r.Width, r.Height, radius);
        if (fill != baseColour) d.Rect(fill, null, r.X, r.Y, r.Width, r.Height, radius);
        if (host is not null && !AvaloniaDrawContext.ClipsAreSkipped && HaveKeyMasks())
        {
            d.Image(black ? _ebony! : _ivory!, r.X, r.Y, r.Width, height);
            d.Image(_lip!, r.X, r.Y + height, r.Width, r.Height - height);
        }
        else if (d is AvaloniaDrawContext live)
        {
            live.Rect(black ? KeyLight.Ebony : KeyLight.Ivory, null, r.X, r.Y, r.Width, height, radius, radius);
            live.Rect(KeyLight.Lip, null, r.X, r.Y + height, r.Width, r.Height - height);
        }
        if (black || travel > 0)
            d.Rect(shadow, null, r.X, r.Y, radius * (black ? 1 : travel), height, radius);
        if (black)
            d.Rect(ink("KeyboardNoteCap").WithOpacity(.26), null, r.Right - radius, r.Y, radius * .5, height * .83);
        if (lit is null && KeyShade(midi, ink) is { } shade)
            d.Rect(shade.WithOpacity(HoverShade.OverlayOpacity), null, r.X, r.Y, r.Width, r.Height, radius);
    }
}
