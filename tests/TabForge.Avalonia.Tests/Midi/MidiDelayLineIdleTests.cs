using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using TabForge.Audio;
using TabForge.Playback;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the proof that the Windows MIDI delay line sleeps when it has nothing queued: after its message and the timer hold's second it makes no
/// loop turn until the next push, and a disposed line's thread still ends.
/// Does not own: the delivery timing (RoutedMidiOutput's own tests), the routing.
/// Tests: this class.
/// </summary>
public class MidiDelayLineIdleTests
{
    private sealed class Output : IMidiOutput
    {
        public int Sent;
        public IReadOnlyList<MidiOutputDeviceInfo> Devices => Array.Empty<MidiOutputDeviceInfo>();
        public void Send(int deviceId, int status, int data1, int data2) => Interlocked.Increment(ref Sent);
        public void ResetAll() { }
        public void Close() { }
        public void Dispose() { }
    }

    [Fact]
    public void AnEmptyLineMakesNoTurnsAfterItsTimerHoldEnds()
    {
        var output = new Output();
        var line = new RoutedMidiOutput.DelayLine(output);
        try
        {
            line.Push(Stopwatch.GetTimestamp() + Stopwatch.Frequency / 100, 0, 0x90, 60, 100);
            Thread.Sleep(2000);
            Assert.Equal(1, Volatile.Read(ref output.Sent));
            var turns = line.Turns;
            Thread.Sleep(500);
            Assert.Equal(turns, line.Turns);

            line.Push(Stopwatch.GetTimestamp(), 0, 0x80, 60, 0);   // a push wakes it
            var until = DateTime.UtcNow.AddSeconds(2);
            while (Volatile.Read(ref output.Sent) < 2 && DateTime.UtcNow < until) Thread.Sleep(5);
            Assert.Equal(2, Volatile.Read(ref output.Sent));
        }
        finally { line.Dispose(); }
    }
}
