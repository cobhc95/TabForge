using NAudio.Wave;
using TabForge.Audio.Contracts.Midi;

namespace TabForge.AudioEngine.Mixing;

// Owns: the audio callback rendering every track chain and summing them (timed MIDI placement, allocation-free device thread).

/// <summary>
/// The audio callback: takes timed MIDI from the shared ring, places each message at its frame, renders every
/// track chain and sums them. Runs on the device thread; allocation-free after construction.
/// Timing: a message stamped for time t is heard at t + <see cref="DelayTicks"/>; TabForge delays its Windows MIDI
/// output by the same amount so plug-in tracks and MIDI tracks stay together.
/// </summary>
public sealed class MixEngine : ISampleProvider
{
    /// <summary>Track slots 0..255.</summary>
    public const int MaxSlots = 256;
    /// <summary>Group bus chains live in slots BusBase..BusBase+MaxBuses-1, the master chain in MasterSlot, the monitor chain (live output only, never rendered) in MonitorSlot.</summary>
    public const int BusBase = 256, MaxBuses = 32, MasterSlot = BusBase + MaxBuses, MonitorSlot = MasterSlot + 1, TotalSlots = MonitorSlot + 1;

    /// <summary>
    /// The routing graph, built by the engine thread and swapped in whole: track render order (sidechain / MIDI-forward sources
    /// before destinations), each track's destination bus slot (-1: master), and the bus slots that have a chain.
    /// </summary>
    public sealed class RenderGraph
    {
        public static readonly RenderGraph Empty = new(Array.Empty<int>(), NewDest(), Array.Empty<int>());
        public readonly int[] Order, Dest, Buses;
        public RenderGraph(int[] order, int[] dest, int[] buses) { Order = order; Dest = dest; Buses = buses; }
        public static int[] NewDest() { var d = new int[MaxSlots]; Array.Fill(d, -1); return d; }
    }

    private RenderGraph _graph = RenderGraph.Empty;
    /// <summary>Engine thread: publishes a new routing graph.</summary>
    public void SetGraph(RenderGraph graph) => Volatile.Write(ref _graph, graph);
    public RenderGraph Graph => Volatile.Read(ref _graph);
    private readonly float[][] _busL = new float[MaxBuses][], _busR = new float[MaxBuses][];
    private readonly float[] _masterInL, _masterInR;
    // The recording tap's block before the Monitor FX (interleaved), used while a monitor chain runs: speaker correction is never recorded.
    private readonly float[] _tapPre;
    private bool _tapPreMonitor;
    private readonly SharedBlock _shared;
    private readonly int _maxBlock;
    private readonly float[] _left, _right;
    private readonly TimedMidi[] _pending = new TimedMidi[4096];
    private int _pendingCount;
    private TrackChain?[] _chains = new TrackChain?[TotalSlots];
    private readonly double _ticksPerFrame;
    private long _heartbeat = Stopwatch.GetTimestamp();

    /// <summary>When the audio callback last finished (the engine's watchdog checks it).</summary>
    public long Heartbeat => Volatile.Read(ref _heartbeat);
    private TransportInfo _transport = new() { Tempo = 120 };
    /// <summary>Song position, tempo and bar map (shared with the engine's command reader, survives a mixer swap).</summary>
    private readonly SongTransport _song;
    /// <summary>Every song owner's transport (element 0 is <see cref="_song"/>).</summary>
    private readonly SongTransport[] _owners;
    /// <summary>Per owner above 0: the block's transport for chains whose clips follow that owner, built on first use in a block (no allocation).</summary>
    private readonly TransportInfo[] _ownerTransport = new TransportInfo[SongOwners.Max];
    private readonly long[] _ownerBlock = new long[SongOwners.Max];
    private long _blockId;
    private double _blockStartTicks;
    /// <summary>Per owner: where the last bar lookup ended (the lookup starts there next block).</summary>
    private readonly int[] _barCursor = new int[SongOwners.Max];

    public WaveFormat WaveFormat { get; }
    /// <summary>Output latency of the device, in Stopwatch ticks.</summary>
    public long OutputLatencyTicks { get; set; }
    /// <summary>Total delay from a message's time stamp to it being heard.</summary>
    public long DelayTicks => OutputLatencyTicks + (long)(_maxBlock * _ticksPerFrame) + Stopwatch.Frequency / 200;

