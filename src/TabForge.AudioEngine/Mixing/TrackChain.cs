using TabForge.Audio.Contracts.Midi;
using TabForge.AudioEngine.Builtin.Dsp;

namespace TabForge.AudioEngine.Mixing;

// Owns: one track's signal path from sound through effects to track level and pan (instrument, wet/dry, CC7/CC10 levels).

/// <summary>
/// One track's signal path: sound (a VST instrument and/or the built-in General MIDI synth) → effects in order
/// (each with wet/dry) → track level and pan. Level and pan come from the track's MIDI volume / pan messages (CC7 /
/// CC10, which already include the mixer groups), applied here so they work with any instrument.
/// All buffers are allocated up front; <see cref="Render"/> does not allocate.
/// </summary>
public sealed partial class TrackChain : IDisposable
{
    /// <summary>One plug-in of the serial chain (instrument or effect), in chain order.</summary>
    public sealed record Effect(IPluginInstance Plugin, float Wet, int Index, string Pins = "Stereo", float Gain = 1, bool IsInstrument = false)
    {
        /// <summary>Target gain (set from the engine thread, read by the audio thread) and the value reached so far.</summary>
        public volatile float Target = Gain;
        public float Current = Gain;
        /// <summary>Bypassed: stays loaded, but the audio thread does not process it (the signal passes through dry).</summary>
        public volatile bool Bypass;
        /// <summary>The MIDI arriving here also continues to the next plug-in.</summary>
        public volatile bool PassMidi = true;
        /// <summary>MIDI input Source = None: the plug-in receives no MIDI events at all (the stream still passes on when <see cref="PassMidi"/> is on).</summary>
        public volatile bool MidiNone;
        /// <summary>Channels this plug-in does not take (bit n = channel n+1); 0: all. Channel messages only, system messages pass.</summary>
        public volatile int MidiBlock;
        /// <summary>The plug-in's own MIDI output events go on to the next plug-in.</summary>
        public volatile bool MidiOutToNext = true;
        /// <summary>Instruments only: the output replaces the chain audio instead of being added to it.</summary>
        public volatile bool Replace;
        /// <summary>This plug-in's MIDI processors (engine thread swaps a whole immutable chain; null: none). They run right before the plug-in.</summary>
        public volatile MidiProcessorChain? Processors;
        /// <summary>Audio thread: the processor chain currently running (note-off pairing across swaps and bypass).</summary>
        public MidiProcessorChain? ProcActive;
        /// <summary>Sidechain source slot (post-fader audio into inputs 3/4); -1 none.</summary>
        public volatile int SideSlot = -1;
        /// <summary>Slot whose chain input receives this plug-in's MIDI output (next block); -1 none.</summary>
        public volatile int ForwardSlot = -1;
        /// <summary>Audio thread: MIDI output captured for forwarding this block.</summary>
        public readonly BlockMidi[] Fwd = new BlockMidi[256];
        public int FwdCount;
        /// <summary>Instruments: automatic pitch match, an implicit transpose right before the plug-in (after its MIDI processors).</summary>
        public readonly PitchMatch.Transposer AutoPitch = new();
        /// <summary><see cref="Pins"/> (the UI label, kept for persistence) mapped once, so the audio thread never compares strings.</summary>
        public readonly PinMode Mode = PinModes.Parse(Pins);
        /// <summary>
        /// Set by the audio thread: the plug-in produced a non-finite sample (NaN / infinity). That block's output was discarded and the
        /// plug-in is skipped from then on (its input passes through, as when bypassed) until it is switched on again or the chain is rebuilt.
        /// </summary>
        public volatile bool Misbehaved;
        /// <summary>Engine main thread: <see cref="Misbehaved"/> was reported to TabForge (once).</summary>
        public bool MisbehaveReported;
        /// <summary>Audio thread (Interlocked): how many blocks the plug-in has processed; read by the editor diagnostics.</summary>
        public long ProcessCalls;
    }

