using TabForge.Audio.Contracts.Midi;
using TabForge.AudioEngine.Mixing;
using TabForge.AudioEngine.Output;
using TabForge.AudioEngine.Plugins;

namespace TabForge.AudioEngine;

// Owns: the headless engine harness driving the real engine code in-process (no pipe, no sound card).

public static partial class EngineHost
{
    /// <summary>
    /// Headless engine harness: drives the real engine code (Configure, chain building, clips, retirement) in the calling
    /// process, with no pipe and no sound card. Configure it with the <see cref="AudioOutputFactory.Null"/> driver; with device
    /// <see cref="AudioOutputFactory.NullManual"/> the test runs the audio callback itself through <see cref="Pump"/>. Events the
    /// engine would send to TabForge are dropped (there is no pipe). Call the methods from one thread (it plays the engine's
    /// main thread; <see cref="Attach"/> marks it); never inside a real engine process.
    /// </summary>
    public static class Headless
    {
        /// <summary>The session main-thread queue and log the harness drives (for building plug-ins by hand, e.g. the managed test effect).</summary>
        public static EngineThreads Threads => _session.Threads;

        public static bool Attached => _session.PluginFactory is not null || (_shared is not null && _pipe is null);

        /// <summary>Attaches with a test plug-in factory: the real VST loaders are not used.</summary>
        /// <param name="factory">Creates each plug-in of a chain (spec, sample rate, max block).</param>
        public static void Attach(SharedBlock shared, Func<PluginSpec, double, int, IPluginInstance> factory) => AttachCore(shared, factory);

        /// <summary>
        /// Headless harness with the real plug-in loaders (the same spec → route → VST3 / 32-bit helper path as the engine), for
        /// end-to-end tests. No test factory: every chain slot is created exactly as the engine would create it.
        /// </summary>
        internal static void AttachReal(SharedBlock shared) => AttachCore(shared, null);

        private static void AttachCore(SharedBlock shared, Func<PluginSpec, double, int, IPluginInstance>? factory)
        {
            if (_pipe is not null) throw new InvalidOperationException("The headless harness cannot run inside an engine process.");
            if (_shared is not null) throw new InvalidOperationException("The headless harness is already attached.");
            Threads.MarkMainThread();
            _shared = shared;
            _session.PluginFactory = factory;
            _session.SampleRate = 48000;
            _session.Config = new EngineConfig(AudioOutputFactory.Null, AudioOutputFactory.NullManual, 48000, 256, false);
        }

        public static void Configure(EngineConfig config) => _session.Configure(config);
        public static void LoadChain(int slot, string track, bool useMidiSynth, List<PluginSpec> specs) => _session.LoadChain(slot, track, useMidiSynth, specs);
        public static void SetTrackMix(int slot, int volume, int pan) => _session.SetTrackMix(slot, volume, pan);
        public static void RemoveChain(int slot) => _session.RemoveChain(slot);
        public static void SetClips(int slot, List<ClipSpec> clips, int owner = 0) => _session.StoreClips(slot, clips, owner);

        /// <summary>Song transport: playing from <paramref name="songSec"/> now.</summary>
        public static void SetPlaying(bool playing, double songSec)
        {
            _session.Transport.SetTempo(120);
            _session.Transport.SetPosition(playing, songSec, Stopwatch.GetTimestamp());
            _session.NudgeDisk();
        }

        /// <summary>Song transport of one owner: playing from <paramref name="songSec"/> now.</summary>
        public static void SetPlaying(int owner, bool playing, double songSec)
        {
            _session.Transports[owner].SetPosition(playing, songSec, Stopwatch.GetTimestamp());
            _session.NudgeDisk();
        }

        /// <summary>The engine main loop's housekeeping: posted work (and VST2 host notifications) and the retire queue.</summary>
        public static int Collect()
        {
            Threads.RunPending();
            return _session.Retired.Collect();
        }

        /// <summary>The idle main loop's longest sleep now (see <see cref="EngineSession.QuietWaitMs"/>).</summary>
        public static int QuietWaitMs => _session.QuietWaitMs();

        /// <summary>Whether the session holds the 1 ms timer resolution now.</summary>
        public static bool TimerHeld => _session.TimerHeld;

