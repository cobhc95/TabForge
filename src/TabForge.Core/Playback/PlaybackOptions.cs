using TabForge.Playback.Articulations;

namespace TabForge.Playback;

// Owns: the per-play how-to-play inputs (start bar/cell, speed, loop, metronome, mute/solo honour).
// Does not own: settings-driven defaults (PlaybackPreferences) or the compiler that reads them (MidiTimelineBuilder).
// Tests: AvaloniaPlaybackOptionsTests.

/// <summary>Transport state of the playback engine.</summary>
public enum PlaybackState { Stopped, Playing, Paused }

/// <summary>
/// Everything the playback compiler needs to know about *how* to play.
/// Positions are bar/cell (editor grid) or a share of a bar, never milliseconds, so a seek is deterministic.
/// </summary>
public sealed class PlaybackOptions
{
    public int StartBar { get; set; }
    /// <summary>The grid cell to start on. Setting it clears <see cref="StartBarFraction"/>, so a restart by cell never keeps an older exact point.</summary>
    public int StartCell { get => _startCell; set { _startCell = value; StartBarFraction = null; } }
    private int _startCell;
    /// <summary>The exact start inside <see cref="StartBar"/>, 0 to 1 of the bar as played (a playhead placed with snapping off); null starts on <see cref="StartCell"/>.</summary>
    public double? StartBarFraction { get; set; }
    /// <summary>
    /// Which performance of <see cref="StartBar"/> to start on (1-based, the pass over a repeat), or null for today's
    /// first performance at or after <see cref="StartBar"/>. A value above 1 compiles a fresh schedule (never reuses one).
    /// </summary>
    public int? StartOccurrence { get; set; }
    public double Speed { get; set; } = 1.0;
    public bool Loop { get; set; }
    public int LoopStartBar { get; set; }
    public int LoopEndBar { get; set; }
    /// <summary>Grid cell inside the first loop bar; -1 is treated as the bar start.</summary>
    public int LoopStartCell { get; set; }
    /// <summary>Inclusive grid cell inside the last loop bar; -1 means the bar end.</summary>
    public int LoopEndCell { get; set; } = -1;
    public bool Metronome { get; set; }
    public bool CountIn { get; set; }
    /// <summary>
    /// Honour the mixer's mute/solo state. Playback does; a file export must not, or exporting a song
    /// while one track happens to be muted would silently write a file with that track missing.
    /// </summary>
    public bool RespectMuteSolo { get; set; } = true;
    /// <summary>How many bars of count-in to play before the score starts.</summary>
    public int CountInBars { get; set; } = 1;
    public bool RepeatExpansion { get; set; } = true;
    /// <summary>Leave out MIDI clips (used for the song-time map the clips are placed with).</summary>
    public bool SkipClips { get; set; }
    /// <summary>The articulation choices of a MIDI export; null for playback, which applies the track's own map only.</summary>
    public ArticulationExportOptions? ArticulationExport { get; set; }
    /// <summary>General MIDI note used for the metronome's accented first beat.</summary>
    public int MetronomeAccentNote { get; set; } = 34;
    /// <summary>General MIDI note used for the other metronome beats.</summary>
    public int MetronomeClickNote { get; set; } = 33;
    /// <summary>Master metronome level in percent.</summary>
    public int MetronomeVolume { get; set; } = 70;
    /// <summary>First-beat level in percent before master metronome volume.</summary>
    public int MetronomeAccentVolume { get; set; } = 100;
    /// <summary>Regular-beat level in percent before master metronome volume.</summary>
    public int MetronomeClickVolume { get; set; } = 76;
    /// <summary>Metronome events per beat: 1 quarter, 2 eighths, 3 triplets, 4 sixteenths.</summary>
    public int MetronomeSubdivision { get; set; } = 1;
    /// <summary>Playback-only timelines can precompile all subdivision choices for seamless live changes.</summary>
    public bool LiveMetronomeEvents { get; set; }
    /// <summary>Longest a let-ring note may ring on, in milliseconds.</summary>
    public double LetRingCapMs { get; set; } = 2000;
    /// <summary>
    /// The MIDI output devices to resolve track devices against (see <see cref="MidiOutputRouting"/>): the saved
    /// device name wins, the saved index is the fallback. Null (previews, exports, tools): the saved index is used,
    /// exactly as before. Read at compile time; left out of <see cref="CompilesSameAs"/> (a fresh start always recompiles).
    /// </summary>
    public IReadOnlyList<MidiOutputDeviceInfo>? OutputDevices { get; set; }

    public const double DefaultNormalVibrato = 0.38, DefaultWideVibrato = 0.94, DefaultVibratoHz = 5.5;
    /// <summary>Vibrato depth (semitones each way) of a note with no own depth: normal vibrato.</summary>
    public double NormalVibratoDepth { get; set; } = DefaultNormalVibrato;
    /// <summary>Vibrato depth of a wide-vibrato note with no own depth.</summary>
    public double WideVibratoDepth { get; set; } = DefaultWideVibrato;
    /// <summary>Vibrato speed in Hz of a note with no own speed.</summary>
    public double VibratoSpeedHz { get; set; } = DefaultVibratoHz;

    public PlaybackOptions Clone() => (PlaybackOptions)MemberwiseClone();

    /// <summary>
    /// True when both would compile the same timeline from the same start. Used to skip restarts for
    /// "changes" that change nothing (e.g. re-applying settings while playing), which would otherwise
    /// cause an audible hiccup.
    /// The click voice (metronome on/off, volumes, notes, subdivision) and mute/solo honour are applied live
    /// at dispatch (the scheduler reads them from the engine, and every subdivision tick is precompiled for
    /// playback), so they never need a restart: restarting would also cut a count-in that is playing. Only
    /// structural fields (loop, count-in presence and length, repeats, the start occurrence, clips, let-ring cap, speed) recompile.
    /// </summary>
    public bool CompilesSameAs(PlaybackOptions other) =>
        Speed.Equals(other.Speed) && Loop == other.Loop && LoopStartBar == other.LoopStartBar &&
        StartOccurrence == other.StartOccurrence &&
        LoopEndBar == other.LoopEndBar && LoopStartCell == other.LoopStartCell && LoopEndCell == other.LoopEndCell &&
        CountIn == other.CountIn && CountInBars == other.CountInBars &&
        RepeatExpansion == other.RepeatExpansion && SkipClips == other.SkipClips &&
        LiveMetronomeEvents == other.LiveMetronomeEvents && LetRingCapMs.Equals(other.LetRingCapMs) &&
        NormalVibratoDepth.Equals(other.NormalVibratoDepth) && WideVibratoDepth.Equals(other.WideVibratoDepth) && VibratoSpeedHz.Equals(other.VibratoSpeedHz);
}

/// <summary>A musical playback position reported to the UI (bar/cell come from the timeline bar map).</summary>
public sealed class PlaybackPosition
{
    public int Bar { get; set; }
    public int Cell { get; set; }
    public double BarFraction { get; set; }
    public double ElapsedMs { get; set; }
}