    /// <summary>
    /// Incremented (lock-free) by an audio thread whenever a stage or a chain output turns non-finite; the engine main loop compares it
    /// with the value it last saw and only then looks for what to report (<see cref="CollectMisbehaved"/>).
    /// </summary>
    public static int MisbehaveSignal;

    /// <summary>MIDI messages dropped because a chain's event buffer was full (every chain of the process; the metrics log takes and resets it).</summary>
    public static long MidiDropped;

    private volatile bool _poisoned;
    private bool _poisonReported;

    /// <summary>
    /// Engine main thread: plug-ins of this chain that newly misbehaved (chain index, path), plus index -1 when the chain's own output was
    /// non-finite with every plug-in fine (General MIDI synth, clips or input); each is reported once.
    /// </summary>
    public void CollectMisbehaved(List<(int Index, string Path)> into)
    {
        foreach (var e in _effects)
            if (e.Misbehaved && !e.MisbehaveReported) { e.MisbehaveReported = true; into.Add((e.Index, e.Plugin.Path)); }
        if (_poisoned && !_poisonReported) { _poisonReported = true; into.Add((-1, _midiSynth is not null ? _midiSynth.Path : "track audio")); }
    }

    /// <summary>Audio thread, allocation-free: true when every sample of the stereo block is finite (x - x is 0, or NaN for NaN / ±inf).</summary>
    private static bool Finite(float[][] block, int frames)
    {
        var l = block[0]; var r = block[1];
        var sum = 0f;
        for (var i = 0; i < frames; i++) sum += (l[i] - l[i]) + (r[i] - r[i]);
        return sum == 0f;
    }

    /// <summary>A pitch measurement in progress (engine thread sets / clears; audio thread runs it). Null: none.</summary>
    public volatile PitchProbe? Probe;
    private readonly BlockMidi[] _xpose;

    /// <summary>Scales _b by a linear ramp from <paramref name="from"/> to <paramref name="to"/> across the block.</summary>
    private void ScaleRamp(int frames, float from, float to)
    {
        if (from == 1 && to == 1) return;
        var step = (to - from) / frames;
        for (var c = 0; c < 2; c++)
        {
            var g = from; var b = _b[c];
            for (var i = 0; i < frames; i++) { b[i] *= g; g += step; }
        }
    }

    private readonly int _slot;
    private readonly int _instrumentIndex;
    // MIDI stream flowing down the chain: current stage input and the next stage's input (swapped per stage).
    private BlockMidi[] _cur, _nxt;
    private int _curCount;
    private readonly IPluginInstance? _midiSynth;
    private readonly Effect[] _effects;
    private readonly float[][] _a, _b, _silence;
    /// <summary>Audio thread: queued MIDI for the next render (drops beyond capacity count in <see cref="MidiDropped"/>, surfaced in the engine log).</summary>
    private readonly BlockMidi[] _events = new BlockMidi[2048];
    private int _eventCount;
    private float _volume = 100 / 127f, _pan = 0.5f;
    private volatile bool _panic;
    /// <summary>The track's audio clips (replaced as a whole by the main thread).</summary>
    public volatile Audio.ClipPlayer[] Clips = Array.Empty<Audio.ClipPlayer>();
    /// <summary>The song owner whose position drives <see cref="Clips"/> (0 .. <see cref="SongOwners.Max"/> - 1).</summary>
    public volatile int ClipOwner;
    /// <summary>Input monitoring: -1 off, 0 = input 1, 1 = input 2, 2 = inputs 1+2.</summary>
    public volatile int ArmMode = -1;
    /// <summary>Play the armed input through the chain (off: it is only metered and recorded).</summary>
    public volatile bool Monitor = true;
    /// <summary>Linear gain of the monitored input going into the chain (1 = unity); ramped across each block. The input meter and the tuner see the raw input.</summary>
    public volatile float InputGain = 1f;
    private float _inputGainNow = 1f;
    // Audio (clips, input) is scaled so the default track volume (104, GP step 13) plays it at its own level.
    private const float AudioUnity = (127f / 104f) * (127f / 104f);
    private readonly float[] _inL, _inR;

