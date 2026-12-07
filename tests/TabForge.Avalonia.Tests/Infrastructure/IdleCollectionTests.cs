using System;
using TabForge.Avalonia.Platform;
using TabForge.Platform;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the guards of the idle collection's decision on a hand-driven clock: one run 3 s after the last trigger, each trigger restarting the wait,
/// and none while the busy probe says something plays.
/// Does not own: the triggers (an open, the last playback stop) or the collection itself (the GC).
/// Tests: TabForge.Avalonia.Platform.IdleCollection.
/// </summary>
public class IdleCollectionTests
{
    [Fact]
    public void ANewTriggerRestartsTheWaitAndTheCollectionRunsOnce()
    {
        var timer = new ClockTimer { Interval = TimeSpan.FromSeconds(3) };
        var runs = 0;
        var idle = new IdleCollection(timer, () => runs++);
        idle.Restart(() => false);
        timer.Advance(TimeSpan.FromSeconds(2));
        idle.Restart(() => false);   // e.g. a stop 2 s after an open
        timer.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(0, runs);
        timer.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, runs);
        timer.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, runs);   // one-shot
    }

    [Fact]
    public void TheCollectionIsSkippedWhileAnythingPlays()
    {
        var timer = new ClockTimer { Interval = TimeSpan.FromSeconds(3) };
        var runs = 0;
        var playing = true;
        var idle = new IdleCollection(timer, () => runs++);
        idle.Restart(() => playing);
        timer.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(0, runs);
        Assert.False(timer.IsEnabled);   // skipped, not retried: the next stop is the next trigger
        playing = false;
        timer.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, runs);
        idle.Restart(() => playing);
        timer.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(1, runs);
    }

    /// <summary>A one-shot timer on a clock the test moves: it ticks once its interval has passed since the last Start.</summary>
    private sealed class ClockTimer : IUiTimer
    {
        private TimeSpan _now, _due;
        public TimeSpan Interval { get; set; }
        public bool IsEnabled { get; private set; }
        public event EventHandler? Tick;

        public void Start()
        {
            IsEnabled = true;
            _due = _now + Interval;
        }

        public void Stop() => IsEnabled = false;

        public void Advance(TimeSpan by)
        {
            _now += by;
            if (IsEnabled && _now >= _due) Tick?.Invoke(this, EventArgs.Empty);
        }
    }
}