        /// <summary>Re-judges the 1 ms timer need as the main loop does after work and on idle turns; returns whether it is held.</summary>
        public static bool UpdateTimerNeed()
        {
            _session.UpdateTimerNeed();
            return _session.TimerHeld;
        }

        /// <summary>The idle turn's output park check (see <see cref="EngineSession.ParkOutputIfIdle"/>); returns whether the output is parked.</summary>
        public static bool ParkIfIdle()
        {
            _session.ParkOutputIfIdle();
            return _session.OutputParked;
        }

        /// <summary>How long the output must stay silent before it parks (the engine's default is 30 s); Detach restores the default.</summary>
        public static void SetParkAfterMs(int ms) => _session.ParkAfterMs = ms;

        public static bool OutputParked => _session.OutputParked;

        public static void SetMidiLogWatch(int slot, bool watch) => _session.SetMidiLogWatch(slot, watch);

        /// <summary>The main loop's non-finite-output check: sends (here: drops) one PluginMisbehaved per newly caught plug-in; returns how many.</summary>
        public static int ReportMisbehaving() => _session.ReportMisbehaving();

        /// <summary>The engine's song transport (position, tempo, bar map), as the command reader thread writes it.</summary>
        public static Mixing.SongTransport SongTransport => _session.Transport;

        /// <summary>Feeds one command frame through the engine's reader-side parser; false when it was dropped as malformed.</summary>
        public static bool Command(EngineCommand type, Action<BinaryWriter> payload)
        {
            using var body = new MemoryStream();
            using (var w = new BinaryWriter(body, System.Text.Encoding.UTF8, leaveOpen: true)) payload(w);
            body.Position = 0;
            using var r = new BinaryReader(body);
            return HandleFrame((byte)type, r);
        }

        public static NullOutput? Output => _session.Player as NullOutput;
        public static MixEngine? Mix => _session.Mix;

        /// <summary>The master output tap (a test sets its Sink; the SetMasterTap command switches it).</summary>
        public static MasterTap Tap => _session.Tap;
        public static int SampleRate => _session.SampleRate;
        public static TrackChain? ChainAt(int slot) => _session.Loaded.GetValueOrDefault(slot);
        public static int Retiring => _session.Retired.Count;

        /// <summary>Manual null output: runs <paramref name="blocks"/> audio callbacks on the calling thread.</summary>
        public static int Pump(int blocks) => Output?.Pump(blocks) ?? 0;

        /// <summary>Stops the output, disposes every chain and plug-in, and forgets all engine state (the SharedBlock stays the caller's).</summary>
        public static void Detach()
        {
            var s = _session;
            try { s.StopOutput(); } catch (Exception ex) { Log.Write($"headless: stop: {ex.Message}"); }
            foreach (var chain in s.Loaded.Values) { try { chain.Dispose(); } catch (Exception ex) { Log.Write($"dispose failed: {ex.Message}"); } }
            foreach (var parked in s.Parked.Values) foreach (var p in parked.Values) { try { p.Dispose(); } catch (Exception ex) { Log.Write($"dispose failed: {ex.Message}"); } }
            s.Retired.DisposeAll();
            s.Loaded.Clear(); s.Parked.Clear(); s.Requested.Clear(); s.ChainGeneration.Clear(); s.Mixes.Clear(); s.ClipSpecs.Clear(); s.ClipOwners.Clear(); s.Arms.Clear();
            s.Unmonitored.Clear(); s.Routes.Clear(); s.MidiProcs.Clear(); s.GraphDest.Clear(); s.Sidechains.Clear(); s.Forwards.Clear(); s.Wirings.Clear(); s.LogWatch.Clear();
            s.Mix = null;
            foreach (var t in s.Transports) { t.SetPosition(false, 0, 0); t.SetTempo(120); t.SetMap(Array.Empty<TransportBar>()); }
            s.NudgeDisk();
            s.UpdateTimerNeed();   // the nudge took the 1 ms resolution; nothing is left that needs it
            _shared = null;
            s.PluginFactory = null;
            s.SampleRate = 48000;
            s.ParkAfterMs = 30_000;
            s.Config = new EngineConfig(AudioOutputFactory.WasapiShared, "", 48000, 256, false);
        }
    }
}
