using System.Diagnostics;
using NAudio.Wave;
using TabForge.Audio;
using TabForge.Audio.Contracts;
using TabForge.Models;
using TabForge.Playback;
using TabForge.Services.Media;
using TabForge.Services.Settings;

namespace TabForge.Rendering;

// Owns: one File > Render run (engine routing force, render through the engine, MP3 encode, restore).
// Does not own: the render plan (RenderSpecBuilder) or the readiness bookkeeping (ChainReadiness).
// Tests: RenderParityTests.

public sealed class RenderRequest
{
    public required SongProject Project { get; init; }
    public required PluginSettings Plugins { get; init; }
    public int MasterPercent { get; init; } = 100;
    /// <summary>The rendered song's media context: its linked audio clips are judged with it (null: no document, nothing remote).</summary>
    public MediaContext? Media { get; init; }
    public required RenderSettings Settings { get; init; }
    public required ScoreTimeline Timeline { get; init; }
    public double StartMs, EndMs;
    /// <summary>Final master file (null = none) and stem files; the extension is .wav or .mp3 (MP3 is encoded from a temporary WAV).</summary>
    public string? MasterFile { get; init; }
    public IReadOnlyDictionary<TrackModel, string> Stems { get; init; } = new Dictionary<TrackModel, string>();
    /// <summary>Called on the UI thread when the render is over: re-sync the engine and re-send the programs.</summary>
    public Action? Restore { get; init; }
    /// <summary>
    /// Asked (with "name (reason)" entries) when some plug-ins did not load; true = render anyway without them.
    /// Null: a render with missing plug-ins is refused.
    /// </summary>
    public Func<IReadOnlyList<string>, Task<bool>>? ConfirmIncomplete { get; init; }
}

/// <summary>Runs one File > Render: forces engine routing, renders through the engine, encodes MP3, restores everything.</summary>
public static class RenderJob
{
    private static readonly TimeSpan ChainReadyTimeout = TimeSpan.FromSeconds(60);
    /// <summary>MP3 needs Media Foundation's encoder (missing on N editions and some LTSC installs).</summary>
    public static bool Mp3Available() => TabForge.Platform.SystemAudio.Mp3.IsAvailable();

    /// <summary>
    /// This job's private temp locations: one full-entropy id (a whole GUID, never truncated) names the MP3 scratch
    /// folder, the engine event file and the staging files, so another local user cannot predict and squat them.
    /// </summary>
    internal static (string Temp, string EventFile, string JobId) TempPaths(bool mp3)
    {
        var jobId = Guid.NewGuid().ToString("N");
        var temp = mp3 ? Path.Combine(Path.GetTempPath(), "TabForge-render-" + jobId) : "";
        var eventFile = Path.Combine(Path.GetTempPath(), "TabForge-" + jobId + ".tfrender");
        return (temp, eventFile, jobId);
    }

