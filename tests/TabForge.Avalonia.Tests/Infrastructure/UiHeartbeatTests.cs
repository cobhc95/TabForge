using System;
using System.Collections.Generic;
using TabForge.Avalonia.Diagnostics;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the benchmark's UI-thread heartbeat records how long each beat waited for the UI thread: a long wait is one stall with its time and length,
/// no second beat is sent while one waits, short waits are not stalls, and Reset starts the measurement over.
/// Does not own: the benchmark (PerfPlay) or any real dispatcher timing.
/// Tests: this class.
/// </summary>
public sealed class UiHeartbeatTests
{
    [Fact]
    public void ABeatThatWaitsForTheUiThreadIsOneStallWithItsTimeAndLength()
    {
        var now = 0.0;
        var queued = new Queue<Action>();   // the UI thread's queue: a job runs when the test lets it
        using var heartbeat = new UiHeartbeat(queued.Enqueue, () => now);

        heartbeat.Beat();
        now = 3;
        queued.Dequeue()();   // the UI thread was free: 3 ms
        Assert.Equal(new[] { "ui_beats=1 ui_delay_max=3.0 ui_stalls_over_50ms=0" }, heartbeat.Report());

        now = 100;
        heartbeat.Beat();
        now = 180;
        heartbeat.Beat();   // the first still waits: nothing more is queued
        heartbeat.Beat();
        Assert.Single(queued);
        now = 253.5;
        queued.Dequeue()();   // the UI thread came back after 153.5 ms
        now = 300;
        heartbeat.Beat();
        now = 360;
        queued.Dequeue()();   // and once more after 60 ms
        Assert.Equal(new[]
        {
            "ui_beats=3 ui_delay_max=153.5 ui_stalls_over_50ms=2",
            "ui_stall at_ms=100 delay_ms=153.5",
            "ui_stall at_ms=300 delay_ms=60.0",
        }, heartbeat.Report());
        Assert.Equal(2, heartbeat.Report(worst: 1).Count);

        heartbeat.Reset();
        Assert.Equal(new[] { "ui_beats=0 ui_delay_max=0.0 ui_stalls_over_50ms=0" }, heartbeat.Report());
    }
}