    /// <summary>Track level and pan from the mixer (0..127 each).</summary>
    public void SetMix(int volume, int pan) { _volume = MidiLimits.Clamp(volume) / 127f; _pan = MidiLimits.Clamp(pan) / 127f; Silent = volume <= 0; }

    /// <summary>
    /// The mixer's mute gate: set by <see cref="SetMix"/> with level 0 (what the client sends for a muted / not-soloed track), cleared by any other level.
    /// A MIDI volume message (CC7) at a seek, loop wrap or restart re-primes <c>_volume</c> but can never lift this, so a muted track stays silent
    /// whatever its source (clips, input, GM synth, plug-in).
    /// </summary>
    public volatile bool Silent;

    /// <summary>Current level and pan (0..127), as CC7 / CC10 in the MIDI stream may have changed them.</summary>
    public (int Volume, int Pan) GetMix() => ((int)MathF.Round(_volume * 127f), (int)MathF.Round(_pan * 127f));

    /// <summary>Offline render: >= 0 selects this render worker's own crash breadcrumb instead of the shared single-slot one.</summary>
    public int CrumbWorker = -1;

    private void Enter(SharedBlock shared, int index, string path)
    {
        if (CrumbWorker >= 0) shared.EnterRender(CrumbWorker, _slot, index, path); else shared.EnterPlugin(_slot, index, path);
    }

    private void Leave(SharedBlock shared)
    {
        if (CrumbWorker >= 0) shared.LeaveRender(CrumbWorker); else shared.LeavePlugin();
    }

    /// <summary>Latency of what is processing now (instrument + effects that are not bypassed), in samples: the offline render's plug-in delay compensation.</summary>
    public int LatencySamples
    {
        get
        {
            var total = 0;
            foreach (var e in _effects) if (!e.Bypass) total += Math.Max(0, Ask(e.Plugin, p => p.LatencySamples));
            return total;
        }
    }

    /// <summary>The longest tail any plug-in of the chain reports, in samples.</summary>
    public int TailSamples
    {
        get
        {
            var tail = 0;
            foreach (var p in Plugins) { try { tail = Math.Max(tail, Ask(p, q => q.TailSamples)); } catch (Exception) { } // swallow: a plug-in that does not report its tail keeps the current value
 }
            return tail;
        }
    }

    /// <summary>
    /// A main-thread query that runs plug-in code holds the same breadcrumb as every other call, so a hang in a latency or
    /// tail query is attributed to that plug-in instead of looking like an unattributed main-thread hang.
    /// </summary>
    private static int Ask(IPluginInstance plugin, Func<IPluginInstance, int> query)
    {
        var shared = EngineHost.Shared;
        var entered = false;
        try
        {
            if (shared is not null) { shared.EnterMain(-1, -1, plugin.Path, PluginCallKind.Other); entered = true; }
            return query(plugin);
        }
        finally { if (entered) shared?.LeaveMain(); }
    }
    private float _peak, _inputPeak, _prePeakL, _prePeakR, _postPeakL, _postPeakR, _rmsL, _rmsR;
    private int _preClips, _postClips;
    private bool _metersSettled = true;

    public int Slot => _slot;
    public IReadOnlyList<IPluginInstance> Plugins { get; }
    /// <summary>Plug-ins by their chain id (see PluginSpec.Id).</summary>
    public Dictionary<string, IPluginInstance> ById { get; } = new();
    /// <summary>Instances handed on to the chain that replaces this one: not disposed with it.</summary>
    public HashSet<IPluginInstance> Kept { get; } = new(ReferenceEqualityComparer.Instance);
    public IPluginInstance? MidiSynth => _midiSynth;

