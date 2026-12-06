using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using TabForge.Audio.Contracts;
using TabForge.Audio.Contracts.Midi;
using TabForge.AudioEngine;
using TabForge.AudioEngine.Editors;
using TabForge.AudioEngine.Output;
using TabForge.Services.Settings;
using Xunit;
using EH = TabForge.AudioEngine.EngineHost.Headless;

namespace TabForge.Avalonia.Tests;

// Owns: the idle engine's pacing: how long its main loop may sleep (and what keeps it short), that the quiet pump wakes at once on posted
//   work or a second handle, that the 1 ms timer resolution is held only while something needs it, and that a silent output in the
//   background parks (when the user allows it) and wakes on the next MIDI write or command.
// Does not own: the work each loop turn does (EngineHost) or the timer's reference counting (NativeTimer).
// Tests: EngineSession.QuietWaitMs / UpdateTimerNeed / ParkOutputIfIdle / UnparkOutput, EditorWindows.PumpOnce, SharedBlock.ClaimParkedWake.
[Collection("EngineHeadless")]
public class EngineIdlePacingTests
{
    [Fact]
    public void AnIdleEngineSleepsLongAndHoldsNoFineTimerUntilSomethingNeedsIt()
    {
        using var shared = SharedBlock.Create($"tf-idle-{Guid.NewGuid():N}");
        EH.Attach(shared, (_, _, _) => throw new InvalidOperationException("this test loads no plug-in"));
        try
        {
            EH.Configure(new EngineConfig(AudioOutputFactory.Null, AudioOutputFactory.NullManual, 48000, 256, false));
            EH.Tap.Enable(false, 48000);
            EH.LoadChain(0, "track", false, new List<PluginSpec>());
            EH.Collect();
            Assert.True(EH.QuietWaitMs >= 250);
            Assert.False(EH.UpdateTimerNeed());

            EH.SetPlaying(true, 0);
            Assert.True(EH.TimerHeld);   // taken on the transport command itself, before the main loop runs
            Assert.Equal(33, EH.QuietWaitMs);
            Assert.True(EH.UpdateTimerNeed());
            EH.SetPlaying(false, 0);
            Assert.False(EH.UpdateTimerNeed());

            EH.SetMidiLogWatch(0, true);
            Assert.Equal(50, EH.QuietWaitMs);
            Assert.True(EH.UpdateTimerNeed());
            EH.SetMidiLogWatch(0, false);
            Assert.False(EH.UpdateTimerNeed());

            EH.Tap.Enable(true, 48000);
            Assert.True(EH.UpdateTimerNeed());
            EH.Tap.Enable(false, 48000);
            Assert.False(EH.UpdateTimerNeed());
        }
        finally { EH.Detach(); }
        Assert.False(EH.TimerHeld);
    }

    [Fact]
    public void TheQuietPumpWakesAtOnceOnPostedWorkOrTheSecondHandle()
    {
        if (!OperatingSystem.IsWindows()) return;
        var editors = new EditorWindows(new EngineLogWriter());
        using var main = new AutoResetEvent(false);
        using var other = new ManualResetEvent(true);
        editors.SetMainWake(main.SafeWaitHandle.DangerousGetHandle());
        var last = Stopwatch.GetTimestamp();
        var watch = Stopwatch.StartNew();
        Assert.True(editors.PumpOnce(ref last, null, 30_000, other.SafeWaitHandle.DangerousGetHandle()));
        other.Reset();
        main.Set();
        Assert.True(editors.PumpOnce(ref last, null, 30_000, other.SafeWaitHandle.DangerousGetHandle()));
        Assert.True(watch.ElapsedMilliseconds < 10_000, $"the pump slept {watch.ElapsedMilliseconds} ms although it was woken");
    }

    private const int ParkMs = 100;   // 4800 frames at 48 kHz: 19 blocks of 256

    /// <summary>A headless engine with one tone instrument, allowed to park after <see cref="ParkMs"/>, in the background, warmed up by one note.</summary>
    private static Tone StartParkable(SharedBlock shared)
    {
        var tone = new Tone();
        EH.Attach(shared, (_, _, _) => tone);
        EH.Configure(new EngineConfig(AudioOutputFactory.Null, AudioOutputFactory.NullManual, 48000, 256, false));
        EH.LoadChain(0, "t", false, new List<PluginSpec> { new("tone", "VST2", true, true, 100, null, Id: "i", LocationTrusted: true) });
        EH.Collect();
        EH.SetParkAfterMs(ParkMs);
        shared.ParkWhenIdle = true;
        shared.UiInBackground = true;
        Note(shared, 0x90); EH.Pump(4); Note(shared, 0x80); EH.Pump(4);
        return tone;
    }

    private static void Note(SharedBlock shared, byte status) =>
        Assert.True(shared.TryWrite(new TimedMidi { Timestamp = Stopwatch.GetTimestamp() - Stopwatch.Frequency, Slot = 0, Status = status, Data1 = 60, Data2 = 100 }));