    /// <summary>Master level applied to the output (1 = unchanged); follows the Windows volume when that option is on.</summary>
    public volatile float MasterGain = 1f;

    /// <summary>
    /// Output safety clamp (±). 1 for outputs that convert to integers (ASIO, exclusive, DirectSound). WASAPI shared hands floats
    /// to the Windows mixer, which applies the volume before its own final clip, exactly as for the Windows GS synth (whose kicks
    /// peak about +8 dBFS on this scale): there it is raised so the calibrated GM synth is not clipped where GS is not.
    /// </summary>
    public volatile float Ceiling = 1f;

    /// <summary>Live master safety limiter (-0.3 dBFS, 1.5 ms lookahead). Off by default; <see cref="SafetyLimiter"/>.</summary>
    public volatile bool LiveLimiter;

    /// <summary>The master output tap (null: none); gets every finished block, after the master level and the clamp.</summary>
    public volatile MasterTap? Tap;
    private readonly SafetyLimiter _limiter;
    private readonly EngineThreads _threads;
    private bool _limiterWasOn;

    /// <param name="owners">The engine's song transports by owner id, element 0 first (null: a private one, e.g. for tests).</param>
    /// <param name="synthOff">The session's per-slot "General MIDI synth off" flags (null: private ones, e.g. for tests).</param>
    /// <param name="channelState">The session's remembered channel state, which outlives a mix (null: a private one, e.g. for tests).</param>
    public MixEngine(SharedBlock shared, int sampleRate, int maxBlock, EngineThreads threads, SongTransport[]? owners = null, bool[]? synthOff = null, ChannelStateMemory? channelState = null)
    {
        SynthOff = synthOff ?? new bool[TotalSlots];
        _channelState = channelState ?? new ChannelStateMemory();
        _owners = owners is { Length: > 0 } ? owners : new[] { new SongTransport() };
        _song = _owners[0];
        _shared = shared;
        _threads = threads;
        _maxBlock = maxBlock;
        _inputBlock = new Audio.InputBlock(maxBlock, Audio.InputCapture.MaxChannels);
        _left = new float[maxBlock];
        _right = new float[maxBlock];
        _masterInL = new float[maxBlock];
        _masterInR = new float[maxBlock];
        _tapPre = new float[2 * maxBlock];
        for (var b = 0; b < MaxBuses; b++) { _busL[b] = new float[maxBlock]; _busR[b] = new float[maxBlock]; }
        _ticksPerFrame = (double)Stopwatch.Frequency / sampleRate;
        _tpfEst = _ticksPerFrame;
        _sampleRate = sampleRate;
        _limiter = new SafetyLimiter(sampleRate);
        _meter = new MasterMeter(sampleRate, shared);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }

    private readonly MasterMeter _meter;
    private readonly ChannelStateMemory _channelState;
    private readonly TrackChain?[] _primed = new TrackChain?[MaxSlots];
    /// <summary>Slots whose General MIDI synth is switched off (engine thread writes; applied to every chain that newly appears in the slot). Owned by the engine session so it survives a device restart.</summary>
    public readonly bool[] SynthOff;

    /// <summary>Audio thread: a chain that is new in its slot gets the slot's remembered channel state first.</summary>
    private void PrimeNewChains(TrackChain?[] chains)
    {
        for (var slot = 0; slot < chains.Length && slot < MaxSlots; slot++)
        {
            var chain = chains[slot];
            _channelState.ApplyForget(slot);
            if (ReferenceEquals(chain, _primed[slot]))
            {
                // Same chain, but its General MIDI synth was just switched back on: it skipped the MIDI while off, so replay the state.
                if (chain is null || !chain.Reprime) continue;
                chain.Reprime = false;
            }
            else
            {
                _primed[slot] = chain;
                if (chain is null) continue;
                if (Volatile.Read(ref SynthOff[slot])) chain.SetSynthOn(false);
                chain.Reprime = false;
            }
            _channelState.Replay(slot, chain);
        }
    }