    /// <param name="effects">Every plug-in (instruments and effects) in chain order.</param>
    public TrackChain(int slot, int instrumentIndex, IPluginInstance? midiSynth, IReadOnlyList<Effect> effects, int maxBlock)
    {
        _slot = slot;
        _instrumentIndex = instrumentIndex;
        _midiSynth = midiSynth;
        _effects = effects.ToArray();
        _a = new[] { new float[maxBlock], new float[maxBlock] };
        var hasEffects = _effects.Length > 0;
        _xpose = hasEffects ? new BlockMidi[2048] : Array.Empty<BlockMidi>();
        _b = hasEffects ? new[] { new float[maxBlock], new float[maxBlock] } : Array.Empty<float[]>();
        _silence = hasEffects || midiSynth is not null ? new[] { new float[maxBlock], new float[maxBlock] } : Array.Empty<float[]>();
        _inL = new float[maxBlock];
        _inR = new float[maxBlock];
        _wired = hasEffects ? new[] { new float[maxBlock], new float[maxBlock] } : Array.Empty<float[]>();
        _instEvents = hasEffects ? new BlockMidi[1024] : Array.Empty<BlockMidi>();
        _cur = hasEffects ? new BlockMidi[2048] : Array.Empty<BlockMidi>();
        _nxt = hasEffects ? new BlockMidi[2048] : Array.Empty<BlockMidi>();
        _procOut = hasEffects ? new MidiBuffer(2048) : null;
        PostL = new float[maxBlock];
        PostR = new float[maxBlock];
        Plugins = _effects.Select(e => e.Plugin).ToList();
    }

    /// <summary>Chain index of the VST instrument (-1 when there is none).</summary>
    public int InstrumentIndex => _instrumentIndex;

    // Instrument MIDI input routing, one packed int: (source + 2) << 16 | channel mask. Source -1 = this track's own
    // MIDI (default), -2 = none, >= 0 = another track's slot. Written by the engine thread, read by the audio thread.
    private volatile int _route = (1 << 16) | 0xFFFF;
    private readonly BlockMidi[] _instEvents;
    private int _instCount;

    // Scratch output of the per-plug-in MIDI processors (used by one stage at a time, audio thread).
    private readonly MidiBuffer? _procOut;
    /// <summary>Log of the MIDI passing the log processors, read by the engine thread while the UI watches.</summary>
    public MidiLogRing MidiLog { get; } = new();

    /// <summary>Any thread: where the instrument's MIDI comes from (see <see cref="_route"/>) and which channels pass (bit n = channel n+1).</summary>
    public void SetRoute(int source, int channelMask) => _route = ((Math.Max(source, -2) + 2) << 16) | (channelMask & 0xFFFF);

    /// <summary>Audio thread: renders one block and adds it into <paramref name="mixL"/> / <paramref name="mixR"/>.</summary>
    /// <param name="peers">Every chain by slot (sidechain sources); null: no sidechain.</param>
    /// <param name="busL">Bus / master chains: the summed input audio (added before the plug-ins, at unity).</param>
    public void Render(float[] mixL, float[] mixR, int offset, int frames, in TransportInfo transport, SharedBlock shared, Audio.InputBlock? monitor = null,
        TrackChain?[]? peers = null, float[]? busL = null, float[]? busR = null)
    {
        if (_panic) PanicNow();
        if (_unsorted) { SortByFrame(_events, _eventCount); SortByFrame(_instEvents, _instCount); _unsorted = false; }
        // The stream entering the plug-in list (routed, channel-filtered); each plug-in's MIDI processors run right before it.
        _curCount = Math.Min(_instCount, _cur.Length);
        new ReadOnlySpan<BlockMidi>(_instEvents, 0, _curCount).CopyTo(_cur);
        // Rule for the General MIDI synth: when the first slot is an instrument, its processors run first and the synth hears
        // that processed stream (if it takes the track's own MIDI); otherwise the synth hears the track's raw MIDI.
        var firstDone = _effects.Length > 0 && _effects[0].IsInstrument;
        var firstProcessed = firstDone && RunProcessors(_effects[0], frames, transport);
        var midi = firstProcessed && (_route >> 16) == 1 ? new ReadOnlySpan<BlockMidi>(_cur, 0, _curCount) : new ReadOnlySpan<BlockMidi>(_events, 0, _eventCount);
        _a[0].AsSpan(0, frames).Clear(); _a[1].AsSpan(0, frames).Clear();
        RunSynth(shared, midi, frames, transport);
        _eventCount = 0; _instCount = 0;
        if (busL is not null && busR is not null)
            for (var i = 0; i < frames; i++) { _a[0][i] += busL[i]; _a[1][i] += busR[i]; }

        // Audio: clips at the song position, and the monitored input; they go through the effects too.
        var arm = ArmMode;
        MixClipsAndInput(shared, arm, frames, transport, monitor);

        // Serial chain: each plug-in gets the audio and MIDI coming out of the previous one. Each stage clears its own
        // breadcrumb when the plug-in call returns, so a fault later in this block is never blamed on the last plug-in.
        for (var k = 0; k < _effects.Length; k++) RunEffect(_effects[k], k, firstDone, shared, frames, transport, peers);

        MixToOutputs(mixL, mixR, offset, frames, arm, shared);
    }

