using System;
using System.IO;
using System.Linq;
using TabForge.Audio.Contracts.Midi;
using TabForge.AudioEngine.Synth;
using TabForge.Services.SoundFont;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the proof that two GmSynth instances (two engine sessions) share no mutable state: notes and program changes sent to one never reach the other.
/// Does not own: the synth's sound level (AudioSmokeTests).
/// Tests: GmSynth.
/// </summary>
public class GmSynthInstanceTests
{
    private const int Rate = 44100;
    private const int Block = 4410;

    private static float[][] Render(GmSynth synth, params BlockMidi[] midi)
    {
        var output = new[] { new float[Block], new float[Block] };
        synth.Process(Array.Empty<float[]>(), output, Block, midi, default);
        return output;
    }

    private static BlockMidi Msg(int status, int d1, int d2) => new() { Status = (byte)status, Data1 = (byte)d1, Data2 = (byte)d2 };

    private static double Energy(float[][] o) => o.Sum(c => c.Sum(v => (double)v * v));

    private static bool Available => OperatingSystem.IsWindows() && File.Exists(DlsToSoundFont.WindowsBankPath);

    [Fact]
    public void A_note_on_one_synth_is_silent_on_another()
    {
        if (!Available) return;
        using var a = new GmSynth(Rate, Block);
        using var b = new GmSynth(Rate, Block);
        var onA = Energy(Render(a, Msg(0x90, 60, 100)));
        var onB = Energy(Render(b));
        Assert.True(onA > 0, "the note must sound on the synth it was sent to");
        Assert.Equal(0, onB);
    }

    [Fact]
    public void A_program_change_on_one_synth_leaves_another_on_its_own_program()
    {
        if (!Available) return;
        var note = Msg(0x90, 60, 100);
        using var alone = new GmSynth(Rate, Block);
        var expected = Render(alone, note);
        using var a = new GmSynth(Rate, Block);
        using var b = new GmSynth(Rate, Block);
        var changed = Render(a, Msg(0xC0, 40, 0), note);
        var untouched = Render(b, note);
        Assert.NotEqual(expected[0], changed[0]);
        Assert.Equal(expected[0], untouched[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prepared_bank_replays_program_controllers_and_bend(bool reconfigure)
    {
        if (!Available) return;
        var state = new[] { Msg(0xB0, 0, 0), Msg(0xB0, 32, 0), Msg(0xC0, 40, 0), Msg(0xB0, 7, 96), Msg(0xB0, 10, 30), Msg(0xE0, 0, 70) };
        var note = Msg(0x90, 60, 100);
        using var expected = new GmSynth(Rate, Block);
        var reference = Render(expected, state.Append(note).ToArray());
        var bank = new GmBank();
        using var actual = new GmSynth(Rate, Block, bank);
        Render(actual, state);
        Assert.True(bank.Select(SoundEngines.None, out _));
        Render(actual);
        Assert.True(bank.Select("", out _));
        if (reconfigure) actual.Reconfigure(Rate, Block);
        var switched = Render(actual, note);
        Assert.Equal(reference[0], switched[0]);
        Assert.Equal(reference[1], switched[1]);
    }

    [Fact]
    public void The_silent_bank_renders_nothing_and_needs_no_bank_file()
    {
        var bank = new GmBank(windowsHost: true, bundledPath: Path.Combine(Path.GetTempPath(), "tabforge-no-such-bank", "GeneralUser-GS.sf2"));
        Assert.True(bank.Select(SoundEngines.None, out var error), error);
        using var synth = new GmSynth(Rate, Block, bank);
        Assert.Equal(0, synth.Polyphony);
        var silent = Render(synth, Msg(0x90, 60, 100));
        Assert.Equal(0, Energy(silent));   // no voices, no render: silence, without gm.dls or a SoundFont anywhere
        Assert.True(bank.Select("", out _));   // switching back leaves the silent bank
        Assert.False(bank.Current.Silent);
        if (!Available) return;   // a live synth needs gm.dls
        using var live = new GmSynth(Rate, Block, bank);
        Assert.True(live.Polyphony > 0);
    }
}