    /// <summary>Main thread: replaces the chain in a slot (the old one is returned for deferred disposal).</summary>
    public TrackChain? SetChain(int slot, TrackChain? chain)
    {
        System.Diagnostics.Debug.Assert(_threads.IsMainThread, "SetChain / ChannelStateMemory.Forget touched off the engine main thread");
        if (slot is < 0 or >= TotalSlots) return chain;
        var copy = (TrackChain?[])Volatile.Read(ref _chains).Clone();
        var old = copy[slot];
        copy[slot] = chain;
        if (chain is null && slot < MaxSlots) _channelState.Forget(slot);   // unloaded (a replaced chain keeps the slot's state)
        Volatile.Write(ref _chains, copy);
        return old;
    }

    // Source slot -> destination slots whose instrument takes that track's MIDI (built by the engine thread, swapped whole).
    private int[]?[] _fanout = new int[]?[MaxSlots];

    /// <summary>Engine thread: publishes the MIDI routing table (index = source slot).</summary>
    public void SetFanout(int[]?[] table) => Volatile.Write(ref _fanout, table);

    /// <summary>The MIDI routing table (index = source slot): destination slots whose instrument takes that track's MIDI.</summary>
    public int[]?[] Fanout => Volatile.Read(ref _fanout);

    /// <summary>The chain in a slot, or null.</summary>
    public TrackChain? ChainAt(int slot) => slot is >= 0 and < TotalSlots ? Volatile.Read(ref _chains)[slot] : null;

    public IEnumerable<TrackChain> Chains => Volatile.Read(ref _chains).Where(c => c is not null)!;

    /// <summary>Any thread: the song tempo used when there is no bar map (playing comes with <see cref="SetPosition"/>).</summary>
    public void SetTransport(double tempo, bool playing) => _song.SetTempo(tempo);

    /// <summary>The song transport is playing (pitch measurement waits for it to stop).</summary>
    public bool SongPlaying
    {
        get { foreach (var o in _owners) if (o.Current.Playing) return true; return false; }
    }

    /// <summary>Song position: <paramref name="songSec"/> at Stopwatch time <paramref name="stamp"/> (the MIDI time-stamp clock).</summary>
    public void SetPosition(bool playing, double songSec, long stamp, double speed = 1.0) => _song.SetPosition(playing, songSec, stamp, speed);


    /// <summary>The song time of one owner now (a recording aligns to the song that records); owner 0 when the id is out of range.</summary>
    public double SongSecFor(int owner) => _owners[owner >= 0 && owner < _owners.Length ? owner : 0].Current.SecAt(Stopwatch.GetTimestamp());

    /// <summary>Audio thread: the transport a chain renders with, the one of the song that owns the chain (playing, position, ppq, tempo, meter). Buses, master and chains of owner 0 use the primary one.</summary>
    private ref readonly TransportInfo TransportFor(TrackChain chain)
    {
        var owner = chain.ClipOwner;
        if (owner <= 0 || owner >= _owners.Length) return ref _transport;
        if (_ownerBlock[owner] != _blockId)
        {
            var o = _owners[owner];
            FillTransport(ref _ownerTransport[owner], o.Current, o.Bars, o.Tempo, owner);
            _ownerBlock[owner] = _blockId;
        }
        return ref _ownerTransport[owner];
    }

    /// <summary>Audio thread: one song's transport for the current block. Ppq position, tempo, time signature and bar start come from the song's bar map (none yet: the plain tempo, no meter).</summary>
    private void FillTransport(ref TransportInfo t, SongTransport.Position position, TransportBar[] bars, double songTempo, int owner)
    {
        t.Playing = position.Playing;
        t.SongSec = position.SecAt(_blockStartTicks);
        t.Speed = position.Speed;
        if (TransportMap.Locate(bars, t.SongSec, ref _barCursor[owner], out var ppq, out var barTempo, out var meter))
        {
            t.PpqPosition = ppq; t.Tempo = barTempo; t.Meter = meter;
        }
        else { t.Tempo = songTempo; t.Meter = default; }
    }

    private readonly Audio.InputBlock _inputBlock;

    /// <summary>Audio input for monitoring (null when no track is armed).</summary>
    public volatile Audio.InputCapture? Input;

