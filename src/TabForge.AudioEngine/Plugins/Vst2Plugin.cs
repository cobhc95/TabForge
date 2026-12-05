using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using TabForge.Audio.Contracts.Midi;

namespace TabForge.AudioEngine.Plugins;

// Owns: hosting a 64-bit VST2 plug-in through its plain C interface (AEffect, preallocated buffers, crash attribution).

/// <summary>
/// Hosts a 64-bit VST2 plug-in (.dll) through its plain C interface (AEffect + dispatcher opcodes). Buffers and the
/// event list are allocated once; <see cref="Process"/> never allocates. A native crash inside the plug-in ends the
/// engine process (not TabForge); the engine records which plug-in was running so TabForge can switch it off.
/// </summary>
public sealed unsafe partial class Vst2Plugin : IPluginInstance, IEditorResizeSource
{
    // ---- VST2 ABI ----
    private const int Magic = 0x56737450; // 'VstP'
    private const int EffOpen = 0, EffClose = 1, EffSetSampleRate = 10, EffSetBlockSize = 11, EffMainsChanged = 12,
        EffEditGetRect = 13, EffEditOpen = 14, EffEditClose = 15, EffEditIdle = 19, EffGetChunk = 23, EffSetChunk = 24,
        EffProcessEvents = 25, EffStartProcess = 71, EffStopProcess = 72;
    private const int FlagHasEditor = 1, FlagCanReplacing = 1 << 4, FlagProgramChunks = 1 << 5, FlagIsSynth = 1 << 8;
    private const int MaxEvents = 512;
    /// <summary>A plug-in declaring more audio inputs or outputs than this is refused (its pointer arrays are allocated as declared).</summary>
    public const int MaxChannels = 128;
    // VstTimeInfo flags.
    private const int KVstTransportChanged = 1, KVstTransportPlaying = 2, KVstPpqPosValid = 1 << 9, KVstTempoValid = 1 << 10,
        KVstBarsValid = 1 << 11, KVstTimeSigValid = 1 << 13;