    [Fact]
    public void ASilentOutputInTheBackgroundParksAndTheNextNoteWakesItAndSounds()
    {
        using var shared = SharedBlock.Create($"tf-park-{Guid.NewGuid():N}");
        var tone = StartParkable(shared);
        try
        {
            Assert.False(EH.ParkIfIdle());   // 4 silent blocks: not yet 100 ms
            EH.Pump(20);
            Assert.True(EH.ParkIfIdle());
            Assert.Equal(NAudio.Wave.PlaybackState.Stopped, EH.Output!.PlaybackState);
            Assert.Equal(0, EH.Pump(1));

            // The UI's write path: the note goes into the ring, exactly one writer claims the wake and sends the Wake command.
            var heard = tone.NotesOn;
            Note(shared, 0x90);
            Assert.True(shared.ClaimParkedWake());
            Assert.False(shared.ClaimParkedWake());
            Assert.True(EH.Command(EngineCommand.Wake, _ => { }));
            EH.Collect();
            Assert.False(EH.OutputParked);
            Assert.Equal(NAudio.Wave.PlaybackState.Playing, EH.Output!.PlaybackState);

            // The mix callback itself, as the engine's other allocation tests measure it (the null output's NAudio byte wrapper is not ours).
            var block = new float[512];
            var before = GC.GetAllocatedBytesForCurrentThread();
            EH.Mix!.Read(block, 0, block.Length);
            EH.Mix!.Read(block, 0, block.Length);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);
            Assert.Equal(1, EH.Pump(1));
            Assert.Equal(heard + 1, tone.NotesOn);
            Assert.Equal(0, EH.Mix!.QuietFrames);   // the note was heard
        }
        finally { EH.Detach(); }
    }

    [Fact]
    public void APingKeepsTheOutputParkedAndAnyOtherCommandWakesIt()
    {
        using var shared = SharedBlock.Create($"tf-park-{Guid.NewGuid():N}");
        StartParkable(shared);
        try
        {
            EH.Pump(20);
            Assert.True(EH.ParkIfIdle());
            Assert.True(EH.Command(EngineCommand.Ping, new PingMessage(1).Write));
            EH.Collect();
            Assert.True(EH.OutputParked);
            Assert.True(EH.Command(EngineCommand.SetLiveLimiter, new SetLiveLimiterMessage(false).Write));
            EH.Collect();
            Assert.False(EH.OutputParked);
            Assert.Equal(1, EH.Pump(1));
        }
        finally { EH.Detach(); }
    }

    [Fact]
    public void TheOutputNeverParksWhenSwitchedOffInTheForegroundWhilePlayingOrWithMidiWaiting()
    {
        using var shared = SharedBlock.Create($"tf-park-{Guid.NewGuid():N}");
        StartParkable(shared);
        try
        {
            EH.Pump(20);
            shared.ParkWhenIdle = false;
            Assert.False(EH.ParkIfIdle());
            shared.ParkWhenIdle = true;
            shared.UiInBackground = false;
            Assert.False(EH.ParkIfIdle());
            shared.UiInBackground = true;
            EH.SetPlaying(true, 0);
            Assert.False(EH.ParkIfIdle());
            EH.SetPlaying(false, 0);
            Note(shared, 0x80);   // still in the ring: the audio thread has not read it
            Assert.False(EH.ParkIfIdle());
            Assert.Equal(0, shared.StreamParked);
            Assert.Equal(NAudio.Wave.PlaybackState.Playing, EH.Output!.PlaybackState);
        }
        finally { EH.Detach(); }
    }

    [Fact]
    public void ParkingTheOutputIsOffByDefault() => Assert.False(new PluginSettings().ReleaseDeviceWhenIdle);

    /// <summary>An instrument that sounds a constant level while a note is held, and counts the note-ons it got (allocation-free).</summary>
    private sealed class Tone : IPluginInstance
    {
        private bool _on;
        public int NotesOn;
        public string Path => "tone";
        public bool IsInstrument => true;
        public bool HasEditor => false;
        public int LatencySamples => 0;

        public void Process(float[][] input, float[][] output, int frames, ReadOnlySpan<BlockMidi> midi, in TransportInfo transport)
        {
            foreach (var e in midi)
            {
                if ((e.Status & 0xF0) == 0x90 && e.Data2 > 0) { _on = true; NotesOn++; }
                else if ((e.Status & 0xF0) == 0x80) _on = false;
            }
            foreach (var channel in output) Array.Fill(channel, _on ? 0.25f : 0f, 0, frames);
        }

        public byte[]? GetState() => null;
        public void SetState(byte[] state) { }
        public (int Width, int Height)? OpenEditor(IntPtr parent) => null;
        public void CloseEditor() { }
        public void EditorIdle() { }
        public void Dispose() { }
    }
}