    /// <summary>Audio thread: the General MIDI synth renders the block into the first buffer (or ends its notes once after it is switched off).</summary>
    private void RunSynth(SharedBlock shared, ReadOnlySpan<BlockMidi> midi, int frames, in TransportInfo transport)
    {
        if (_midiSynth is not null && _synthOn)
        {
            Enter(shared, -1, "General MIDI synth");
            _midiSynth.Process(_silence, _a, frames, midi, transport);
            Leave(shared);
        }
        else if (_midiSynth is not null && _synthSilence)
        {
            // Just switched off: one last block that ends its notes (output discarded), then it is skipped.
            _synthSilence = false;
            for (var ch = 0; ch < 16; ch++)
                for (var i = 0; i < MidiPanic.ResetControllers.Length; i++)
                    _synthStop[ch * 2 + i] = new BlockMidi { Frame = 0, Status = (byte)(MidiStatus.ControlChange | ch), Data1 = (byte)MidiPanic.ResetControllers[i] };
            Enter(shared, -1, "General MIDI synth");
            _midiSynth.Process(_silence, _a, frames, _synthStop, transport);
            Leave(shared);
            _a[0].AsSpan(0, frames).Clear(); _a[1].AsSpan(0, frames).Clear();
        }
    }

    /// <summary>Audio thread: adds the audio clips at the song position and the monitored input to the first buffer.</summary>
    private void MixClipsAndInput(SharedBlock shared, int arm, int frames, in TransportInfo transport, Audio.InputBlock? monitor)
    {
        var clips = Clips;
        if (clips.Length > 0 || arm >= 0)
        {
            Array.Clear(_inL, 0, frames); Array.Clear(_inR, 0, frames);
            foreach (var clip in clips) clip.Mix(_inL, _inR, frames, transport.SongSec, transport.Playing, transport.Speed);
            if (arm >= 0 && monitor is not null && monitor.Frames >= frames)
            {
                // The block is shared by every armed chain (read once per mixer block): read-only here.
                var (left, right) = TabForge.Audio.Contracts.AudioInputAddress.Decode(arm); var has = right < monitor.Channels && right < monitor.Ch.Length && monitor.Ch[right].Length >= frames && monitor.Ch[left].Length >= frames;   // an input the device lacks (or a short block) is silence
                var inL = monitor.Ch[has ? left : 0]; var inR = monitor.Ch[has ? right : 0];
                var inputPeak = 0f;
                var monitoring = Monitor && has;
                var gainTarget = InputGain; var gain = _inputGainNow; var gainStep = (gainTarget - gain) / frames;
                for (var i = 0; has && i < frames; i++)
                {
                    var ml = inL[i]; var mr = inR[i];
                    if (monitoring) { _inL[i] += ml * gain; _inR[i] += mr * gain; gain += gainStep; }
                    inputPeak = MathF.Max(inputPeak, MathF.Max(MathF.Abs(ml), MathF.Abs(mr)));
                }
                _inputGainNow = gainTarget;
                _inputPeak = MathF.Max(inputPeak, _inputPeak * 0.9f);
                shared.SetInputPeak(_slot, _inputPeak);
            }
            for (var i = 0; i < frames; i++) { _a[0][i] += _inL[i] * AudioUnity; _a[1][i] += _inR[i] * AudioUnity; }
        }
    }