    [StructLayout(LayoutKind.Sequential)]
    private struct AEffect
    {
        public int magic;
        public IntPtr dispatcher, process, setParameter, getParameter;
        public int numPrograms, numParams, numInputs, numOutputs, flags;
        public IntPtr resvd1, resvd2;
        public int initialDelay, realQualities, offQualities;
        public float ioRatio;
        public IntPtr obj, user;
        public int uniqueID, version;
        public IntPtr processReplacing, processDoubleReplacing;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VstMidiEvent
    {
        public int type, byteSize, deltaFrames, flags, noteLength, noteOffset;
        public byte b0, b1, b2, b3;
        public byte detune, noteOffVelocity, reserved1, reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VstTimeInfo
    {
        public double samplePos, sampleRate, nanoSeconds, ppqPos, tempo, barStartPos, cycleStartPos, cycleEndPos;
        public int timeSigNumerator, timeSigDenominator, smpteOffset, smpteFrameRate, samplesToNextClock, flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ERect { public short top, left, bottom, right; }

    // Plug-ins call back into the host with their AEffect*; map it to the instance.
    // Budget: one entry per live plug-in (≤ slots × chain length); added on successful start, removed on Dispose
    // and on constructor failure. No WeakReference needed: the entry's lifetime is the plug-in's lifetime, and a dead
    // engine process drops the whole table. A missing remove would leak one entry per leaked plug-in (not per block).
    private static readonly ConcurrentDictionary<IntPtr, Vst2Plugin> Instances = new();
    // The plug-in whose entry point is running; a callback from a thread the plug-in started during its own init (no AEffect* known yet) finds it here. One load at a time (LoadGate).
    private static readonly object LoadGate = new();
    private static volatile Vst2Plugin? _loading;

    private readonly IntPtr _library;
    private readonly AEffect* _effect;
    /// <summary>Diagnostics: the native AEffect pointer (for the editor log lines).</summary>
    internal IntPtr NativeHandle => (IntPtr)_effect;
    private readonly delegate* unmanaged[Cdecl]<AEffect*, int, int, IntPtr, IntPtr, float, IntPtr> _dispatch;
    /// <summary>processReplacing, or the accumulating process of a VST 2.0-era plug-in (outputs are cleared before each call).</summary>
    private readonly delegate* unmanaged[Cdecl]<AEffect*, float**, float**, int, void> _process;
    private double _sampleRate;
    private int _maxBlock;
    private readonly IntPtr _events;       // VstEvents header + pointer array + events
    private readonly VstMidiEvent* _eventData;
    private readonly float** _inputs;
    private readonly float** _outputs;
    private readonly float*[] _inputBuffers;
    private readonly float*[] _outputBuffers;
    private readonly VstTimeInfo* _timeInfo;
    private readonly byte[] _nameBuffer = new byte[256];
    private bool _editorOpen;
    private bool _disposed;
    private double _samplePos;
    private bool _wasPlaying;
    private readonly BlockMidi[] _midiOut = new BlockMidi[MaxEvents];
    private int _midiOutCount, _midiOutFrames = 1;

    public ReadOnlySpan<BlockMidi> MidiOut => new(_midiOut, 0, _midiOutCount);

    /// <summary>Declared inputs (at least two); four or more take a sidechain on 3/4.</summary>
    public int InputChannels => _inputBuffers.Length;

    /// <summary>audioMasterProcessEvents: the plug-in hands MIDI to the host. Copied into the preallocated buffer (no allocation).</summary>
    private void CollectOut(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        var n = Math.Min(*(int*)ptr, 1024);
        var list = (IntPtr*)((byte*)ptr + 16);
        for (var i = 0; i < n && _midiOutCount < _midiOut.Length; i++)
        {
            var e = (VstMidiEvent*)list[i];
            if (e is null || e->type != 1) continue;
            _midiOut[_midiOutCount++] = new BlockMidi { Frame = Math.Clamp(e->deltaFrames, 0, _midiOutFrames - 1), Status = e->b0, Data1 = e->b1, Data2 = e->b2 };
        }
    }

    public string Path { get; }
    public bool IsInstrument { get; }
    public bool HasEditor => (_effect->flags & FlagHasEditor) != 0;
    public int LatencySamples => _effect->initialDelay;

    /// <summary>effGetTailSize (52): the tail in samples; 0 and 1 mean "none / default".</summary>
    public int TailSamples { get { var t = (int)Dispatch(52, 0, IntPtr.Zero, IntPtr.Zero, 0); return t > 1 ? t : 0; } }

    public void SetOfflineMode(bool offline)
    {
        if (_disposed) return;
        // Process level 4 is answered on the render workers (see HostCallback); the mains cycle lets the plug-in re-read it.
        Dispatch(EffStopProcess, 0, IntPtr.Zero, IntPtr.Zero, 0);
        Dispatch(EffMainsChanged, 0, 0, IntPtr.Zero, 0);
        Dispatch(EffMainsChanged, 0, 1, IntPtr.Zero, 0);
        Dispatch(EffStartProcess, 0, IntPtr.Zero, IntPtr.Zero, 0);
        _samplePos = 0;
    }

    /// <summary>Vendor as the plug-in reports it (effGetVendorString). Main thread only: holds the EnterMain breadcrumb.</summary>
    public string Vendor => AskString(47);
    /// <summary>Product name as the plug-in reports it (effGetProductString, else effGetEffectName). Main thread only: holds the EnterMain breadcrumb.</summary>
    public string ProductName => AskString(48) is { Length: > 0 } p ? p : AskString(45);

    private string AskString(int opcode)
    {
        if (_disposed) return "";
        var shared = EngineHost.Shared;
        var entered = false;
        try
        {
            // A vendor/product string call runs plug-in code: attribute a hang to this plug-in like every main-thread call.
            // Slot -1: the query path (PluginInfoProbe, SendPluginInfo) has no chain index; the path is what the watchdog blames.
            if (shared is not null) { shared.EnterMain(-1, -1, Path, TabForge.Audio.Contracts.PluginCallKind.Other); entered = true; }
            fixed (byte* buffer = _nameBuffer)
            {
                new Span<byte>(buffer, _nameBuffer.Length).Clear();
                Dispatch(opcode, 0, IntPtr.Zero, (IntPtr)buffer, 0);
                var length = new ReadOnlySpan<byte>(buffer, _nameBuffer.Length - 1).IndexOf((byte)0);
                return Encoding.ASCII.GetString(buffer, length < 0 ? _nameBuffer.Length - 1 : length).Trim();
            }
        }
        finally { if (entered) shared?.LeaveMain(); }
    }

    /// <summary>The plug-in's own programs (factory presets), by name. Main thread only: holds the EnterMain breadcrumb.</summary>
    public IReadOnlyList<string> Programs
    {
        get
        {
            if (_disposed) return Array.Empty<string>();
            var shared = EngineHost.Shared;
            var entered = false;
            try
            {
                if (shared is not null) { shared.EnterMain(-1, -1, Path, TabForge.Audio.Contracts.PluginCallKind.Other); entered = true; }
                var count = Math.Clamp(_effect->numPrograms, 0, 512);
                var names = new List<string>(count);
                for (var i = 0; i < count; i++)
                {
                    fixed (byte* buffer = _nameBuffer)
                    {
                        new Span<byte>(buffer, _nameBuffer.Length).Clear();
                        Dispatch(29, i, IntPtr.Zero, (IntPtr)buffer, 0); // effGetProgramNameIndexed
                        var length = new ReadOnlySpan<byte>(buffer, _nameBuffer.Length - 1).IndexOf((byte)0);
                        var name = Encoding.ASCII.GetString(buffer, length < 0 ? 0 : length).Trim();
                        names.Add(name.Length > 0 ? name : $"Program {i + 1}");
                    }
                }
                return names;
            }
            finally { if (entered) shared?.LeaveMain(); }
        }
    }

    public int CurrentProgram => (int)Dispatch(3, 0, IntPtr.Zero, IntPtr.Zero, 0);
    public void SetProgram(int index) => Dispatch(2, 0, index, IntPtr.Zero, 0);
    /// <summary>Raised on the main thread when the plug-in reports a parameter edit (the song has changed).</summary>
    public event Action? Edited;

    // Host callbacks arrive on any thread, the audio thread included (audioMasterAutomate from processReplacing: modulated
    // parameters, macro knobs). They only set these flags and bump the process-wide signal: no closure, no queue node, no allocation.
    // The main loop (EngineThreads.RunPending) raises Edited / ResizeRequested once per flag.
    private readonly EngineThreads _threads;
    private int _editedFlag, _resizeFlag;
    private long _pendingSize;
    private static int _hostSignal, _hostSeen;

    /// <summary>Any thread, allocation-free: the plug-in reported an edit.</summary>
    private void FlagEdited()
    {
        Volatile.Write(ref _editedFlag, 1);
        Interlocked.Increment(ref _hostSignal);
    }

    /// <summary>
    /// Engine / plug-in host main thread: raises <see cref="Edited"/> (once, however many automate / begin / end edits arrived) and
    /// <see cref="ResizeRequested"/> (the latest size) for the plug-ins that flagged them. Costs one read when nothing happened.
    /// </summary>
    public static void DeliverHostNotifications()
    {
        var signal = Volatile.Read(ref _hostSignal);
        if (signal == _hostSeen) return;
        _hostSeen = signal;
        foreach (var plugin in Instances.Values)
        {
            if (Interlocked.Exchange(ref plugin._editedFlag, 0) != 0)
            {
                try { plugin.Edited?.Invoke(); } catch (Exception ex) { plugin._threads.Log.Write($"plug-in edit notification failed: {ex.GetBaseException().Message}"); }
            }
            if (Interlocked.Exchange(ref plugin._resizeFlag, 0) != 0)
            {
                var size = Interlocked.Read(ref plugin._pendingSize);
                try { plugin.ResizeRequested?.Invoke((int)(size >> 32), (int)(uint)size); } catch (Exception ex) { plugin._threads.Log.Write($"plug-in resize failed: {ex.GetBaseException().Message}"); }
            }
        }
    }

    /// <summary>Main thread: whether any VST2 plug-in lives in this process (its notifications have no wake, so the idle main loop keeps polling them).</summary>
    internal static bool AnyLive => !Instances.IsEmpty;

    public Vst2Plugin(string path, double sampleRate, int maxBlock, EngineThreads threads) : this(path, LoadModule(path), IntPtr.Zero, sampleRate, maxBlock, threads) { }

    // Load flags: first the plug-in's own folder and the system folders only. A plug-in whose support DLLs sit in a vendor
    // folder on PATH fails that with error 126, so it gets one retry in the standard order every other host uses (its own folder first).
    private const uint LoadLibrarySearchDefaultDirs = 0x00001000, LoadLibrarySearchDllLoadDir = 0x00000100, LoadWithAlteredSearchPath = 0x00000008;

    /// <summary>Loads the VST2 module at its full path (the caller passes a normalised path only).</summary>
    private static IntPtr LoadModule(string path)
    {
        var module = LoadLibraryEx(path, IntPtr.Zero, LoadLibrarySearchDefaultDirs | LoadLibrarySearchDllLoadDir);
        if (module != IntPtr.Zero) return module;
        var error = Marshal.GetLastPInvokeError();
        if (error == Vst2LoadError.ModuleNotFound)
        {
            module = LoadLibraryEx(path, IntPtr.Zero, LoadWithAlteredSearchPath);
            if (module != IntPtr.Zero) return module;
            error = Marshal.GetLastPInvokeError();
        }
        throw new System.ComponentModel.Win32Exception(error, Vst2LoadError.Describe(error));
    }


    /// <param name="library">The loaded module (freed only if the plug-in's entry point never ran); zero with an explicit <paramref name="entryPoint"/>.</param>
    /// <param name="entryPoint">VSTPluginMain; zero = look it up in <paramref name="library"/>.</param>
    private Vst2Plugin(string path, IntPtr library, IntPtr entryPoint, double sampleRate, int maxBlock, EngineThreads threads)
    {
        Path = path;
        _threads = threads;
        _sampleRate = sampleRate;
        _maxBlock = maxBlock;
        _library = library;
        bool entered = false, opened = false;
        try
        {
            // Time info and the event list first: a plug-in may ask for the time (audioMasterGetTime) from VSTPluginMain or effOpen.
            _timeInfo = (VstTimeInfo*)NativeMemory.AllocZeroed((nuint)sizeof(VstTimeInfo));
            var header = 16 + MaxEvents * IntPtr.Size;
            _events = (IntPtr)NativeMemory.AllocZeroed((nuint)(header + MaxEvents * sizeof(VstMidiEvent)));
            _eventData = (VstMidiEvent*)((byte*)_events + header);
            for (var i = 0; i < MaxEvents; i++) ((IntPtr*)((byte*)_events + 16))[i] = (IntPtr)(_eventData + i);

            var main = entryPoint;
            if (main == IntPtr.Zero && !NativeLibrary.TryGetExport(_library, "VSTPluginMain", out main) && !NativeLibrary.TryGetExport(_library, "main", out main))
                throw new InvalidOperationException("Not a VST2 plug-in (no VSTPluginMain).");
            var entry = (delegate* unmanaged[Cdecl]<IntPtr, AEffect*>)main;
            lock (LoadGate)
            {
                _loading = this;
                entered = true;
                try { _effect = entry((IntPtr)(delegate* unmanaged[Cdecl]<AEffect*, int, int, IntPtr, IntPtr, float, IntPtr>)&HostCallback); }
                finally { _loading = null; }
            }
            if (_effect is null || _effect->magic != Magic) throw new InvalidOperationException("The plug-in did not start (bad VST2 entry).");
            var process = (_effect->flags & FlagCanReplacing) != 0 && _effect->processReplacing != IntPtr.Zero ? _effect->processReplacing : _effect->process;
            if (process == IntPtr.Zero) throw new InvalidOperationException("The plug-in does not support 32-bit float processing.");
            Instances[(IntPtr)_effect] = this;
            _dispatch = (delegate* unmanaged[Cdecl]<AEffect*, int, int, IntPtr, IntPtr, float, IntPtr>)_effect->dispatcher;
            _process = (delegate* unmanaged[Cdecl]<AEffect*, float**, float**, int, void>)process;
            IsInstrument = (_effect->flags & FlagIsSynth) != 0;

            Dispatch(EffOpen, 0, IntPtr.Zero, IntPtr.Zero, 0);
            opened = true;
            // The channel pointer arrays hold exactly as many channels as the plug-in declares (read after effOpen, where some
            // plug-ins settle their I/O), at least stereo: the plug-in indexes them up to numInputs / numOutputs. Past 128: refused.
            var declaredIn = _effect->numInputs;
            var declaredOut = _effect->numOutputs;
            if (declaredIn is < 0 or > MaxChannels || declaredOut is < 0 or > MaxChannels)
                throw new InvalidOperationException($"The plug-in declares {declaredIn} inputs and {declaredOut} outputs (at most {MaxChannels} are supported).");
            var ins = Math.Max(2, declaredIn);
            var outs = Math.Max(2, declaredOut);
            _inputBuffers = new float*[ins];
            _outputBuffers = new float*[outs];
            _inputs = (float**)NativeMemory.AllocZeroed((nuint)(ins * sizeof(float*)));
            _outputs = (float**)NativeMemory.AllocZeroed((nuint)(outs * sizeof(float*)));
            for (var c = 0; c < ins; c++) _inputs[c] = _inputBuffers[c] = (float*)NativeMemory.AllocZeroed((nuint)(maxBlock * sizeof(float)));
            for (var c = 0; c < outs; c++) _outputs[c] = _outputBuffers[c] = (float*)NativeMemory.AllocZeroed((nuint)(maxBlock * sizeof(float)));

            Dispatch(EffSetSampleRate, 0, IntPtr.Zero, IntPtr.Zero, (float)sampleRate);
            Dispatch(EffSetBlockSize, 0, maxBlock, IntPtr.Zero, 0);
            Dispatch(EffMainsChanged, 0, 1, IntPtr.Zero, 0);
            Dispatch(EffStartProcess, 0, IntPtr.Zero, IntPtr.Zero, 0);
        }
        catch
        {
            // Close what was opened, free what was allocated. The module is unloaded only if the plug-in's own code never ran:
            // once VSTPluginMain / effOpen ran it may have started threads (Dispose never unloads it either, for the same reason).
            if (opened) Dispatch(EffClose, 0, IntPtr.Zero, IntPtr.Zero, 0);
            if (_effect is not null) Instances.TryRemove((IntPtr)_effect, out _);
            if (_inputBuffers is not null) foreach (var b in _inputBuffers) NativeMemory.Free(b);
            if (_outputBuffers is not null) foreach (var b in _outputBuffers) NativeMemory.Free(b);
            NativeMemory.Free(_inputs); NativeMemory.Free(_outputs);
            NativeMemory.Free((void*)_events); NativeMemory.Free(_timeInfo);
            if (!entered && _library != IntPtr.Zero) NativeLibrary.Free(_library);
            throw;
        }
    }

    /// <summary>
    /// Device change (main thread, audio stopped): the standard suspend / resume cycle with the new rate and block size; the
    /// channel buffers are reallocated for the new block size. The plug-in keeps its settings.
    /// </summary>
    public void Reconfigure(double sampleRate, int maxBlock)
    {
        if (_disposed) return;
        maxBlock = Math.Clamp(maxBlock, 16, 8192);
        Dispatch(EffStopProcess, 0, IntPtr.Zero, IntPtr.Zero, 0);
        Dispatch(EffMainsChanged, 0, 0, IntPtr.Zero, 0);
        if (maxBlock != _maxBlock)
        {
            for (var c = 0; c < _inputBuffers.Length; c++)
            {
                NativeMemory.Free(_inputBuffers[c]);
                _inputs[c] = _inputBuffers[c] = (float*)NativeMemory.AllocZeroed((nuint)(maxBlock * sizeof(float)));
            }
            for (var c = 0; c < _outputBuffers.Length; c++)
            {
                NativeMemory.Free(_outputBuffers[c]);
                _outputs[c] = _outputBuffers[c] = (float*)NativeMemory.AllocZeroed((nuint)(maxBlock * sizeof(float)));
            }
        }
        _sampleRate = sampleRate;
        _maxBlock = maxBlock;
        Dispatch(EffSetSampleRate, 0, IntPtr.Zero, IntPtr.Zero, (float)sampleRate);
        Dispatch(EffSetBlockSize, 0, maxBlock, IntPtr.Zero, 0);
        Dispatch(EffMainsChanged, 0, 1, IntPtr.Zero, 0);
        Dispatch(EffStartProcess, 0, IntPtr.Zero, IntPtr.Zero, 0);
        _samplePos = 0;
    }

    private IntPtr Dispatch(int opcode, int index, IntPtr value, IntPtr ptr, float opt) => _dispatch(_effect, opcode, index, value, ptr, opt);

    public void Process(float[][] input, float[][] output, int frames, ReadOnlySpan<BlockMidi> midi, in TransportInfo transport)
    {
        if (_disposed || frames <= 0) return;
        frames = Math.Min(frames, _maxBlock);
        _midiOutCount = 0; _midiOutFrames = frames;
        var count = Math.Min(midi.Length, MaxEvents);
        if (count > 0)
        {
            for (var i = 0; i < count; i++)
            {
                ref var e = ref _eventData[i];
                e.type = 1; e.byteSize = sizeof(VstMidiEvent); e.deltaFrames = Math.Clamp(midi[i].Frame, 0, frames - 1);
                e.flags = 1; // realtime
                e.b0 = midi[i].Status; e.b1 = midi[i].Data1; e.b2 = midi[i].Data2; e.b3 = 0;
            }
            *(int*)_events = count;
            Dispatch(EffProcessEvents, 0, IntPtr.Zero, _events, 0);
        }
        _timeInfo->sampleRate = _sampleRate;
        _timeInfo->samplePos = _samplePos;
        _timeInfo->tempo = transport.Tempo;
        _timeInfo->ppqPos = transport.PpqPosition;
        var flags = (transport.Playing ? KVstTransportPlaying : 0) | KVstPpqPosValid | KVstTempoValid;
        if (transport.Playing != _wasPlaying) { flags |= KVstTransportChanged; _wasPlaying = transport.Playing; }
        var meter = transport.Meter;
        if (meter.IsValid)
        {
            // The song's real meter and bar start (3/4, 6/8, odd meters), so arpeggiators, synced LFOs and gates stay on the bar.
            _timeInfo->timeSigNumerator = meter.Numerator; _timeInfo->timeSigDenominator = meter.Denominator;
            _timeInfo->barStartPos = meter.BarStartPpq;
            flags |= KVstTimeSigValid | KVstBarsValid;
        }
        else { _timeInfo->timeSigNumerator = 4; _timeInfo->timeSigDenominator = 4; _timeInfo->barStartPos = 0; }   // unknown: flags say so
        _timeInfo->flags = flags;
        _samplePos += frames;

        for (var c = 0; c < _inputBuffers.Length; c++)
        {
            var dst = new Span<float>(_inputBuffers[c], frames);
            if (c < input.Length) input[c].AsSpan(0, frames).CopyTo(dst); else dst.Clear();
        }
        for (var c = 0; c < _outputBuffers.Length; c++) new Span<float>(_outputBuffers[c], frames).Clear();   // the accumulating process adds into these
        _process(_effect, _inputs, _outputs, frames);
        for (var c = 0; c < output.Length; c++)
            new ReadOnlySpan<float>(_outputBuffers[Math.Min(c, _outputBuffers.Length - 1)], frames).CopyTo(output[c]);
    }

    public byte[]? GetState()
    {
        if ((_effect->flags & FlagProgramChunks) == 0) return GetParameterListState();
        IntPtr data;
        var size = (long)Dispatch(EffGetChunk, 0, IntPtr.Zero, (IntPtr)(&data), 0);
        if (size <= 0 || data == IntPtr.Zero) return null;
        TabForge.Audio.Contracts.PluginStateLimits.Check(size);
        var bytes = new byte[size];
        Marshal.Copy(data, bytes, 0, (int)size);
        return bytes;
    }

    public void SetState(byte[] state)
    {
        if (state.Length == 0) return;
        if ((_effect->flags & FlagProgramChunks) == 0) { TrySetParameterListState(state); return; }
        fixed (byte* p = state) Dispatch(EffSetChunk, 0, state.Length, (IntPtr)p, 0);    }

    public (int Width, int Height)? OpenEditor(IntPtr parent)
    {
        if (!HasEditor || _editorOpen) return null;
        ERect* rect = null;
        Dispatch(EffEditGetRect, 0, IntPtr.Zero, (IntPtr)(&rect), 0);
        Dispatch(EffEditOpen, 0, IntPtr.Zero, parent, 0);
        _editorOpen = true;
        // Many plug-ins (e.g. ReaEQ) only know their real size once the editor is open: ask again.
        ERect* opened = null;
        Dispatch(EffEditGetRect, 0, IntPtr.Zero, (IntPtr)(&opened), 0);
        if (opened is not null && opened->right - opened->left > 0) rect = opened;
        return rect is null ? (400, 300) : (Math.Max(100, rect->right - rect->left), Math.Max(60, rect->bottom - rect->top));
    }

    public void CloseEditor()
    {
        if (!_editorOpen) return;
        _editorOpen = false;
        Dispatch(EffEditClose, 0, IntPtr.Zero, IntPtr.Zero, 0);
    }

    public void EditorIdle()
    {
        if (_editorOpen) Dispatch(EffEditIdle, 0, IntPtr.Zero, IntPtr.Zero, 0);
    }

    /// <summary>Resize request from the plug-in (audioMasterSizeWindow).</summary>
    public event Action<int, int>? ResizeRequested;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Audit: every native allocation in the constructor (time info, event list, channel pointer arrays + buffers)
        // is freed here; the constructor's catch frees the same set on failure (NativeMemory.Free(null) is a no-op).
        // Instances is removed in both paths. AskString/Programs above guard on _disposed so a late query cannot touch the closed effect.
        CloseEditor();
        // The module itself is deliberately never FreeLibrary'd (C1, by design): an unload on a thread the plug-in still
        // owns can crash the host. One handle stays mapped per distinct DLL until the process ends; reloads reuse it.
        Dispatch(EffStopProcess, 0, IntPtr.Zero, IntPtr.Zero, 0);
        Dispatch(EffMainsChanged, 0, 0, IntPtr.Zero, 0);
        Dispatch(EffClose, 0, IntPtr.Zero, IntPtr.Zero, 0);
        Instances.TryRemove((IntPtr)_effect, out _);
        foreach (var b in _inputBuffers) NativeMemory.Free(b);
        foreach (var b in _outputBuffers) NativeMemory.Free(b);
        NativeMemory.Free(_inputs); NativeMemory.Free(_outputs);
        NativeMemory.Free((void*)_events); NativeMemory.Free(_timeInfo);
        // The DLL is intentionally not unloaded: many plug-ins crash when unloaded while their threads still run.
        _ = _library; _ = _nameBuffer;
    }
}
