using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using TabForge.Audio.Contracts;
using TabForge.Audio.Contracts.Midi;
using TabForge.AudioEngine;
using TabForge.AudioEngine.Editors;
using TabForge.AudioEngine.Output;
using Xunit;
using EH = TabForge.AudioEngine.EngineHost.Headless;

namespace TabForge.Avalonia.Tests;

// Owns: the idle engine's pacing: how long its main loop may sleep (and what keeps it short), that the quiet pump wakes at once on posted
//   work or a second handle, and that the 1 ms timer resolution is held only while something needs it.
// Does not own: the work each loop turn does (EngineHost) or the timer's reference counting (NativeTimer).
// Tests: EngineSession.QuietWaitMs / UpdateTimerNeed, EditorWindows.PumpOnce.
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
}