    /// <summary>Audio thread: one stage of the serial chain; the plug-in gets the audio and MIDI coming out of the previous one.</summary>
    private void RunEffect(Effect effect, int k, bool firstDone, SharedBlock shared, int frames, in TransportInfo transport, TrackChain?[]? peers)
    {
        if (k > 0 || !firstDone) RunProcessors(effect, frames, transport);
        if (effect.Bypass || effect.Misbehaved) return;
        Enter(shared, effect.Index, effect.Plugin.Path);
        var midiIn = new ReadOnlySpan<BlockMidi>(_cur, 0, _curCount);
        var input = effect.IsInstrument ? _silence : Wire(effect.Mode, frames);
        // Sidechain: the source track's post-fader audio on inputs 3/4 (VST2 with at least four inputs).
        var side = effect.SideSlot;
        if (side >= 0 && !effect.IsInstrument && peers is not null && side < peers.Length && peers[side] is { } source
            && !ReferenceEquals(source, this) && effect.Plugin.InputChannels >= 4)
        {
            _side4[0] = input[0]; _side4[1] = input[1]; _side4[2] = source.PostL; _side4[3] = source.PostR;
            input = _side4;
        }
        var probe = effect.IsInstrument ? Probe : null;
        if (probe is not null && probe.Index != effect.Index) probe = null;
        // What this plug-in hears (its MIDI input Source / Channel); midiIn, the stream arriving here, is what passes on.
        var heard = HeardBy(effect, midiIn);
        var plugMidi = probe is not null ? probe.Events(frames) : effect.IsInstrument && effect.AutoPitch.Active ? AutoPitched(effect, heard) : heard;
        Interlocked.Increment(ref effect.ProcessCalls);
        effect.Plugin.Process(input, _b, frames, plugMidi, transport);
        Leave(shared);   // the plug-in call ended: later work in this block is not this plug-in's
        if (!Finite(_b, frames))
        {
            // A NaN / infinity would poison the bus, the master, the meters and recorded stems. Discard the block,
            // skip the plug-in from now on (its input passes on) and let the main loop report it once.
            effect.Misbehaved = true;
            Interlocked.Increment(ref MisbehaveSignal);
            return;
        }
        if (probe is not null)
        {
            // Measuring: the output goes to the probe's capture, never to the mix.
            probe.Take(_b, frames);
            _b[0].AsSpan(0, frames).Clear(); _b[1].AsSpan(0, frames).Clear();
        }
        var effectTarget = effect.Target;
        ScaleRamp(frames, effect.Current, effectTarget);
        effect.Current = effectTarget;

        // Next stage's MIDI: this plug-in's own output merged with the incoming stream passed through.
        var produced = effect.Plugin.MidiOut;
        if (effect.ForwardSlot >= 0 && produced.Length > 0)
        {
            var n = Math.Min(produced.Length, effect.Fwd.Length);
            produced[..n].CopyTo(effect.Fwd);
            effect.FwdCount = n;
        }
        var outSpan = effect.MidiOutToNext ? produced : default;
        var pass = effect.PassMidi ? midiIn : default;
        if (outSpan.Length > 0 || pass.Length != _curCount)
        {
            _curCount = MergeMidi(_nxt, pass, outSpan);
            (_cur, _nxt) = (_nxt, _cur);
        }

        MixStageOutput(effect, frames);
    }

    /// <summary>Audio thread: an instrument adds its output to the mix (or replaces it); an effect crossfades by its wet level.</summary>
    private void MixStageOutput(Effect effect, int frames)
    {
        if (effect.IsInstrument)
        {
            if (effect.Replace) { _b[0].AsSpan(0, frames).CopyTo(_a[0]); _b[1].AsSpan(0, frames).CopyTo(_a[1]); }
            else for (var c = 0; c < 2; c++) { var a = _a[c]; var b = _b[c]; for (var i = 0; i < frames; i++) a[i] += b[i]; }
            return;
        }
        var wet = effect.Wet;
        if (wet >= 0.999f) { _b[0].AsSpan(0, frames).CopyTo(_a[0]); _b[1].AsSpan(0, frames).CopyTo(_a[1]); }
        else
        {
            var dry = 1 - wet;
            for (var c = 0; c < 2; c++) for (var i = 0; i < frames; i++) _a[c][i] = _a[c][i] * dry + _b[c][i] * wet;
        }
    }

