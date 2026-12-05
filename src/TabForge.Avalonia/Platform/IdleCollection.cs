using System;
using TabForge.Platform;

namespace TabForge.Avalonia.Platform;

// Owns: the one full, blocking, compacting collection that hands an open's garbage and the unused gen0 space back to the system once the app is
//     still: 3 s after a song opened or playback stopped, each new trigger restarting the wait, and skipped when the busy probe says anything plays,
//     starts, records or exports then. A deliberate 20-50 ms pause on the UI thread, only while nothing sounds.
// Does not own: the triggers (MainWindowFile.OpenPath, MainWindow on AvaloniaPlaybackSessions.LastStopped), what counts as busy (the caller's probe).
// Tests: TabForge.Avalonia.Tests.IdleCollectionTests.
// Threads: UI thread only.
internal sealed class IdleCollection
{
    private static readonly Lazy<IdleCollection> Shared = new(() => new IdleCollection(new AvaloniaUiTimer(TimeSpan.FromSeconds(3)),
        () => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true)));

    private readonly IUiTimer _timer;
    private readonly Action _collect;
    private Func<bool> _busy = static () => true;

    internal IdleCollection(IUiTimer timer, Action collect)
    {
        _timer = timer;
        _collect = collect;
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (!_busy()) _collect();
        };
    }

    /// <summary>(Re)starts the app's 3 s wait; at its end the collection runs unless <paramref name="busy"/> returns true.</summary>
    public static void After(Func<bool> busy) => Shared.Value.Restart(busy);

    internal void Restart(Func<bool> busy)
    {
        _busy = busy;
        _timer.Stop();
        _timer.Start();
    }
}
