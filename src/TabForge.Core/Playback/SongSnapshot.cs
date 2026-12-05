using TabForge.Documents;
using TabForge.Models;

namespace TabForge.Playback;

// Owns: the immutable thread-safe song copy for background compile and clock mapping (undo-state backed, decoded on demand, released when unused).
// Does not own: the live song (ProjectState) or the encoder (ProjectStateEncoder).
// Tests: SongSnapshotCostTests, ExportFromCopyTests, PlaybackSongCopyReleaseTests.

/// <summary>
/// An immutable copy of a song, taken on the thread that owns the song (the thread that edits it) and readable from any thread.
/// Work that runs elsewhere (compiling a timeline in the background, mapping song time for the audio clock) reads the copy instead of
/// the live song, so an edit made meanwhile can never show up half-applied. The copy is the undo state of the song
/// (<see cref="ProjectState"/>): it holds everything that sounds, and it is decoded on demand: after the compile only <see cref="Facts"/> are kept for long.
/// </summary>
internal sealed class SongSnapshot : IScoreQuery
{
    private readonly RuntimeState _runtime;
    private readonly object _decodeGate = new();
    // The decoded copy; dropped when unused for a while (ReleaseCopyIfUnused) or on Stop, and decoded again from State on demand.
    private SongProject? _copy;
    private CopyFacts? _facts;
    private long _lastUseTicks;
    private int _decodes;   // written under _decodeGate

    private SongSnapshot(ProjectState state, RuntimeState runtime, int revision, int contentRevision)
    {
        State = state;
        _runtime = runtime;
        Revision = revision;
        ContentRevision = contentRevision;
    }

    /// <summary>The few facts of the copy that playback reads after the compile, kept when the copy itself is released (filled at the first decode).</summary>
    internal sealed record CopyFacts(Guid[] TrackIds, int BarCount, int Tempo, int TimeSigNum, int TimeSigDenom, TrackFacts[] Tracks);

    /// <summary>The per-track sound facts <see cref="PlaybackEditDiff"/> compares.</summary>
    internal sealed record TrackFacts(Guid Id, int Capo, int Transpose, int[] StringTunings, PartialCapo[]? PartialCapos);

    /// <summary>The undo state the copy decodes from (its bar chunks are what <see cref="PlaybackEditDiff"/> compares).</summary>
    internal ProjectState State { get; }

    /// <summary>The song's <see cref="SongProject.TimelineRevision"/> when the copy was taken.</summary>
    public int Revision { get; }

    /// <summary>The song's <see cref="SongProject.ContentRevision"/> when the copy was taken: any later edit makes the live song differ from the copy.</summary>
    public int ContentRevision { get; }

    /// <summary>The copy. Never edit it. Playback code outside the snapshot and the compiler reads it through <see cref="IScoreQuery"/>, not directly.</summary>
    /// <remarks>Decoded again after a release; the decode equals the first one, since both restore the same <see cref="State"/>.</remarks>
    internal SongProject Song
    {
        get
        {
            if (Volatile.Read(ref _copy) is not { } copy) return Decode();
            Volatile.Write(ref _lastUseTicks, Environment.TickCount64);
            return copy;
        }
    }

    /// <summary>The copy's facts; decodes only when the copy was never decoded (the compile always decodes it first).</summary>
    internal CopyFacts Facts
    {
        get
        {
            if (Volatile.Read(ref _facts) is { } facts) return facts;
            Decode();
            return Volatile.Read(ref _facts)!;
        }
    }

    /// <summary>Test view: true while the decoded copy is held.</summary>
    internal bool HoldsCopy => Volatile.Read(ref _copy) is not null;

    /// <summary>Test view: how many times the copy was decoded.</summary>
    internal int Decodes => Volatile.Read(ref _decodes);

    private SongProject Decode()
    {
        lock (_decodeGate)   // two threads asking at once get one decode
        {
            if (Volatile.Read(ref _copy) is { } copy) return copy;
            // A decoder of its own keeps the owner's encoder (and its baseline) untouched.
            copy = _runtime.ApplyTo(new ProjectStateEncoder().Restore(State, null, validate: false));
            if (Volatile.Read(ref _facts) is null) Volatile.Write(ref _facts, FactsOf(copy));
            Volatile.Write(ref _decodes, _decodes + 1);
            Volatile.Write(ref _lastUseTicks, Environment.TickCount64);
            Volatile.Write(ref _copy, copy);
            return copy;
        }
    }

