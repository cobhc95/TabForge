using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TabForge.Avalonia.Platform;
using TabForge.Presenters;
using TabForge.Presets;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the check that the fretboard lets its decoded wood, binding and inlay go once the still board is built, and that a later rebuild
/// (after the decode cache was collected) gives the same pixels.
/// Does not own: the board's drawing (FretboardBoardBitmapTests) or which texture a look uses (FretboardStyleTests).
/// Tests: InstrumentPanelView.BoardCache, FretboardAssets.ReleaseStill.
/// </summary>
public class FretboardTextureReleaseTests
{
    private static byte[] Pixels(RenderTargetBitmap bitmap)
    {
        var size = bitmap.PixelSize;
        using var readback = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var locked = readback.Lock();
        bitmap.CopyPixels(locked);
        var bytes = new byte[size.Width * size.Height * 4];
        for (var y = 0; y < size.Height; y++) Marshal.Copy(locked.Address + y * locked.RowBytes, bytes, y * size.Width * 4, size.Width * 4);
        return bytes;
    }

    [AvaloniaFact]
    public void TheStillBoardReleasesItsTexturesAndRebuildsTheSameBoardAfterwards()
    {
        var view = new InstrumentPanelView { VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top };
        view.Show(DemoSongFactory.Create().Tracks[0], Array.Empty<InstrumentLitNotes.Lit>());
        var window = new Window { Width = 1100, Height = 170, Content = view };
        window.Show();
        view.Kind = InstrumentPanelKind.Fretboard;
        using (window.CaptureRenderedFrame()) { }
        Assert.True(view.BoardBuildCount > 0);
        Assert.True(view.HoldsStillTextures);
        Assert.True(view.TextureReleasePending);

        var ink = AvaloniaPalette.InkOf(false);
        var before = Pixels(view.BoardBitmapAt(1, ink));
        view.ReleaseStillTextures();
        Assert.False(view.HoldsStillTextures);
        Assert.False(view.TextureReleasePending);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.Equal(before, Pixels(view.BoardBitmapAt(1, ink)));

        var builds = view.BoardBuildCount;
        view.ReleaseStillTextures();
        window.Width = 1000;
        using (window.CaptureRenderedFrame()) { }
        Assert.True(view.BoardBuildCount > builds);
        Assert.True(view.TextureReleasePending);
        window.Content = null;
        window.Close();
        Assert.False(view.TextureReleasePending);
    }
}