    public static async Task<RenderResult> RunAsync(RenderRequest r, IProgress<RenderProgressInfo>? progress, CancellationToken cancel, AudioEngineClient engine)
    {
        var s = r.Settings;
        var mp3 = s.Format == 3;
        var mixer = engine.Mixer;
        var previousPlayAll = mixer.PlayAllThroughEngine;
        var previousSoundNone = mixer.SoundNone;
        var (temp, eventFile, jobId) = TempPaths(mp3);
        var succeeded = false;
        var files = new StagedOutputs(jobId, mp3, temp);
        var published = new List<string>();   // files this job already renamed into place
        try
        {
            await PrepareEngineAsync(r, engine, cancel);

            var rate = engine.Output?.Rate ?? r.Plugins.SampleRate;
            if (rate <= 0) rate = 48000;
            long start = RenderSpecBuilder.ToFrames(r.StartMs, rate), end = RenderSpecBuilder.ToFrames(r.EndMs, rate);
            if (end <= start) throw new RenderException("The render range is empty.");

            if (mp3) Directory.CreateDirectory(temp);
            var spec = BuildSpec(r, engine, files, eventFile, start, end, rate);

            engine.Rendering = true;
            RenderResult result;
            try { result = await engine.RenderAsync(spec, progress, cancel); }
            finally { engine.Rendering = false; }

            if (mp3) await EncodeMp3Async(r, files, cancel);
            // Publish: atomic rename, never overwriting; a name taken meanwhile gets the next free "(n)".
            foreach (var (final, stage) in files.Staged) { cancel.ThrowIfCancellationRequested(); published.Add(RenderStaging.Publish(stage, final)); files.Owned.Remove(stage); }
            succeeded = true;
            return result;
        }
        catch (OperationCanceledException) { throw new RenderException("Render cancelled.", cancelled: true); }
        finally
        {
            engine.Rendering = false;
            mixer.PlayAllThroughEngine = previousPlayAll;
            mixer.SoundNone = previousSoundNone;
            try { r.Restore?.Invoke(); } catch (Exception) { Services.Log.Trace.Error(Services.Log.Trace.Engine, "render: restore engine state: failed"); }
            try { ResendPrograms(r, engine); } catch (Exception) { Services.Log.Trace.Error(Services.Log.Trace.Engine, "render: resend programs: failed"); }
            if (!succeeded)
            {
                // Cancelled or failed: delete only what this job created (its staging files and anything it already published),
                // never a planned final path that might belong to someone else.
                foreach (var p in files.Owned.Concat(published)) try { File.Delete(p); } catch (Exception) { } // swallow: cleanup of files this job created; leftovers go to the temp sweep.
            }
            try { File.Delete(eventFile); } catch (Exception) { } // swallow: cleanup of files this job created; leftovers go to the temp sweep.
            if (temp.Length > 0) try { Directory.Delete(temp, true); } catch (Exception) { } // swallow: cleanup of files this job created; leftovers go to the temp sweep.
        }
    }

    /// <summary>The staging files of one render: every output is created next to its final path (or as a WAV in the temp folder for MP3) and only published on success.</summary>
    private sealed class StagedOutputs
    {
        private readonly string _jobId; private readonly bool _mp3; private readonly string _temp;
        public readonly List<string> Owned = new();   // staging files created by this job
        public readonly Dictionary<string, string> Staged = new(StringComparer.OrdinalIgnoreCase);   // final path -> owned staging file
        public StagedOutputs(string jobId, bool mp3, string temp) { _jobId = jobId; _mp3 = mp3; _temp = temp; }

        public string Stage(string final)
        {
            var path = RenderStaging.TempPath(final, _jobId);
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }   // exclusive: the job owns it from here
            Owned.Add(path); Staged[final] = path;
            return path;
        }