    /// <summary>Audio thread: applies level and pan, meters the block, silences a non-finite one and adds the rest to the mix.</summary>
    private void MixToOutputs(float[] mixL, float[] mixR, int offset, int frames, int arm, SharedBlock shared)
    {
        // General MIDI volume curve (level²) and constant-power pan. The General MIDI synth keeps its own default
        // level (CC7 100), so its output is scaled relative to that: identical to the Windows synth at any volume.
        // Bus and master chains are pure inserts at unity: group / master level and pan are applied once, in each track's level.
        float gl = 1, gr = 1;
        if (!IsBus)
        {
            if (Silent)
            {
                gl = 0;
                gr = 0;
            }
            else
            {
                var level = _volume * _volume * (_midiSynth is null || !_synthOn ? 1f : 1.6129f); // (127/100)²
                var angle = _pan * MathF.PI / 2;
                gl = level * MathF.Cos(angle) * 1.4142135f;
                gr = level * MathF.Sin(angle) * 1.4142135f;
            }
        }
        var l = _a[0]; var r = _a[1];
        if (DspMath.IsSilent(l, r, frames))
        {
            if (arm < 0 && _inputPeak != 0) { _inputPeak = 0; shared.SetInputPeak(_slot, 0); }
            if (_metersSettled) return;
            _peak = _peak < 1e-6f ? 0f : _peak * 0.9f;
            _prePeakL = _prePeakL < 1e-6f ? 0f : _prePeakL * 0.9f;
            _prePeakR = _prePeakR < 1e-6f ? 0f : _prePeakR * 0.9f;
            _postPeakL = _postPeakL < 1e-6f ? 0f : _postPeakL * 0.9f;
            _postPeakR = _postPeakR < 1e-6f ? 0f : _postPeakR * 0.9f;
            _rmsL = _rmsL < 1e-6f ? 0f : MathF.Sqrt(_rmsL * _rmsL * 0.9f);
            _rmsR = _rmsR < 1e-6f ? 0f : MathF.Sqrt(_rmsR * _rmsR * 0.9f);
            shared.SetPeak(_slot, _peak);
            shared.SetTrackLevels(_slot, _prePeakL, _prePeakR, _postPeakL, _postPeakR, _rmsL, _rmsR, _preClips, _postClips);
            _metersSettled = _peak == 0f && _prePeakL == 0f && _prePeakR == 0f && _postPeakL == 0f && _postPeakR == 0f && _rmsL == 0f && _rmsR == 0f;
            return;
        }
        _metersSettled = false;
        var postL = PostL; var postR = PostR;
        var peak = 0f;
        float prePeakL = 0, prePeakR = 0, postPeakL = 0, postPeakR = 0, squareL = 0, squareR = 0;
        var preClips = 0; var postClips = 0;
        var poison = 0f;   // x - x is 0 for finite x, NaN otherwise (branch-free)
        for (var i = 0; i < frames; i++)
        {
            var il = l[i]; var ir = r[i];
            var al = MathF.Abs(il); var ar = MathF.Abs(ir);
            if (al > prePeakL) prePeakL = al;
            if (ar > prePeakR) prePeakR = ar;
            if (al >= 1f) preClips++;
            if (ar >= 1f) preClips++;
            squareL += il * il; squareR += ir * ir;
            var ol = il * gl; var or = ir * gr;
            postL[i] = ol; postR[i] = or;
            poison += (ol - ol) + (or - or);
            var aol = MathF.Abs(ol); var aor = MathF.Abs(or);
            peak = MathF.Max(peak, MathF.Max(aol, aor));
            if (aol > postPeakL) postPeakL = aol;
            if (aor > postPeakR) postPeakR = aor;
            if (aol >= 1f) postClips++;
            if (aor >= 1f) postClips++;
        }
        if (poison != 0f)
        {
            // Non-finite with every plug-in fine (GM synth, clip, input): this chain's block is silenced, never summed; reported once.
            Array.Clear(postL, 0, frames); Array.Clear(postR, 0, frames);
            peak = 0;
            if (!_poisoned) { _poisoned = true; Interlocked.Increment(ref MisbehaveSignal); }
        }
        else
            for (var i = 0; i < frames; i++) { mixL[offset + i] += postL[i]; mixR[offset + i] += postR[i]; }
        if (arm < 0 && _inputPeak != 0) { _inputPeak = 0; shared.SetInputPeak(_slot, 0); }
        _peak = MathF.Max(peak, _peak * 0.9f); // short hold so meters are readable
        shared.SetPeak(_slot, _peak);
        // The track-row meters: the same short hold on both taps, a smoothed RMS for the RMS reading, and the running clip counts.
        _prePeakL = MathF.Max(prePeakL, _prePeakL * 0.9f); _prePeakR = MathF.Max(prePeakR, _prePeakR * 0.9f);
        _postPeakL = MathF.Max(postPeakL, _postPeakL * 0.9f); _postPeakR = MathF.Max(postPeakR, _postPeakR * 0.9f);
        var n = MathF.Max(1, frames);
        var blockRmsL = MathF.Sqrt(squareL / n); var blockRmsR = MathF.Sqrt(squareR / n);
        _rmsL = MathF.Sqrt(_rmsL * _rmsL * 0.9f + blockRmsL * blockRmsL * 0.1f);
        _rmsR = MathF.Sqrt(_rmsR * _rmsR * 0.9f + blockRmsR * blockRmsR * 0.1f);
        _preClips += preClips; _postClips += postClips;
        shared.SetTrackLevels(_slot, _prePeakL, _prePeakR, _postPeakL, _postPeakR, _rmsL, _rmsR, _preClips, _postClips);
    }

