using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace TabForge.Avalonia.Diagnostics;

// Owns: the UI-thread heartbeat of the internal playback benchmark (PerfPlay): a timer thread posts one beat at a time to the UI thread and the
//     time each beat waited there is the UI thread's delay; the long ones are its stalls, kept with their time for the benchmark's figures.
// Does not own: what stalled the thread (a profiler tells), the benchmark itself (PerfPlay), frame gaps (PerfPlay's own playhead figures).
// Threads: Beat on any thread; the posted beat, Reset and Report on the UI thread.
// Tests: TabForge.Avalonia.Tests.UiHeartbeatTests.
/// <summary>Measures how long the UI thread keeps a posted job waiting. Only the internal benchmark creates one; the app never does.</summary>
internal sealed class UiHeartbeat : IDisposable
{
    /// <summary>A beat that waited at least this long is recorded as a stall.</summary>
    public const double StallMs = 50;
    private const int KeptStalls = 200;

    private readonly Action<Action> _post;
    private readonly Func<double> _nowMs;
    private readonly Action _arrived;
    private readonly List<(double AtMs, double DelayMs)> _stalls = new();
    private Timer? _timer;
    private int _waiting;      // 1 while a beat is posted and has not run: no second one is sent, so its wait is the whole stall
    private double _sentAtMs;
    private int _beats;
    private double _maxMs;

    /// <param name="post">Queues a job on the UI thread ahead of its other work.</param>
    /// <param name="nowMs">A monotonic clock in milliseconds.</param>
    public UiHeartbeat(Action<Action> post, Func<double> nowMs)
    {
        _post = post;
        _nowMs = nowMs;
        _arrived = Arrived;   // one delegate for every beat: the benchmark's allocation figure stays the app's
    }

    /// <summary>Starts beating every <paramref name="intervalMs"/> from a timer thread.</summary>
    public void Start(int intervalMs = 10) => _timer = new Timer(_ => Beat(), null, intervalMs, intervalMs);

    /// <summary>Sends one beat unless the last one still waits. Any thread.</summary>
    internal void Beat()
    {
        if (Interlocked.CompareExchange(ref _waiting, 1, 0) != 0) return;
        Volatile.Write(ref _sentAtMs, _nowMs());
        _post(_arrived);
    }

    private void Arrived()
    {
        var sent = Volatile.Read(ref _sentAtMs);
        var delay = _nowMs() - sent;
        _beats++;
        if (delay > _maxMs) _maxMs = delay;
        if (delay >= StallMs && _stalls.Count < KeptStalls) _stalls.Add((sent, delay));
        Volatile.Write(ref _waiting, 0);
    }

    /// <summary>Forgets what was measured so far (the benchmark's start-up is not its measurement).</summary>
    public void Reset()
    {
        _beats = 0;
        _maxMs = 0;
        _stalls.Clear();
    }

    /// <summary>The figures since the last <see cref="Reset"/>: one summary line, then the worst stalls, longest first, each with when its beat was sent.</summary>
    public IReadOnlyList<string> Report(int worst = 10)
    {
        var lines = new List<string> { FormattableString.Invariant($"ui_beats={_beats} ui_delay_max={_maxMs:F1} ui_stalls_over_{StallMs:F0}ms={_stalls.Count}") };
        lines.AddRange(_stalls.OrderByDescending(s => s.DelayMs).Take(worst)
            .Select(s => FormattableString.Invariant($"ui_stall at_ms={s.AtMs:F0} delay_ms={s.DelayMs:F1}")));
        return lines;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
