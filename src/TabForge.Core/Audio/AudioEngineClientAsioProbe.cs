using System.Diagnostics;
using TabForge.Audio.Contracts;

namespace TabForge.Audio;

// Owns: what AudioEngineClient remembers about its ASIO questions: the answers per driver, the drivers given up or cooling down, and the
//   questions and control panels still waiting for the engine's reply. Every member locks the client's own gate, handed in at construction.
// Does not own: asking (starting the engine, sending, timing out: AudioEngineClient.AsioProbe.cs) or decoding the replies.
// Tests: AsioProbeTests.
internal sealed class AudioEngineClientAsioProbe
{
    private readonly object _gate;
    // Key: driver name as asked. Ceiling: the installed ASIO drivers. Thread: all guarded by _gate.
    private readonly Dictionary<string, AsioCapabilities> _known = new(StringComparer.OrdinalIgnoreCase);
    // Kept when the rates are asked again: the names do not change with a restart.
    private readonly Dictionary<string, (IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs)> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _givenUp = new(StringComparer.OrdinalIgnoreCase);   // asked, never usefully answered: not asked again this session
    // Asked, not answered in time (or no engine): Stopwatch time before which it is not asked again.
    private readonly Dictionary<string, long> _retryAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<AsioCapabilities?>> _asking = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, TaskCompletionSource<AsioCapabilities>> _asked = new();
    // OpenedTicks: Stopwatch time the panel was asked for (its cap runs from there).
    private readonly Dictionary<int, (TaskCompletionSource<string> Asked, long OpenedTicks)> _panelAsked = new();
    private int _nextRequest;

    internal AudioEngineClientAsioProbe(object gate) => _gate = gate;

    /// <summary>How long an unanswered question about an ASIO driver (no engine, or no reply in time) is left alone before it is asked again;
    /// until then the driver counts as given up, so the settings do not ask in a loop.</summary>
    internal TimeSpan RetryCooldown { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether a panel still holds the engine at <paramref name="nowTicks"/> (a Stopwatch timestamp): one asked for longer than
    /// <see cref="EngineWatchdog.PanelCapSec"/> ago no longer does.</summary>
    internal bool PanelHeldAt(long nowTicks)
    {
        lock (_gate)
        {
            foreach (var panel in _panelAsked.Values)
                if (EngineWatchdog.PanelHolds(panel.OpenedTicks, nowTicks)) return true;
            return false;
        }
    }

    internal AsioCapabilities? Known(string driver)
    {
        lock (_gate) return _known.GetValueOrDefault(driver);
    }

    /// <summary>Drops the remembered answers that list fewer than two rates and every cooldown; the channel names stay.</summary>
    internal void ForgetSingleRate()
    {
        lock (_gate)
        {
            foreach (var driver in _known.Where(k => k.Value.Rates.Count < 2).Select(k => k.Key).ToList()) _known.Remove(driver);
            _retryAt.Clear();
        }
    }

    /// <summary>The channel names the last question about <paramref name="driver"/> reported; null when not known.</summary>
    internal (IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs)? NamesOf(string driver)
    {
        lock (_gate) return _names.TryGetValue(driver, out var names) ? names : null;
    }

    internal bool GivenUp(string driver)
    {
        lock (_gate) return _givenUp.Contains(driver) || _retryAt.TryGetValue(driver, out var until) && Stopwatch.GetTimestamp() < until;
    }

    /// <summary>False when <paramref name="driver"/> needs no new question: <paramref name="settled"/> is then its remembered answer, null for
    /// one given up, or the question already in flight. True: <paramref name="mine"/> is now the one in flight and the caller asks.</summary>
    internal bool TryBegin(string driver, Task<AsioCapabilities?> mine, out Task<AsioCapabilities?> settled)
    {
        lock (_gate)
        {
            settled = mine;
            if (_known.TryGetValue(driver, out var known)) { settled = Task.FromResult<AsioCapabilities?>(known); return false; }
            if (_givenUp.Contains(driver) || _retryAt.TryGetValue(driver, out var until) && Stopwatch.GetTimestamp() < until)
            {
                settled = Task.FromResult<AsioCapabilities?>(null);
                return false;
            }
            if (_asking.TryGetValue(driver, out var asking)) { settled = asking; return false; }
            _asking[driver] = mine;
            return true;
        }
    }

    /// <summary>Ends the question in flight for <paramref name="driver"/> and remembers how it went.</summary>
    internal void Finish(string driver, AsioCapabilities? answer, bool unreadable)
    {
        lock (_gate)
        {
            _asking.Remove(driver);
            if (answer is not null)
            {
                _known[driver] = answer;
                _retryAt.Remove(driver);
                if (answer.Inputs.Count + answer.Outputs.Count > 0) _names[driver] = (answer.Inputs, answer.Outputs);
            }
            else if (unreadable) _givenUp.Add(driver);
            // No answer in time or no engine: asked again after the cooldown.
            else _retryAt[driver] = Stopwatch.GetTimestamp() + (long)(RetryCooldown.TotalSeconds * Stopwatch.Frequency);
        }
    }

    /// <summary>Registers a question waiting for its reply; returns its request id.</summary>
    internal int Ask(TaskCompletionSource<AsioCapabilities> asked)
    {
        var id = Interlocked.Increment(ref _nextRequest);
        lock (_gate) _asked[id] = asked;
        return id;
    }

    internal void EndAsk(int id)
    {
        lock (_gate) _asked.Remove(id);
    }

    /// <summary>The question waiting under <paramref name="id"/>; null when nobody waits for it any more.</summary>
    internal TaskCompletionSource<AsioCapabilities>? Asked(int id)
    {
        lock (_gate) return _asked.GetValueOrDefault(id);
    }

    /// <summary>Registers a control panel waiting for its reply (its cap runs from now); returns its request id.</summary>
    internal int AskPanel(TaskCompletionSource<string> asked)
    {
        var id = Interlocked.Increment(ref _nextRequest);
        lock (_gate) _panelAsked[id] = (asked, Stopwatch.GetTimestamp());
        return id;
    }

    internal void EndPanel(int id)
    {
        lock (_gate) _panelAsked.Remove(id);
    }

    /// <summary>Takes the panel waiting under <paramref name="id"/> out; null when none waits.</summary>
    internal TaskCompletionSource<string>? TakePanel(int id)
    {
        lock (_gate) return _panelAsked.Remove(id, out var panel) ? panel.Asked : null;
    }

    /// <summary>The caller holds the gate (the engine's teardown): every waiting panel ends with <paramref name="error"/>.</summary>
    internal void FailPanelsLocked(string error)
    {
        foreach (var panel in _panelAsked.Values) panel.Asked.TrySetResult(error);
        _panelAsked.Clear();
    }
}