    private readonly float[][] _wired;

    /// <summary>The effect's input as its pin wiring asks (an in+out pin connector, simplified). No allocation, no string compare.</summary>
    private float[][] Wire(PinMode mode, int frames)
    {
        if (mode == PinMode.Stereo) return _a;
        var l = _a[0].AsSpan(0, frames); var r = _a[1].AsSpan(0, frames);
        var wl = _wired[0].AsSpan(0, frames); var wr = _wired[1].AsSpan(0, frames);
        switch (mode)
        {
            case PinMode.Mono:
                for (var i = 0; i < frames; i++) { var m = (l[i] + r[i]) * 0.5f; wl[i] = m; wr[i] = m; }
                break;
            case PinMode.LeftOnly: l.CopyTo(wl); l.CopyTo(wr); break;
            case PinMode.RightOnly: r.CopyTo(wl); r.CopyTo(wr); break;
            default: r.CopyTo(wl); l.CopyTo(wr); break;   // Swap
        }
        return _wired;
    }

    public void Dispose()
    {
        Audio.DiskStreamer.Unregister(Clips);
        foreach (var clip in Clips) clip.Dispose();
        if (_midiSynth is not null && !Kept.Contains(_midiSynth)) _midiSynth.Dispose();
        foreach (var e in _effects) if (!Kept.Contains(e.Plugin)) e.Plugin.Dispose();
    }
}

/// <summary>An effect's input pin wiring: what <see cref="PluginSpec.Pins"/> says, as a value the audio thread can switch on.</summary>
public enum PinMode : byte { Stereo, Mono, LeftOnly, RightOnly, Swap }

public static class PinModes
{
    /// <summary>The UI label (persisted in the song / preset) to its mode; anything unknown is plain stereo.</summary>
    public static PinMode Parse(string? pins) => pins switch
    {
        "Mono (L+R)" => PinMode.Mono,
        "Left only" => PinMode.LeftOnly,
        "Right only" => PinMode.RightOnly,
        "Swap L/R" => PinMode.Swap,
        _ => PinMode.Stereo,
    };
}
