using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using TabForge.Platform;
using TabForge.Services.Instruments;

namespace TabForge.Avalonia.Platform;

// Owns: the piano keyboard's keys: their press travel, the shading masks of ivory and ebony, and the glow behind sounding keys.
// Does not own: which notes sound or where the keys lie (InstrumentPanelView.cs).
// Tests: none of its own.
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
        if (t >= 1 && !key.Down) key.Start = 0;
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

    private bool IsKeyTravelling(int midi, long now) =>
        _travel is { } tr && (uint)midi < 128 && (tr[midi].Down || tr[midi].Start != 0);

    // Relative lighting overlays are shared across sizes, themes and all playback colours.
    private static class KeyLight
    {
        internal static readonly AvaloniaPaint Ivory = Light((0, -145), (.08, -32), (.22, 12), (.75, 0), (.93, 30), (1, -18));
        internal static readonly AvaloniaPaint Ebony = Light((0, -130), (.18, 20), (.72, 0), (.86, 60), (.89, -70), (1, -170));
        internal static readonly AvaloniaPaint Lip = Light((0, 28), (.16, 0), (.35, -55), (1, -120));
        internal static readonly AvaloniaPaint Felt = Light((0, -210), (.40, -95), (.62, 34), (1, -140));

        private static AvaloniaPaint Light(params (double Position, int Alpha)[] stops)
        {
            var brush = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
            foreach (var (position, alpha) in stops)
                brush.GradientStops.Add(new GradientStop(Color.FromUInt32(((uint)Math.Abs(alpha) << 24) | (alpha < 0 ? 0u : 0xffffffu)), position));
            return new AvaloniaPaint(brush.ToImmutable());
        }
    }

    // Five small lighting/shadow masks per visible keyboard (~85 KiB total). The live note colour stays beneath the mask.
    private AvaloniaImage? _ivory, _lip, _ebonyBody, _ebonyFront, _ebonyShadow;

    private bool _maskUnavailable;

    private bool HaveKeyMasks()
    {
        if (_maskUnavailable) return false;
        if (_ebonyShadow is not null) return true;
        try
        {
            _ivory = BuildIvoryMask();
            _lip = BuildLipMask();
            _ebonyBody = BuildEbonyBodyMask();
            _ebonyFront = BuildEbonyFrontMask();
            _ebonyShadow = BuildEbonyShadowMask();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            ReleaseKeyMasks();
            _maskUnavailable = true;
            return false;
        }
    }

    private static LinearGradientBrush Grad(bool vertical, params (double Position, int Alpha)[] stops)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(vertical ? 0 : 1, vertical ? 1 : 0, RelativeUnit.Relative)
        };
        foreach (var (position, alpha) in stops)
            brush.GradientStops.Add(new GradientStop(Color.FromUInt32(((uint)Math.Abs(alpha) << 24) | (alpha < 0 ? 0u : 0xffffffu)), position));
        return brush;
    }

    private static AvaloniaImage MakeMask(int width, int height, Action<DrawingContext> paint)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(width, height));
        using (var dc = bitmap.CreateDrawingContext()) paint(dc);
        return new AvaloniaImage(bitmap);
    }

    private static AvaloniaImage BuildIvoryMask() => MakeMask(32, 160, dc =>
    {
        // Satin vertical shading: felt AO at top, soft satin sheen, and subtle leading-edge catchlight.
        dc.DrawRectangle(KeyLight.Ivory.Brush, null, new Rect(0, 0, 32, 160), 2, 2);
        // Subtle horizontal crowning so adjacent white keys read as distinct blocks.
        dc.DrawRectangle(Grad(false, (0, -34), (.06, 12), (.5, 4), (.94, 8), (1, -38)), null, new Rect(0, 0, 32, 160), 2, 2);
    });

    private static AvaloniaImage BuildLipMask() => MakeMask(32, 24, dc =>
    {
        dc.DrawRectangle(KeyLight.Lip.Brush, null, new Rect(0, 0, 32, 24), 1, 1);
        dc.DrawRectangle(Grad(false, (0, -28), (.12, 0), (.88, 0), (1, -34)), null, new Rect(0, 0, 32, 24), 1, 1);
    });

    private static AvaloniaImage BuildEbonyBodyMask() => MakeMask(48, 128, dc =>
    {
        // Bevelled side walls (left catches soft top-left light, right is shaded).
        dc.DrawRectangle(Grad(false, (0, -155), (.04, 24), (.13, -72), (.87, -105), (.95, 8), (1, -180)), null, new Rect(0, 0, 48, 128), 3, 3);
        // Narrower raised playing surface (inset 6px on left/right = 12.5% each side).
        var top = new Rect(6, 0, 36, 128);
        dc.DrawRectangle(Grad(false, (0, 16), (.25, 24), (.68, 2), (1, -34)), null, top, 2.5, 2.5);
        // Vertical satin sheen + felt AO at rear, tapering cleanly to the front-ridge catchlight.
        dc.DrawRectangle(Grad(true, (0, -120), (.09, -28), (.28, 18), (.82, 0), (1, 14)), null, top, 2.5, 2.5);
    });

    private static AvaloniaImage BuildEbonyFrontMask() => MakeMask(48, 32, dc =>
    {
        // Outer base shadow/bevel.
        dc.DrawRectangle(Grad(false, (0, -135), (.12, -80), (.88, -125), (1, -185)), null, new Rect(0, 0, 48, 32), 2.5, 2.5);
        // Sculpted trapezoidal front face tapering from narrower playing surface (6..42) to wider base (1..47).
        var trap = new StreamGeometry();
        using (var g = trap.Open())
        {
            g.BeginFigure(new Point(6, 0), true);
            g.LineTo(new Point(42, 0));
            g.LineTo(new Point(47, 32));
            g.LineTo(new Point(1, 32));
            g.EndFigure(true);
        }
        dc.DrawGeometry(Grad(true, (0, 62), (.16, 14), (.34, -95), (1, -185)), null, trap);
        // Subtle left-to-right bevel shading across the front slope.
        dc.DrawGeometry(Grad(false, (0, -45), (.18, 14), (.75, -18), (1, -110)), null, trap);
    });

    private static AvaloniaImage BuildEbonyShadowMask() => MakeMask(64, 128, dc =>
    {
        // Soft multi-layered contact shadow with zero runtime blur.
        var s1 = KeyboardInk.ContactShadow(24);
        var s2 = KeyboardInk.ContactShadow(36);
        var s3 = KeyboardInk.ContactShadow(52);
        dc.DrawRectangle(s1, null, new Rect(1, 0, 62, 126), 10, 10);
        dc.DrawRectangle(s2, null, new Rect(4, 0, 56, 122), 8, 8);
        dc.DrawRectangle(s3, null, new Rect(7, 0, 50, 118), 6, 6);
    });

    private void ReleaseKeyMasks()
    {
        (_ivory?.Source as RenderTargetBitmap)?.Dispose();
        (_lip?.Source as RenderTargetBitmap)?.Dispose();
        (_ebonyBody?.Source as RenderTargetBitmap)?.Dispose();
        (_ebonyFront?.Source as RenderTargetBitmap)?.Dispose();
        (_ebonyShadow?.Source as RenderTargetBitmap)?.Dispose();
        _ivory = _lip = _ebonyBody = _ebonyFront = _ebonyShadow = null;
        _maskUnavailable = false;
    }

    private void DrawKey(IDrawContext d, Func<string, UiColor> ink, int midi, UiRect r, bool black, long now, TopLevel? host, bool restOnly = false)
    {
        var pressed = !restOnly && (_pressedKey == midi || _flashKey == midi);
        var down = !restOnly && (pressed || (_playbackShown && AnyMidi(_playing.Now, midi)));
        var travel = restOnly ? 0 : Travel(midi, down, now, host);
        var lit = restOnly ? (UiColor?)null : (pressed ? ink("InstrumentCurrent") : LitFill(midi, ink));
        var ebony = TabForge.Platform.Theme.ThemeColours.Blend(ink("KeyboardBlackKey"), KeyboardInk.Ebony, 0.72);
        var baseColour = black ? ebony : ink(_look.WhiteKeyKey);
        var fill = lit ?? ScaleKeyFill(midi, ink, baseColour);
        if (fill.A < 255) fill = TabForge.Platform.Theme.ThemeColours.Blend(baseColour, fill.WithOpacity(1), fill.A / 255.0);
        var radius = Math.Clamp(r.Width * (black ? .12 : .09), 1.0, black ? 2.2 : 2.4);
        var shadow = ink("FretboardWireShadow");
        var edge = new UiStroke(ink("InstrumentBoardEdge"), Math.Min(.85, r.Width * .10));

        if (black)
        {
            // Rear stays anchored under the felt; when pressed, front face shrinks and key descends toward white bed.
            var frontRest = Math.Clamp(r.Height * .165, 4.5, 17.0);
            var front = frontRest * (1 - .58 * travel);
            var bodyHeight = Math.Max(4, r.Height - front);
            var spreadX = r.Width * .21 * (1 - .55 * travel);
            var spreadY = r.Height * .085 * (1 - .58 * travel);

            if (host is not null && !AvaloniaDrawContext.ClipsAreSkipped && HaveKeyMasks())
            {
                d.Image(_ebonyShadow!, r.X - spreadX * .85, r.Y, r.Width + spreadX * 2.1, r.Height + spreadY);
                d.Rect(fill, edge, r.X, r.Y, r.Width, r.Height, radius);
                d.Image(_ebonyBody!, r.X, r.Y, r.Width, bodyHeight);
                d.Image(_ebonyFront!, r.X, r.Y + bodyHeight, r.Width, front);
            }
            else
            {
                d.Rect(shadow, null, r.X - spreadX * .5, r.Y, r.Width + spreadX * 1.3, r.Height + spreadY * .7, radius);
                d.Rect(fill, edge, r.X, r.Y, r.Width, r.Height, radius);
                if (d is AvaloniaDrawContext live) live.Rect(KeyLight.Ebony, null, r.X, r.Y, r.Width, bodyHeight + front, radius, radius);
            }

            if (travel > 0.01)
                d.Rect(shadow.WithOpacity(KeyboardInk.EbonyPress * travel), null, r.X, r.Y, r.Width, r.Height, radius);
            if (!restOnly && lit is null && !_playbackShown && IsLit(midi))
                d.Rect(null, new UiStroke(ink("InstrumentText").WithOpacity(KeyboardInk.LitRing), Math.Clamp(r.Width * .09, 1.3, 2.2)), r.X + 1.5, r.Y + 1.5, Math.Max(1, r.Width - 3), Math.Max(1, bodyHeight - 3), radius);
            if (!restOnly && lit is null && KeyShade(midi, ink) is { } shade)
                d.Rect(shade.WithOpacity(HoverShade.OverlayOpacity), null, r.X, r.Y, r.Width, r.Height, radius);
            return;
        }

        // White key: visible front face (~8.2% of height for ~9 deg tilt) that shortens as the key pivots down.
        var lipRest = Math.Clamp(r.Height * .082, 3.0, 14.0);
        var frontLip = lipRest * (1 - .74 * travel);
        var topHeight = Math.Max(4, r.Height - frontLip);

        d.Rect(fill, edge, r.X, r.Y, r.Width, r.Height, radius);
        if (host is not null && !AvaloniaDrawContext.ClipsAreSkipped && HaveKeyMasks())
        {
            d.Image(_ivory!, r.X, r.Y, r.Width, topHeight);
            d.Image(_lip!, r.X, r.Y + topHeight, r.Width, frontLip);
        }
        else if (d is AvaloniaDrawContext live)
        {
            live.Rect(KeyLight.Ivory, null, r.X, r.Y, r.Width, topHeight, radius, radius);
            live.Rect(KeyLight.Lip, null, r.X, r.Y + topHeight, r.Width, frontLip);
        }

        if (travel > 0.01)
        {
            // Depressed key sits lower than its neighbours, receiving soft inner side-wall shadows and deeper top AO.
            var wall = Math.Clamp(r.Width * .15, 1.5, 4.5) * travel;
            d.Rect(shadow.WithOpacity(KeyboardInk.IvoryPress * travel), null, r.X, r.Y, r.Width, topHeight, radius);
            d.Rect(shadow.WithOpacity(KeyboardInk.IvoryPressLeft * travel), null, r.X, r.Y, wall, topHeight);
            d.Rect(shadow.WithOpacity(KeyboardInk.IvoryPressRight * travel), null, r.Right - wall, r.Y, wall, topHeight);
        }
        if (!restOnly && lit is null && !_playbackShown && IsLit(midi))
            d.Rect(null, new UiStroke(ink("InstrumentText").WithOpacity(KeyboardInk.LitRing), Math.Clamp(r.Width * .08, 1.4, 2.4)), r.X + 1.5, r.Y + 1.5, Math.Max(1, r.Width - 3), Math.Max(1, topHeight - 3), radius);
        if (!restOnly && lit is null && KeyShade(midi, ink) is { } whiteShade)
            d.Rect(whiteShade.WithOpacity(HoverShade.OverlayOpacity), null, r.X, r.Y, r.Width, r.Height, radius);
    }

    private void DrawKeyboardGlow(IDrawContext d, Func<string, UiColor> ink, UiRect area, int lowest, int highest, double keyWidth)
    {
        var hasNow = _pressedKey is not null || _flashKey is not null || (_playbackShown && _playing.Now.Count > 0);
        if (!hasNow) return;
        var glow = _look.GlowIntensity;
        var colour = ink("InstrumentCurrent");
        var spreadMax = Math.Clamp(keyWidth * .42 * (_look.GlowRadius / 1.8), 3.0, 18.0);
        var whiteIndex = 0;
        for (var midi = lowest; midi <= highest; midi++)
        {
            var white = KeyboardGeometryRules.IsWhite(midi);
            var down = _pressedKey == midi || _flashKey == midi || (_playbackShown && _midiRole[midi] == MidiRoleNow);
            if (down)
            {
                var r = white
                    ? KeyboardGeometryRules.WhiteKeyRect(area, keyWidth, whiteIndex)
                    : KeyboardGeometryRules.BlackKeyRect(area, keyWidth, whiteIndex);
                var radius = Math.Clamp(r.Width * (white ? .09 : .12), 1.0, white ? 2.4 : 2.2);
                // Four concentric washes share the playing colour and need no blur surface.
                for (var i = 4; i > 0; i--)
                {
                    var pad = spreadMax * i / 4.0;
                    d.Rect(colour.WithOpacity(glow * (5 - i) / 22.0), null, r.X - pad, r.Y, r.Width + pad * 2, r.Height + pad * .75, radius + pad * .5);
                }
            }
            if (white) whiteIndex++;
        }
    }
}
