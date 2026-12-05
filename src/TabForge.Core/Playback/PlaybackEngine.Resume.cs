using TabForge.Models;

namespace TabForge.Playback;

/// <summary>
/// Restart in place: a recompile that keeps the run's start (mixer, routing, plug-in steps) resumes at the exact
/// position in the new timeline and skips every event already sent, so no note is played twice or rewound.
/// Owns: the restart entry point and the first event the new run plays. Does not own: the captured resume point and its mapping
/// onto the new timeline (PlaybackEngineResume), compiling or dispatch.
/// Tests: no dedicated test class.
/// </summary>
public sealed partial class PlaybackEngine
{
    private readonly PlaybackEngineResume _resume = new();
    /// <summary>Latest event time the scheduler has dispatched (the dispatch lead runs ahead of the reported position).</summary>
    private double _sentThroughMs;

    /// <summary>Recompiles from the run's own start and resumes where it is; false when the position cannot be mapped.</summary>
    private bool TryRestartInPlace(SongProject project, PlaybackOptions opts)
    {
        var old = _timeline;
        if (old is null) return false;
        var ms = Volatile.Read(ref _currentStreamMs);
        var bar = BarIndexAt(old, ms);
        if (bar < 0) return false;
        _resume.Capture(old, bar, ms, Math.Max(ms, Volatile.Read(ref _sentThroughMs)));
        RestartKeepingState(project, opts, _paused);
        return _resume.Release();
    }

    /// <summary>Called by Start once the new timeline is compiled: maps the captured point onto it.</summary>
    private void ApplyResume(ScoreTimeline timeline)
    {
        if (_resume.TryMap(timeline, Volatile.Read(ref _sentThroughMs), out var startMs)) _startMs = startMs;
    }

    private static int BarIndexAt(ScoreTimeline timeline, double ms)
    {
        var bars = timeline.Bars;
        for (var i = 0; i < bars.Count; i++)
            if (ms >= bars[i].StartMs && ms < bars[i].EndMs) return i;
        return -1;
    }

    /// <summary>First event index for a run starting at <paramref name="startMs"/>, past anything the previous run sent.</summary>
    private int FirstIndexToPlay(List<ScoreEvent> events, double startMs)
    {
        var index = FirstIndexAtOrAfter(events, startMs);
        var skip = _resume.SkipThroughMs;
        if (double.IsNaN(skip)) return index;
        while (index < events.Count && events[index].TimeMs <= skip + SeekToleranceMs) index++;
        return index;
    }
}