        public string Target(string final) => _mp3 ? Path.Combine(_temp, Path.GetFileNameWithoutExtension(final) + ".wav") : Stage(final);
    }

    /// <summary>Every track through the engine and every chain loaded: waits for the engine to acknowledge the chains, and asks before rendering with plug-ins that did not load.</summary>
    private static async Task PrepareEngineAsync(RenderRequest r, AudioEngineClient engine, CancellationToken cancel)
    {
        var mixer = engine.Mixer;
        // Every track through the engine (its General MIDI synth or plug-ins), whatever the playback routing is.
        // Sound engine None renders silent GM tracks too: only VST instruments, audio and external MIDI sound.
        mixer.PlayAllThroughEngine = true;
        mixer.SoundNone = TabForge.Services.SoundFont.SoundEngines.Resolve(r.Plugins.SoundEngine) == TabForge.Services.SoundFont.SoundEngines.None;
        // The engine's clip sync never waits for the file system (a path still being resolved is left out until it resolves, and a render in
        // progress ignores that late refresh): classify every linked clip now so the render cannot miss one.
        MediaAccess.ResolveNow(r.Project.Tracks.SelectMany(t => t.AudioClips), r.Media);
        // Explicit readiness: every chain requested by the routing must acknowledge that request's generation.
        EngineSongSync.Apply(r.Project, engine, r.Plugins, r.MasterPercent, media: r.Media, liveSolo: false);   // a render never follows the live input's solo
        var readiness = new ChainReadiness(engine.RequestedChains);
        foreach (var a in engine.LastAcknowledgements) readiness.Acknowledge(a);   // no UI-thread yield since Apply: nothing can be missed
        void Ack(ChainAck a) => readiness.Acknowledge(a);
        engine.ChainAcknowledged += Ack;
        try
        {
            var wait = Stopwatch.StartNew();
            while (!readiness.IsReady && engine.IsRunning && wait.Elapsed < ChainReadyTimeout && !cancel.IsCancellationRequested)
                await Task.Delay(20);
    }
    finally { engine.ChainAcknowledged -= Ack; }
    cancel.ThrowIfCancellationRequested();
    if (!engine.IsRunning) throw new RenderException("The audio engine could not be started (see Settings > Audio & Plug-ins).");
    if (!readiness.IsReady)
    {
        var names = readiness.MissingSlots.Select(s => r.Project.Tracks.FirstOrDefault(t => engine.SlotOf(t) == s)?.Name ?? $"mix bus (slot {s})");
        throw new RenderException($"The audio engine did not confirm these chains within {ChainReadyTimeout.TotalSeconds:0} s: {string.Join(", ", names)}. Nothing was rendered.");
    }
    if (readiness.Problems.Count > 0)
    {
        var problems = readiness.ProblemDescriptions;
        if (r.ConfirmIncomplete is null || !await r.ConfirmIncomplete(problems))
            throw new RenderException("Render cancelled: plug-ins not loaded: " + string.Join(", ", problems), cancelled: r.ConfirmIncomplete is not null);
    }
    if (r.Project.Tracks.Any(t => engine.SlotOf(t) < 0)) throw new RenderException("Not every track could be given an engine slot; nothing was rendered.");
    cancel.ThrowIfCancellationRequested();
    }

    private static RenderSpec BuildSpec(RenderRequest r, AudioEngineClient engine, StagedOutputs files, string eventFile, long start, long end, int rate)
    {
        var s = r.Settings;
        var mp3 = s.Format == 3;
        var stems = r.Stems.ToDictionary(k => k.Key, k => files.Target(k.Value));
        var spec = RenderSpecBuilder.Build(r.Project, r.Timeline, engine, r.MasterPercent, start, end, s, r.MasterFile is null ? "" : files.Target(r.MasterFile), stems, eventFile, rate);
        if (mp3 && spec.SampleRate is not (44100 or 48000)) spec.SampleRate = rate is 44100 or 48000 ? 0 : 48000;
        RenderEventFile.Write(eventFile, RenderSpecBuilder.Events(r.Timeline, r.Project, engine, rate, start, end));
        return spec;
    }

    private static async Task EncodeMp3Async(RenderRequest r, StagedOutputs files, CancellationToken cancel)
    {
        var s = r.Settings;
        var pairs = new List<(string Wav, string Mp3)>();
        if (r.MasterFile is not null) pairs.Add((files.Target(r.MasterFile), r.MasterFile));
        foreach (var kv in r.Stems) pairs.Add((files.Target(kv.Value), kv.Value));
        await Task.Run(() =>
        {
            foreach (var (wav, target) in pairs)
            {
                cancel.ThrowIfCancellationRequested();
                var stage = files.Stage(target);
                using var reader = new WaveFileReader(wav);
                TabForge.Platform.SystemAudio.Mp3.Encode(reader.ToSampleProvider().ToWaveProvider16(), stage, s.Mp3Kbps * 1000);
            }
        });
    }


    /// <summary>The engine's General MIDI synths were driven by the render: give them their programs, volumes and pans again.</summary>
    private static void ResendPrograms(RenderRequest r, AudioEngineClient engine)
    {
        if (!engine.IsRunning) return;
        try
        {
            foreach (var e in r.Timeline.ChannelSetup)
            {
                if (e.TrackIndex < 0 || e.TrackIndex >= r.Project.Tracks.Count) continue;
                var slot = engine.SlotOf(r.Project.Tracks[e.TrackIndex]);
                if (slot < 0) continue;
                engine.Write(new TimedMidi { Timestamp = Stopwatch.GetTimestamp(), Slot = slot, Status = (byte)e.Status, Data1 = (byte)e.Data1, Data2 = (byte)e.Data2 });
            }
        }
        catch (Exception) { /* best effort */ } // swallow: per-event MIDI feed on the render path; a full buffer is expected under load.
    }
}
