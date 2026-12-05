using TabForge.Audio.Contracts;

namespace TabForge.Playback;

// Owns: the scheduler thread's far sleep and its wake signal, and the 1 ms timer resolution held while playing.
// Does not own: when to sleep or for how long (PlaybackEngine.Scheduler.Output.cs SleepUntil).
// Tests: PlaybackSchedulerSleepTests.
// Threads: Sleep runs on the scheduler thread only; Set and Wake on any thread (a transport, seek, loop or refresh call wakes the sleep early).

/// <summary>The scheduler's wakeable sleep plus the shared 1 ms timer-resolution hold.</summary>
internal sealed class SchedulerTimer
{
    private readonly NativeTimer.Hold _resolution = new();
    // Never disposed: a ManualResetEventSlim makes no kernel handle unless its WaitHandle is read; spin count 0 so a wait never burns CPU.
    private readonly ManualResetEventSlim _wake = new(false, 0);

    public void Set(bool playing) { _resolution.Set(playing); Wake(); }

    public void Wake() => _wake.Set();

    /// <summary>Sleeps up to <paramref name="ms"/> or until Wake; a wake given before the sleep ends the next sleep at once, once.</summary>
    public void Sleep(int ms)
    {
        _wake.Wait(ms);
        _wake.Reset();
    }
}