    private static CopyFacts FactsOf(SongProject copy) => new(
        copy.Tracks.Select(track => track.Id).ToArray(), PlaybackOrder.CountBars(copy), copy.Tempo, copy.TimeSignatureNumerator, copy.TimeSignatureDenominator,
        copy.Tracks.Select(track => new TrackFacts(track.Id, track.Capo, track.Transpose, track.StringTunings.ToArray(),
            track.PartialCapos?.Select(partial => partial.Clone()).ToArray())).ToArray());

    /// <summary>Drops the decoded copy (the facts stay); the next <see cref="Song"/> decodes it again.</summary>
    internal void ReleaseCopy() => Volatile.Write(ref _copy, null);

    /// <summary>Scheduler thread: drops the copy when unused for <paramref name="afterTicks"/> ms. One timestamp compare and one volatile write: no lock, no allocation.</summary>
    internal void ReleaseCopyIfUnused(long nowTicks, long afterTicks)
    {
        if (Volatile.Read(ref _copy) is null || nowTicks - Volatile.Read(ref _lastUseTicks) < afterTicks) return;
        Volatile.Write(ref _copy, null);
    }

    public Guid[] TrackIds => Facts.TrackIds;

    public bool[] AudibleMask(bool liveSolo = false) => PlaybackEngine.AudibleMask(Song, liveSolo);

    public ScoreTimeline Compile(PlaybackOptions options, out int loopCompileStart, CancellationToken cancel = default)
    {
        var song = Song;
        return MidiTimelineBuilder.Build(song, PlaybackSeekRebuild.CompilerOptionsFor(song, options, out loopCompileStart), cancel);
    }

    public double LoopEntryMs(ScoreTimeline timeline, PlaybackOptions options, int loopCompileStart, double fallbackMs) =>
        PlaybackSeekRebuild.LoopEntryMs(Song, timeline, options, loopCompileStart, fallbackMs);

    public (double startMs, double endMs, bool available) LoopBounds(ScoreTimeline timeline, PlaybackOptions options) => PlaybackOrder.LoopBounds(timeline, Facts.BarCount, options);

    public ArrangementRefreshCompiler.Plan CompileFuture(ScoreTimeline current, PlaybackOptions options, int[] baseToCurrentBar, ScoreBar activeBar, int? continueAtBar) =>
        ArrangementRefreshCompiler.CompileFuture(current, Song, options, baseToCurrentBar, activeBar, continueAtBar);

    public ScoreTimeline CompileLoop(int[] baseToCurrentBar, ArrangementRefreshCompiler.Plan plan) => ArrangementRefreshCompiler.CompileLoop(Song, baseToCurrentBar, plan);

    /// <summary>Copies <paramref name="live"/> now (owner thread). A long-lived <paramref name="encoder"/> shares unchanged bars between successive snapshots.</summary>
    public static SongSnapshot Take(SongProject live, ProjectStateEncoder? encoder = null)
    {
        var revision = live.TimelineRevision;
        var contentRevision = live.ContentRevision;
        return new SongSnapshot((encoder ?? new ProjectStateEncoder()).Encode(live), RuntimeState.Read(live), revision, contentRevision);
    }

    /// <summary>
    /// The runtime-only state the compile reads (never saved, so not in the undo state): the app-wide mixer rules, each track's manual GM-off and each
    /// plug-in's bypassed-by-container and engine-unavailable flags. Read once on the owner thread at <see cref="Take"/>, matched to the copy by track and plug-in id.
    /// </summary>
    private sealed record RuntimeState(MixerAppRules? App, Dictionary<Guid, TrackRuntime> Tracks)
    {
        public static RuntimeState Read(SongProject live) => new(live.Mixer.App, live.Tracks.DistinctBy(track => track.Id).ToDictionary(track => track.Id, track => new TrackRuntime(
            track.MidiSoundManualOff, track.Rig.Plugins.DistinctBy(plugin => plugin.Id).ToDictionary(plugin => plugin.Id, plugin => (plugin.GroupBypassed, plugin.Unavailable)))));

        public SongProject ApplyTo(SongProject copy)
        {
            copy.Mixer.App = App;
            foreach (var track in copy.Tracks)
            {
                if (!Tracks.TryGetValue(track.Id, out var runtime)) continue;
                track.MidiSoundManualOff = runtime.ManualOff;
                foreach (var plugin in track.Rig.Plugins)
                    if (runtime.Plugins.TryGetValue(plugin.Id, out var flags)) (plugin.GroupBypassed, plugin.Unavailable) = flags;
            }
            return copy;
        }
    }

    private sealed record TrackRuntime(bool ManualOff, Dictionary<string, (bool GroupBypassed, bool Unavailable)> Plugins);
}
