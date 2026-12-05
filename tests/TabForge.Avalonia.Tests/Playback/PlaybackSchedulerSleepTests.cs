using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using TabForge.Playback;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the scheduler's sleep plan (PlaybackEngine.FarSleepMs plus the final approach) and its wakeable sleep (SchedulerTimer): few passes
///     in a rest, reports still every interval, the event still on time, and a wake ends a far sleep at once.
/// Does not own: the scheduler loop itself (PlaybackSeekSwapTests, PlayheadClockTests).
/// Tests: this class.
/// </summary>
[Collection(TimingCollection.Name)]
public class PlaybackSchedulerSleepTests
{
    private const double LeadMs = 1, ReportMs = 16, MaxSleepMs = 15;   // PlaybackEngine's DispatchLeadMs, PositionIntervalMs, MaxSleepMs

    [Fact]
    public void ARestIsSleptThroughWithFewPassesWhileReportsKeepTheirCadenceAndTheEventIsOnTime()
    {
        const double eventMs = 500;
        double now = 0, lastReport = double.NegativeInfinity, maxGap = 0, firstReport = double.NaN;
        var passes = 0;
        while (eventMs > now + LeadMs)   // the dispatch horizon: due once it is within the lead
        {
            Assert.True(++passes < 1000, "the simulated scheduler never reached the event");
            if (now - lastReport >= ReportMs)
            {
                if (double.IsNegativeInfinity(lastReport)) firstReport = now; else maxGap = Math.Max(maxGap, now - lastReport);
                lastReport = now;
            }
            var wait = (eventMs - LeadMs) - now;
            if (wait <= 0.2) now += 0.05;   // Thread.Yield
            else if (wait <= 10) now += Math.Max(1, (int)Math.Min(Math.Ceiling(wait), MaxSleepMs));
            else now += PlaybackEngine.FarSleepMs(wait, 1.0, now - lastReport, refreshPending: false);
        }
        Assert.Equal(0, firstReport);
        Assert.InRange(passes, 1, (int)(eventMs / MaxSleepMs) + 5);
        Assert.InRange(maxGap, ReportMs, ReportMs + 1);
        Assert.InRange(now, eventMs - LeadMs, eventMs + LeadMs);
    }

    [Theory]
    [InlineData(400, 1.0, 0, true, 4)]                           // an arrangement refresh is waiting: keep the 4 ms tick
    [InlineData(400, 1.0, double.PositiveInfinity, false, 1)]    // no report yet: report at once
    [InlineData(400, 0.5, 0, false, 16)]                         // half speed: 32 ms to the next report, capped at one interval
    [InlineData(400, 2.0, 0, false, 8)]                          // double speed: the report is due after 8 wall ms
    [InlineData(12, 1.0, 0, false, 6)]                           // an event 12 ms away: wake 6 ms before it for the final approach
    public void TheFarSleepEndsAtTheNextReportOrTheApproach(double wait, double rate, double sinceReport, bool refresh, int expected) =>
        Assert.Equal(expected, PlaybackEngine.FarSleepMs(wait, rate, sinceReport, refresh));

    [Fact]
    public async Task AWakeEndsAFarSleepAtOnce()
    {
        var timer = new SchedulerTimer();
        var waker = Task.Run(() => { Thread.Sleep(20); timer.Wake(); });
        var clock = Stopwatch.StartNew();
        timer.Sleep(1000);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 199);
        await waker;
    }

    [Fact]
    public void AWakeBeforeTheSleepEndsOnlyTheNextSleep()
    {
        var timer = new SchedulerTimer();
        timer.Wake();
        var clock = Stopwatch.StartNew();
        timer.Sleep(1000);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 199);
        clock.Restart();
        timer.Sleep(60);
        Assert.True(clock.ElapsedMilliseconds >= 50, $"the second sleep returned after {clock.ElapsedMilliseconds} ms; the old wake was not cleared");
    }
}
