namespace TabForge.Audio;

// Owns: the plug-in info requests of AudioEngineClient still waiting for the engine's replies, by request id, under the client's own gate.
// Does not own: asking and reading the answers (AudioEngineClient.PluginInfo.cs) or a request's own replies (guarded by the request).
// Tests: no dedicated test class.
internal sealed class AudioEngineClientPluginInfo
{
    private readonly object _gate;
    private int _nextRequest;   // its own counter: an info reply is only matched in _requests, never against a state request id
    private readonly Dictionary<int, AudioEngineClient.InfoRequest> _requests = new();   // guarded by _gate

    internal AudioEngineClientPluginInfo(object gate) => _gate = gate;

    /// <summary>Registers <paramref name="request"/> under the id <paramref name="id"/> taken from <see cref="NextId"/>.</summary>
    internal void Add(int id, AudioEngineClient.InfoRequest request)
    {
        lock (_gate) _requests[id] = request;
    }

    internal int NextId() => Interlocked.Increment(ref _nextRequest);

    internal void End(int id)
    {
        lock (_gate) _requests.Remove(id);
    }

    /// <summary>The request waiting under <paramref name="id"/> for <paramref name="slot"/>; null for a late or unknown answer.</summary>
    internal AudioEngineClient.InfoRequest? Find(int id, int slot)
    {
        lock (_gate) return _requests.TryGetValue(id, out var request) && request.Slot == slot ? request : null;
    }

    /// <summary>The caller holds the gate (the engine's teardown): every waiting request ends unanswered.</summary>
    internal void FailAllLocked()
    {
        foreach (var request in _requests.Values) request.Done.TrySetResult(false);
        _requests.Clear();
    }
}
