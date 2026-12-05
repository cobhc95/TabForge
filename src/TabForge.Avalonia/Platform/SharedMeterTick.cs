using System;
using System.Collections.Generic;
using System.Threading;
using TabForge.Platform;

namespace TabForge.Avalonia.Platform;

// Owns: the one meter tick the meters, the armed-row levels and the tuner share: a single UI timer while anyone listens, none when nobody does.
//   Hard listeners (armed-row levels, tuner) keep it at 33 ms. Auto listeners (master meter, track meters) say whether they still show something;
//   after QuietTicksToSleep quiet ticks with no hard listener it drops to the 1 s probe until Wake (sound may start) or an auto listener shows something,
//   and it stops while every registered window is minimised and no hard listener runs.
//   One instance per app (AppServices); a listener that never unsubscribes is released by Dispose.
// Does not own: the polls themselves (ArmedRowLayer, TunerWindow, the meters) or the intervals (UiTiming.SharedMeterTickMs, UiTiming.MeterProbeIntervalMs).
// Tests: SharedMeterTickTests.
// Threads: UI thread, except Wake (any thread, no waiting).
public sealed class SharedMeterTick : IDisposable
{
    /// <summary>Quiet ticks (1.5 s at 33 ms) before the tick drops to the probe interval.</summary>
    public const int QuietTicksToSleep = 45;

    private readonly HashSet<Action> _listeners = new();
    private readonly HashSet<Func<bool>> _auto = new();
    private readonly Dictionary<object, bool> _minimised = new(ReferenceEqualityComparer.Instance);
    private readonly IUiThread? _givenUi;
    private IUiThread? _ui;
    private IUiTimer? _timer;
    private int _quietTicks;
    private volatile bool _probing;
    private volatile bool _woken;   // set by Wake on any thread; the next tick counts as active
    private int _wakePosted;

    public SharedMeterTick() { }

    /// <summary>A tick on <paramref name="ui"/>'s timers (tests pass a fake).</summary>
    internal SharedMeterTick(IUiThread ui) => _givenUi = ui;

    /// <summary>How many times the tick has fired; a frame that sees it move lands in the same frame as the meters' repaint.</summary>
    public int TickCount { get; private set; }

    /// <summary>How many ticks are subscribed now (hard and auto).</summary>
    public int ListenerCount => _listeners.Count + _auto.Count;

    /// <summary>True while the tick runs at the probe interval (nothing sounds).</summary>
    public bool Probing => _probing;

    /// <summary>True while the timer runs.</summary>
    public bool Running => _timer?.IsEnabled == true;

    /// <summary>Calls <paramref name="tick"/> about every 33 ms until <see cref="Unsubscribe"/> (a hard listener: the tick never sleeps while it listens).</summary>
    public void Subscribe(Action tick)
    {
        if (_listeners.Add(tick)) GoFast();
    }

    /// <summary>Stops calling a subscribed tick; the timer stops with the last listener.</summary>
    public void Unsubscribe(Action tick)
    {
        if (_listeners.Remove(tick)) Update();
    }

    /// <summary>Calls <paramref name="tick"/> on every tick until <see cref="UnsubscribeAuto"/>; it returns true while it still shows something (a level, a falling bar, a hold line).</summary>
    public void SubscribeAuto(Func<bool> tick)
    {
        if (_auto.Add(tick)) GoFast();
    }

    /// <summary>Stops calling an auto tick; the timer stops with the last listener.</summary>
    public void UnsubscribeAuto(Func<bool> tick)
    {
        if (_auto.Remove(tick)) Update();
    }

    /// <summary>Any thread, no waiting: sound may start; the tick returns to 33 ms at once (one UI post per sleep, never per call).</summary>
    public void Wake()
    {
        _woken = true;
        Interlocked.MemoryBarrier();   // pairs with the one in Tick: either this sees the probe or the tick sees the flag
        if (!_probing ||Interlocked.Exchange(ref _wakePosted, 1) == 1) return;
        if (_ui is { } ui) ui.Post(WakeNow, UiPriority.Render);
    }

    /// <summary>A window was minimised or restored; while every registered window is minimised and no hard listener runs, the timer stops.</summary>
    public void SetSuspended(object window, bool minimised)
    {
        _minimised[window] = minimised;
        if (minimised) Update(); else GoFast();
    }

    /// <summary>A window closed: it no longer counts.</summary>
    public void ForgetWindow(object window)
    {
        if (_minimised.Remove(window)) Update();
    }

    /// <summary>Drops every listener and stops the timer.</summary>
    public void Dispose()
    {
        _listeners.Clear();
        _auto.Clear();
        Stop();
    }

    private bool AllMinimised()
    {
        if (_minimised.Count == 0) return false;
        foreach (var minimised in _minimised.Values) if (!minimised) return false;
        return true;
    }

    private bool ShouldRun => _listeners.Count > 0 || (_auto.Count > 0 && !AllMinimised());

    private void Update()
    {
        if (!ShouldRun) Stop();
        else if (_timer is not { IsEnabled: true }) GoFast();
    }

    private void Stop()
    {
        _timer?.Stop();
        _probing = false;   // a Wake while stopped posts nothing; the next start is at 33 ms
    }

    private void GoFast()
    {
        if (!ShouldRun) { Stop(); return; }
        _timer ??= Create();
        _quietTicks = 0;
        if (_probing) { _probing = false; _timer.Interval = TimeSpan.FromMilliseconds(UiTiming.SharedMeterTickMs); }
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void WakeNow()
    {
        Volatile.Write(ref _wakePosted, 0);
        if (_probing && _timer is { IsEnabled: true }) GoFast();
    }

    private Action[] _snapshot = Array.Empty<Action>();   // reused every tick: a listener may unsubscribe while the others run, so they are copied first, without allocating
    private Func<bool>[] _autoSnapshot = Array.Empty<Func<bool>>();
    private bool _ticking;

    private void Tick()
    {
        if (_ticking) return;   // a listener that runs a nested message loop (a modal window) must not start a second pass over the shared copy
        _ticking = true;
        TickCount++;
        var active = _woken;
        _woken = false;
        var count = _listeners.Count;
        var autoCount = _auto.Count;
        try
        {
            if (_snapshot.Length < count) _snapshot = new Action[count];
            if (_autoSnapshot.Length < autoCount) _autoSnapshot = new Func<bool>[autoCount];
            _listeners.CopyTo(_snapshot);
            _auto.CopyTo(_autoSnapshot);
            for (var index = 0; index < count; index++) _snapshot[index]();
            for (var index = 0; index < autoCount; index++) active |= _autoSnapshot[index]();
        }
        finally
        {
            Array.Clear(_snapshot, 0, count);   // also when a listener throws: no stale listener stays reachable
            Array.Clear(_autoSnapshot, 0, autoCount);
            _ticking = false;
        }
        if (active || _listeners.Count > 0) { if (_probing) GoFast(); else _quietTicks = 0; }
        else if (!_probing && ++_quietTicks >= QuietTicksToSleep && _timer is { } timer)
        {
            _probing = true;
            timer.Interval = TimeSpan.FromMilliseconds(UiTiming.MeterProbeIntervalMs);
            Interlocked.MemoryBarrier();
            if (_woken) GoFast();
        }
    }

    private IUiTimer Create()
    {
        _ui ??= _givenUi ?? AvaloniaUiThread.ForApplication();
        var timer = _ui.CreateTimer(TimeSpan.FromMilliseconds(UiTiming.SharedMeterTickMs), UiPriority.Render);
        timer.Tick += (_, _) => Tick();
        return timer;
    }
}