    public void Panic()
    {
        var chains = Volatile.Read(ref _chains);   // indexed: no iterator or LINQ allocation
        for (var i = 0; i < chains.Length; i++) chains[i]?.Panic();
    }

    // Delay-locked loop state (audio thread only, except the reset flag).
    private readonly int _sampleRate;
    private double _tpfEst;          // estimated ticks per frame
    private double _nextStart;       // predicted start of the next callback, in ticks
    private bool _clockValid;
    private volatile bool _clockReset;
    private const double DllBandwidthHz = 1.0;

    /// <summary>Forces the callback clock to re-anchor on the next block (stream restart, device change).</summary>
    public void ResetClock() => _clockReset = true;

    private double FilterCallTime(long raw, int frames)
    {
        if (_clockReset) { _clockReset = false; _clockValid = false; }
        if (frames <= 0) return _clockValid ? _nextStart : raw;
        if (!_clockValid || Math.Abs(raw - _nextStart) > Stopwatch.Frequency / 20)
        {
            _clockValid = true;
            _tpfEst = _ticksPerFrame;
            _nextStart = raw + frames * _tpfEst;
            return raw;
        }
        var err = raw - _nextStart;
        var b = 2 * Math.PI * DllBandwidthHz * frames / _sampleRate;
        var c = b * b / 2;
        var start = _nextStart + b * err;
        _tpfEst = Math.Clamp(_tpfEst + c * err / frames, _ticksPerFrame * 0.995, _ticksPerFrame * 1.005);
        _nextStart = start + frames * _tpfEst;
        return start;
    }

    /// <summary>
    /// Audio thread, one block: track chains in graph order (each post-fader into its group bus, or the master sum when the bus
    /// has no chain), then the bus chains into the master sum, then plug-in MIDI forwarding (heard next block), then the master
    /// chain over the whole mix. Result in _left / _right. No allocation.
    /// </summary>
    private void RenderGraphBlock(TrackChain?[] chains, RenderGraph graph, int n, Audio.InputBlock? input)
    {
        foreach (var bus in graph.Buses) { Array.Clear(_busL[bus - BusBase], 0, n); Array.Clear(_busR[bus - BusBase], 0, n); }
        foreach (var slot in graph.Order)
        {
            if (slot >= chains.Length || chains[slot] is not { } chain) continue;
            var dest = graph.Dest[slot];
            if (dest >= BusBase && dest < MasterSlot && chains[dest] is not null)
                chain.Render(_busL[dest - BusBase], _busR[dest - BusBase], 0, n, TransportFor(chain), _shared, input, chains);
            else chain.Render(_left, _right, 0, n, TransportFor(chain), _shared, input, chains);
        }
        foreach (var bus in graph.Buses)
            chains[bus]?.Render(_left, _right, 0, n, _transport, _shared, null, null, _busL[bus - BusBase], _busR[bus - BusBase]);
        foreach (var slot in graph.Order) if (slot < chains.Length) chains[slot]?.DeliverForwards(chains);
        if (chains[MasterSlot] is { } master)
        {
            Array.Copy(_left, _masterInL, n); Array.Copy(_right, _masterInR, n);
            Array.Clear(_left, 0, n); Array.Clear(_right, 0, n);
            master.Render(_left, _right, 0, n, _transport, _shared, null, null, _masterInL, _masterInR);
        }
        // Monitor chain (speaker / room calibration): after the master chain, live output only. OfflineRenderer never runs this method, so renders exclude it.
        _tapPreMonitor = chains[MonitorSlot] is not null && Tap is { On: true };
        if (_tapPreMonitor) for (var i = 0; i < n; i++) { _tapPre[2 * i] = _left[i]; _tapPre[2 * i + 1] = _right[i]; }
        if (chains[MonitorSlot] is { } monitor)
        {
            Array.Copy(_left, _masterInL, n); Array.Copy(_right, _masterInR, n);
            Array.Clear(_left, 0, n); Array.Clear(_right, 0, n);
            monitor.Render(_left, _right, 0, n, _transport, _shared, null, null, _masterInL, _masterInR);
        }
    }

    /// <summary>Odd while <see cref="Read"/> runs: replaced chains / plug-ins / clips are disposed only once it has moved on (<see cref="RetireQueue"/>).</summary>
    public CallbackEpoch Epoch { get; } = new();

