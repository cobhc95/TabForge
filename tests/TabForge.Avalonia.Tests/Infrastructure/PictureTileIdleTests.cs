using System.Diagnostics;
using Avalonia.Headless.XUnit;
using SkiaSharp;
using TabForge.Avalonia.Platform;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the guards of the retained pictures' GPU tile lifetime as pure state: tiles from a run's third frame, the idle wait restarted at most twice a
/// second, and the idle tick dropping only held tiles. Headless rendering has no GPU context, so no tile is ever made there to count live.
/// Does not own: the tiles' pixels or the retained picture itself (RetainedPictureBridgeTests).
/// Tests: TabForge.Avalonia.Platform.PictureTileCache, TabForge.Avalonia.Platform.RetiredTextures.
/// </summary>
public class PictureTileIdleTests
{
    private static long Ms(double ms) => (long)(ms * Stopwatch.Frequency / 1000);

    [Fact]
    public void TilesAreMadeFromTheThirdFrameOfARunOnly()
    {
        long last = long.MinValue / 2;
        var streak = 0;
        var start = Ms(10_000);
        Assert.False(PictureTileCache.InRun(start, ref last, ref streak));   // a still app's single paint
        Assert.False(PictureTileCache.InRun(start + Ms(16), ref last, ref streak));
        Assert.True(PictureTileCache.InRun(start + Ms(32), ref last, ref streak));
        Assert.True(PictureTileCache.InRun(start + Ms(48), ref last, ref streak));
        Assert.False(PictureTileCache.InRun(start + Ms(700), ref last, ref streak));   // a gap over 500 ms starts a new run
        Assert.False(PictureTileCache.InRun(start + Ms(716), ref last, ref streak));
        Assert.True(PictureTileCache.InRun(start + Ms(732), ref last, ref streak));
    }

    // RetiredTextures takes Dispatcher.UIThread when made: on a plain test's pool thread that could make the pool thread Avalonia's UI thread.
    [AvaloniaFact]
    public void TheIdleWaitIsRestartedAtMostTwiceASecond()
    {
        var bin = new RetiredTextures(() => { });
        var start = Ms(10_000);
        Assert.True(bin.Due(start));
        Assert.False(bin.Due(start + Ms(16)));
        Assert.False(bin.Due(start + Ms(499)));
        Assert.True(bin.Due(start + Ms(500)));
        Assert.False(bin.Due(start + Ms(990)));
    }

    [AvaloniaFact]
    public void TheIdleTickDropsHeldTilesAndNothingOnceTheyAreGone()
    {
        var drops = 0;
        var bin = new RetiredTextures(() => drops++);
        bin.Idle();
        Assert.Equal(0, drops);   // no tiles: no repaint
        bin.Created();
        bin.Created();
        Assert.Equal(2, bin.LiveTiles);
        bin.Idle();
        Assert.Equal(1, drops);   // tiles held after the run: one repaint drops them
        using (var surface = SKSurface.Create(new SKImageInfo(1, 1)))
        {
            bin.Add(surface.Snapshot());
            bin.Add(surface.Snapshot());
        }
        bin.Free();
        Assert.Equal(0, bin.LiveTiles);
        bin.Idle();
        Assert.Equal(1, drops);
    }
}
