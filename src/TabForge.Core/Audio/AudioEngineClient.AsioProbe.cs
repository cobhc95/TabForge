using System.Diagnostics;
using TabForge.Audio.Contracts;

namespace TabForge.Audio;

// Owns: asking the engine about an ASIO driver without blocking the UI: what it offers (rates, preferred buffer, channel names) and showing its control panel.
// Does not own: the remembered answers and waiting questions (AudioEngineClientAsioProbe), opening the driver (only the engine process ever does) or the settings rows that show the answer.
// Tests: AsioProbeTests.

/// <summary>What an ASIO driver offers: the rates it accepts, the buffer size it prefers (0: unknown) and its input and output channel names (none: unknown).</summary>
public sealed record AsioCapabilities(IReadOnlyList<int> Rates, int PreferredBuffer, IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs);

public sealed partial class AudioEngineClient
{
    private readonly AudioEngineClientAsioProbe _asio;   // the answers and the waiting questions, under _gate (made in the constructor)

    /// <summary>How long an unanswered question about an ASIO driver (no engine, or no reply in time) is left alone before it is asked again; until then the driver counts as given up, so the settings do not ask in a loop.</summary>
    internal TimeSpan AsioRetryCooldown { get => _asio.RetryCooldown; set => _asio.RetryCooldown = value; }
    private const int PanelTimeoutMs = (int)EngineWatchdog.PanelCapSec * 1000;   // the panel is modal in the engine: it answers when the user closes it; the liveness check waits for it up to the same cap

    /// <summary>True while an ASIO control panel is open in the engine: its modal call blocks the engine's main thread, which then cannot answer pings.</summary>
    internal bool PanelPending => PanelHeldAt(Stopwatch.GetTimestamp());

    /// <summary>Whether a panel still holds the engine at <paramref name="nowTicks"/> (a Stopwatch timestamp): one asked for longer than <see cref="EngineWatchdog.PanelCapSec"/> ago no longer does.</summary>
    internal bool PanelHeldAt(long nowTicks) => _asio.PanelHeldAt(nowTicks);

    /// <summary>The driver the running engine has open as its ASIO output (empty: the first installed); null when the engine is not running or outputs through another driver.</summary>
    public string? RunningAsioDevice => IsRunning && _config is { } config && config.Driver == TabForge.Services.Settings.AudioDrivers.Asio ? config.Device : null;

    /// <summary>What ASIO driver <paramref name="driver"/> offered when it was last asked; null when not asked yet or unreadable.</summary>
    public AsioCapabilities? KnownAsio(string driver) => _asio.Known(driver);

    /// <summary>Drops the remembered answers that list fewer than two rates (a driver that is running may report only its current rate); multi-rate answers
    /// stay, and so do the channel names. Called when the engine (re)starts or publishes a device, and when the driver or device changes: no other time, so
    /// asking cannot loop.</summary>
    internal void ForgetSingleRateAsio() => _asio.ForgetSingleRate();

    /// <summary>The channel names of ASIO driver <paramref name="driver"/>: the open driver's when the running engine has that device open, else what the last question reported; null when not known.</summary>
    public (IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs)? AsioChannelNamesOf(string driver)
    {
        if (AsioChannels is { } open && string.Equals(open.Device, driver, StringComparison.OrdinalIgnoreCase)) return (open.Inputs, open.Outputs);
        return _asio.NamesOf(driver);
    }

    /// <summary>True when ASIO driver <paramref name="driver"/> was asked and answered unreadable (not installed or unreadable: not asked again this session), or its last question went unanswered less than <see cref="AsioRetryCooldown"/> ago.</summary>
    public bool AsioGivenUp(string driver) => _asio.GivenUp(driver);