    /// <summary>Audio callback timing (duration vs deadline, regularity, allocations); summarised in the engine log.</summary>
    public readonly CallbackMetrics Metrics = new();

    // Frames in a row with a silent output and no MIDI waiting (audio thread writes; the engine main thread reads it to park the output).
    private long _quietFrames;

    /// <summary>How many frames in a row the output has been silent with no MIDI waiting.</summary>
    public long QuietFrames => Volatile.Read(ref _quietFrames);

    /// <summary>Engine main thread, before a stopped output restarts: restarts the silence count and the heartbeat (the watchdog must not take the pause for a hang).</summary>
    public void ClearQuiet()
    {
        Volatile.Write(ref _quietFrames, 0);
        Volatile.Write(ref _heartbeat, Stopwatch.GetTimestamp());
    }

    /// <summary>The pop guard of the device output; null (no work) while it is switched off.</summary>
    public OutputFade? Fade;

    public int Read(float[] buffer, int offset, int count)
    {
        Epoch.Enter();   // before the chains are read
        try { return ReadBlock(buffer, offset, count); }
        finally { Isolation.PluginHostLink.EndCallback(); Epoch.Exit(); }
    }

    private int ReadBlock(float[] buffer, int offset, int count)
    {
        // Per thread (a thread-static read): a device reopened on the same mixer (after an offline render) calls from a new thread.
        if (!_threads.IsAudioThread) _threads.MarkAudioThread();
        var started = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var chains = Volatile.Read(ref _chains);
        var fanout = Volatile.Read(ref _fanout);
        var frames = count / 2;
        // Every isolated plug-in in this callback shares one wait deadline (cleared in Read's finally).
        Isolation.PluginHostLink.BeginCallback(started, frames, _sampleRate);
        // Where "frame 0 of this call" is on the shared clock, shifted back by the fixed delay - smoothed by a
        // delay-locked loop so device-callback jitter and the true sample rate do not move event placement.
        var rawCallTime = started + OutputLatencyTicks - DelayTicks;
        var callTime = FilterCallTime(rawCallTime, frames);

        while (_pendingCount < _pending.Length && _shared.TryRead(out var e)) _pending[_pendingCount++] = e;
        // The pending list is full: the rest stays in the shared ring for a later callback (late, not lost). Counted.
        if (_pendingCount == _pending.Length) Metrics.CountMidiDeferred();
        var song = _song.Current;
        var bars = _song.Bars;
        var songTempo = _song.Tempo;

        var done = 0;
        var heard = false;
        while (done < frames)
        {
            var n = Math.Min(_maxBlock, frames - done);
            var blockStart = callTime + done * _tpfEst;
            var blockEnd = blockStart + n * _tpfEst;
            if (done == 0) PrimeNewChains(chains);
            DispatchDueMidi(chains, fanout, blockStart, blockEnd, n);

            Array.Clear(_left, 0, n);
            Array.Clear(_right, 0, n);
            _blockId++; _blockStartTicks = blockStart;
            FillTransport(ref _transport, song, bars, songTempo, 0);
            // Live input: read once per block and shared by every armed chain (each applies its own channel choice).
            Audio.InputBlock? inputBlock = null;
            if (Input is { } input)
            {
                input.Read(_inputBlock, n);
                inputBlock = _inputBlock;
            }
            RenderGraphBlock(chains, Volatile.Read(ref _graph), n, inputBlock);
            heard |= WriteOutputBlock(buffer, offset, done, n);
            done += n;
        }
        Volatile.Write(ref _quietFrames, heard || _pendingCount > 0 ? 0 : _quietFrames + frames);
        Fade?.Apply(buffer, offset, frames);   // last gain before the device (after the recording tap)
        Volatile.Write(ref _heartbeat, Stopwatch.GetTimestamp());
        var ended = Stopwatch.GetTimestamp();
        var elapsed = ended - started;
        _shared.CpuLoad = elapsed / Math.Max(1.0, frames * _ticksPerFrame);
        Metrics.Record(started, ended, frames, _sampleRate, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        return count;
    }

    /// <summary>Audio thread: hands every message due in the block to its chain, at its frame; the later ones stay in the pending list.</summary>
    private void DispatchDueMidi(TrackChain?[] chains, int[]?[] fanout, double blockStart, double blockEnd, int n)
    {
        // Hand every message due in this block to its chain, at its frame; keep later ones.
        var keep = 0;
        for (var i = 0; i < _pendingCount; i++)
        {
            ref var e = ref _pending[i];
            if (e.Timestamp < blockEnd)
            {
                // Earlier than the block start (stalled producer) still plays, at frame 0.
                var frame = (int)Math.Clamp(Math.Round((e.Timestamp - blockStart) / _tpfEst), 0, n - 1);
                if (e.Slot is >= 0 and < MaxSlots && (e.Flags & TimedMidi.PanicFlag) != 0)
                {
                    // Ordered panic: drops what this block already holds for the slot (all queued before it), keeps what follows.
                    chains[e.Slot]?.PanicNow();
                    if (fanout[e.Slot] is { } panicked)
                        foreach (var d in panicked) chains[d]?.PanicNow();
                }
                else if (e.Slot is >= 0 and < MaxSlots)
                {
                    _channelState.Remember(e.Slot, e.Status, e.Data1, e.Data2);
                    chains[e.Slot]?.AddEvent(frame, e.Status, e.Data1, e.Data2);   // a full chain buffer counts the drop
                    // Instruments that take this track's MIDI as their input (filtered by channel in the chain).
                    if (fanout[e.Slot] is { } destinations)
                        foreach (var d in destinations) chains[d]?.AddRouted(frame, e.Status, e.Data1, e.Data2);
                }
            }
            else _pending[keep++] = e;
        }
        _pendingCount = keep;
    }

    /// <summary>
    /// Audio thread: the master level, the live limiter and the ceiling written to the device buffer; a non-finite block is silenced whole,
    /// then the recording tap sees it. True when any sample was not zero (before the master level: a muted master still counts as playing).
    /// </summary>
    private bool WriteOutputBlock(float[] buffer, int offset, int done, int n)
    {
        var master = MasterGain; var ceiling = Ceiling;
        if (!float.IsFinite(master)) master = 0f;
        // A7-A01: live safety limiter (off by default), after the master chain and the Monitor FX, before the output level.
        // It already zeroes non-finite inputs (never into its gain state), so the fused poison check below guards the final gain.
        if (LiveLimiter)
        {
            if (!_limiterWasOn) { _limiter.Reset(); _limiterWasOn = true; }
            _limiter.Process(_left, _right, n);
        }
        else _limiterWasOn = false;
        // Last line of defence (each chain already mutes its own non-finite output): Math.Clamp keeps NaN, so a
        // non-finite master block is silenced whole before anything reads it. x - x is 0 for finite x and NaN otherwise.
        var poison = 0f;
        for (var i = 0; i < n; i++) poison += (_left[i] - _left[i]) + (_right[i] - _right[i]);
        if (poison != 0f) { Array.Clear(_left, 0, n); Array.Clear(_right, 0, n); }
        _meter.Process(_left, _right, n);   // the transport bar's master meter: the master before the output level and the clamp, as the plug-in meters see it
        var heard = false;
        for (var i = 0; i < n; i++)
        {
            heard |= _left[i] != 0f | _right[i] != 0f;
            buffer[offset + 2 * (done + i)] = Math.Clamp(_left[i] * master, -ceiling, ceiling);
            buffer[offset + 2 * (done + i) + 1] = Math.Clamp(_right[i] * master, -ceiling, ceiling);
        }
        if (_tapPreMonitor) WriteTapBeforeMonitor(n, master, ceiling);
        else Tap?.Write(buffer, offset + 2 * done, n);
        return heard;
    }

    /// <summary>Audio thread: the live recording (video) gets the mix before the Monitor FX, at the output level and ceiling; a non-finite sample is silenced.</summary>
    private void WriteTapBeforeMonitor(int n, float master, float ceiling)
    {
        for (var i = 0; i < 2 * n; i++)
        {
            var v = _tapPre[i] * master;
            _tapPre[i] = float.IsFinite(v) ? Math.Clamp(v, -ceiling, ceiling) : 0f;
        }
        Tap?.Write(_tapPre, 0, n);
    }
}
