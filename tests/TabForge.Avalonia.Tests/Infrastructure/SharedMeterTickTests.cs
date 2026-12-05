using System;
using TabForge.Avalonia.Platform;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the meter tick's sleep: 33 ms while something sounds or a hard listener listens, the 1 s probe after QuietTicksToSleep quiet ticks, back to
/// 33 ms on Wake or on a probe that finds sound, and no timer at all while every window is minimised and no hard listener runs.
/// Does not own: what the meters show (MasterMeterTests, TrackMeterTests), the wiring to the engine (MainWindowEngineSync).
/// Tests: this class.
/// </summary>
public class SharedMeterTickTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(UiTiming.SharedMeterTickMs);
    private static readonly TimeSpan Probe = TimeSpan.FromMilliseconds(UiTiming.MeterProbeIntervalMs);

    private static (SharedMeterTick Tick, AvaloniaPlaybackSessionTests.FakeTimer Timer) Make()
    {
        var ui = new AvaloniaPlaybackSessionTests.FakeUiThread();
        return (new SharedMeterTick(ui), ui.FrameTimer);
    }

    private static void Fire(AvaloniaPlaybackSessionTests.FakeTimer timer, int times)
    {
        for (var i = 0; i < times; i++) timer.Fire();
    }

    [Fact]
    public void QuietAutoListenersSleepToTheProbeAndWakeRestoresTheFastTick()
    {
        var (tick, timer) = Make();
        var calls = 0;
        tick.SubscribeAuto(() => { calls++; return false; });
        Assert.Equal(Fast, timer.Interval);
        Fire(timer, SharedMeterTick.QuietTicksToSleep - 1);
        Assert.Equal(Fast, timer.Interval);
        timer.Fire();
        Assert.True(tick.Probing);
        Assert.Equal(Probe, timer.Interval);
        Assert.Equal(SharedMeterTick.QuietTicksToSleep, calls);

        tick.Wake();
        Assert.False(tick.Probing);
        Assert.Equal(Fast, timer.Interval);
        Assert.True(timer.IsEnabled);
    }

    [Fact]
    public void AProbeThatFindsSoundAndAListenerStillShowingKeepTheFastTick()
    {
        var (tick, timer) = Make();
        var showing = false;
        tick.SubscribeAuto(() => showing);
        Fire(timer, SharedMeterTick.QuietTicksToSleep);
        Assert.True(tick.Probing);
        showing = true;   // a sound no wake reported: the probe finds it
        timer.Fire();
        Assert.Equal(Fast, timer.Interval);
        Fire(timer, SharedMeterTick.QuietTicksToSleep * 2);   // still falling: never sleeps
        Assert.Equal(Fast, timer.Interval);
    }

    [Fact]
    public void AHardListenerPinsTheFastTick()
    {
        var (tick, timer) = Make();
        tick.SubscribeAuto(() => false);
        Action hard = () => { };
        tick.Subscribe(hard);
        Fire(timer, SharedMeterTick.QuietTicksToSleep * 2);
        Assert.False(tick.Probing);
        Assert.Equal(Fast, timer.Interval);
        tick.Unsubscribe(hard);
        Fire(timer, SharedMeterTick.QuietTicksToSleep);
        Assert.True(tick.Probing);
    }

    [Fact]
    public void EveryWindowMinimisedWithNoHardListenerStopsTheTimer()
    {
        var (tick, timer) = Make();
        object one = new(), two = new();
        tick.SubscribeAuto(() => true);
        tick.SetSuspended(one, false);
        tick.SetSuspended(two, false);
        tick.SetSuspended(one, true);
        Assert.True(timer.IsEnabled);   // the other window still shows the meters
        tick.SetSuspended(two, true);
        Assert.False(timer.IsEnabled);
        tick.Wake();
        Assert.False(timer.IsEnabled);   // a wake while minimised starts nothing

        Action hard = () => { };
        tick.Subscribe(hard);
        Assert.True(timer.IsEnabled);   // the tuner or an armed row keeps it running
        tick.Unsubscribe(hard);
        Assert.False(timer.IsEnabled);

        tick.SetSuspended(two, false);
        Assert.True(timer.IsEnabled);
        Assert.Equal(Fast, timer.Interval);
    }

    [Fact]
    public void TheLastListenerLeavingStopsTheTimer()
    {
        var (tick, timer) = Make();
        Func<bool> auto = () => false;
        tick.SubscribeAuto(auto);
        Assert.Equal(1, tick.ListenerCount);
        tick.UnsubscribeAuto(auto);
        Assert.False(timer.IsEnabled);
        Assert.Equal(0, tick.ListenerCount);
    }
}