    /// <summary>
    /// What ASIO driver <paramref name="driver"/> offers (empty: the first installed), asked of the engine process, which answers from its open driver or opens it briefly
    /// (TabForge itself never opens ASIO: the driver takes one client). Starts the engine for the question when it is not running and ends it again when nothing else wanted it.
    /// Returns at once; the task completes with null when unanswered after <paramref name="timeoutMs"/> (asked again after the cooldown) or unreadable. Answers (and an unreadable one: <see cref="AsioGivenUp"/>) are remembered, and one question per driver is in flight.
    /// </summary>
    public Task<AsioCapabilities?> ProbeAsioAsync(string driver, int timeoutMs = 5000)
    {
        var result = new TaskCompletionSource<AsioCapabilities?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_asio.TryBegin(driver, result.Task, out var settled)) return settled;
        _ = Answer(driver, timeoutMs, result);
        return result.Task;
    }

    private async Task Answer(string driver, int timeoutMs, TaskCompletionSource<AsioCapabilities?> result)
    {
        AsioCapabilities? answer = null;
        var unreadable = false;
        try { (answer, unreadable) = await AskAsio(driver, timeoutMs); }
        finally
        {
            _asio.Finish(driver, answer, unreadable);
            result.TrySetResult(answer);
        }
    }

    private async Task<(AsioCapabilities? Answer, bool Unreadable)> AskAsio(string driver, int timeoutMs)
    {
        var startedHere = !IsRunning;
        if (startedHere && !Start()) return (null, false);
        var asked = new TaskCompletionSource<AsioCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = _asio.Ask(asked);
        Send(EngineCommand.ProbeAsio, new ProbeAsioMessage(id, driver).Write);
        var answered = await Task.WhenAny(asked.Task, Task.Delay(timeoutMs)) == asked.Task;
        _asio.EndAsk(id);
        StopIfStartedFor(startedHere);
        if (!answered) return (null, false);
        var answer = await asked.Task;
        return answer.Rates.Count == 0 && answer.PreferredBuffer <= 0 ? (null, true) : (answer, false);   // an explicit empty answer: unreadable, given up
    }

    /// <summary>
    /// Has the engine show the control panel of ASIO driver <paramref name="driver"/> (empty: the first installed): the engine's own open driver, or the driver opened briefly. Starts the engine
    /// for it when it is not running and ends it again afterwards. The task completes when the panel call returns, with why it could not be shown (empty: it was shown).
    /// </summary>
    public async Task<string> ShowAsioPanelAsync(string driver, int timeoutMs = PanelTimeoutMs)
    {
        var startedHere = !IsRunning;
        if (startedHere && !Start()) return "The audio engine could not be started.";
        var asked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = _asio.AskPanel(asked);
        Send(EngineCommand.ShowAsioPanel, new ProbeAsioMessage(id, driver).Write);
        var error = await Task.WhenAny(asked.Task, Task.Delay(timeoutMs)) == asked.Task ? await asked.Task : "The driver's control panel did not report back in time.";
        _asio.EndPanel(id);
        StopIfStartedFor(startedHere);
        return error;
    }

    private void StopIfStartedFor(bool startedHere)
    {
        if (startedHere && _config is null && _slots.Count == 0) Stop();   // nobody else wanted the engine meanwhile
    }

    /// <summary>Reader thread: one <see cref="EngineEvent.AsioProbed"/> frame; an answer nobody waits for any more is dropped.</summary>
    internal void OnAsioProbed(BinaryReader r)
    {
        var message = AsioProbedMessage.Read(r);
        var asked = _asio.Asked(message.RequestId);
        var named = _engineProtocol is 0 or EngineNames.ProtocolVersion;   // an engine of another version: its names are not trusted
        asked?.TrySetResult(new AsioCapabilities(message.Rates, message.PreferredBuffer, named ? message.Inputs : Array.Empty<string>(), named ? message.Outputs : Array.Empty<string>()));
    }

    /// <summary>Reader thread: one <see cref="EngineEvent.AsioPanelShown"/> frame.</summary>
    internal void OnAsioPanelShown(BinaryReader r)
    {
        var message = AsioPanelShownMessage.Read(r);
        _asio.TakePanel(message.RequestId)?.TrySetResult(message.Error);
    }
}
