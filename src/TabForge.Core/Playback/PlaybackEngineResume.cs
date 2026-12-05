namespace TabForge.Playback;

// Owns: the resume point of PlaybackEngine's restart in place: the position captured in the old timeline, its mapping onto the new one and
//   the stream time through which the previous run already sent. Plain fields, as before: written on the owner thread while no scheduler
//   runs, and by the scheduler under the engine's gate (ClearSkip).
// Does not own: the restart itself, the run's start position or the scheduler's sent-through time (PlaybackEngine.Resume.cs).
// Tests: no dedicated test class.
internal sealed class PlaybackEngineResume
{
    private readonly record struct ResumePoint(ScoreTimeline Timeline, int BarIndex, double Ms, double SentThroughMs);

    private ResumePoint? _point;
    private bool _mapped;
    private double _skipThroughMs = double.NaN;

    /// <summary>Events at or before this stream time were already sent by the previous run (NaN: none).</summary>
    internal double SkipThroughMs => _skipThroughMs;

    internal void ClearSkip() => _skipThroughMs = double.NaN;

    /// <summary>Captures the position <paramref name="ms"/> in bar <paramref name="barIndex"/> of <paramref name="timeline"/> for the restart that follows.</summary>
    internal void Capture(ScoreTimeline timeline, int barIndex, double ms, double sentThroughMs)
    {
        _point = new ResumePoint(timeline, barIndex, ms, sentThroughMs);
        _mapped = false;
    }

    /// <summary>Drops the captured point; true when the restart mapped it onto its new timeline.</summary>
    internal bool Release()
    {
        _point = null;
        return _mapped;
    }

    /// <summary>Maps the captured point onto <paramref name="timeline"/>: true with the run's start position when a point was captured and its
    /// bar is still there. <paramref name="sentThroughMs"/>: what the previous run had sent when it stopped.</summary>
    internal bool TryMap(ScoreTimeline timeline, double sentThroughMs, out double startMs)
    {
        startMs = 0;
        _skipThroughMs = double.NaN;
        if (_point is not { } r) return false;
        var i = r.BarIndex;
        if (timeline.Bars.Count != r.Timeline.Bars.Count || timeline.Bars[i].Bar != r.Timeline.Bars[i].Bar) return false;
        var o = r.Timeline.Bars[i];
        var n = timeline.Bars[i];
        var oldLength = Math.Max(1e-6, o.EndMs - o.StartMs);
        var scale = (n.EndMs - n.StartMs) / oldLength;
        startMs = n.StartMs + (r.Ms - o.StartMs) * scale;
        // The previous run is stopped by now; anything it sent after the capture counts too.
        var sent = Math.Max(r.SentThroughMs, sentThroughMs);
        _skipThroughMs = startMs + (sent - r.Ms) * scale;
        _mapped = true;
        return true;
    }
}
