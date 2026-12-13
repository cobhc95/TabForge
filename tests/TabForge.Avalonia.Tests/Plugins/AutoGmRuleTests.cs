using System.Collections.Generic;
using TabForge.Models;
using TabForge.Plugins;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the automatic GM sound rule: GM off whenever a VST instrument plays, on when none does, and the user's own tick or untick always wins,
//   including a track that opens with GM on and then auto-loads its instrument. Does not own: the FX window's check boxes (FxChainOptionsTests).
// Tests: this class.
public class AutoGmRuleTests
{
    private static TrackModel Track(bool instrument) => new()
    {
        Name = "Drums", SoundSource = instrument ? SoundSources.Plugins : SoundSources.Midi, MidiSound = true,
        Rig = new RigPreset { Plugins = instrument ? new List<PluginSlot> { new() { Name = "Superior Drummer 3", Type = PluginSlotType.Instrument } } : new() },
    };

    [Fact]
    public void AnInstrumentTurnsGmOffEvenWhenTheTrackOpenedWithGmOn()
    {
        var track = Track(instrument: true);   // a song opened with GM ticked (the default), then its auto-load instrument arrived
        Assert.True(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.False(track.MidiSound);
    }

    [Fact]
    public void AManualTickKeepsGmBesideTheInstrument()
    {
        var track = Track(instrument: true);
        track.MidiSoundManualOn = true;
        Assert.False(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.True(track.MidiSound);
    }

    [Fact]
    public void GmComesBackWhenTheInstrumentStopsPlaying()
    {
        var track = Track(instrument: true);
        MixerGroups.ApplyAutoGm(track, new MixerOptions());
        track.Rig.Plugins[0].Enabled = false;
        Assert.True(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.True(track.MidiSound);
    }

    [Fact]
    public void AManualUntickKeepsGmOffWithNoInstrument()
    {
        var track = Track(instrument: true);
        track.MidiSound = false; track.MidiSoundManualOff = true;
        track.Rig.Plugins[0].Enabled = false;
        Assert.False(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.False(track.MidiSound);
    }

    [Fact]
    public void AutoLoadDoesNotBringBackTheGmTickSavedWithTheChain()
    {
        var settings = new PluginSettings();
        settings.AutoChains.Add(new AutoChain { Key = "drums", MidiSound = true, Plugins = new List<PluginSlot> { new() { Name = "SD3", Type = PluginSlotType.Instrument } } });
        var track = new TrackModel { Name = "Drums", Kind = TrackKind.Drums, MidiChannel = 9, MidiSound = true };
        Assert.True(AutoChains.Apply(settings, track));
        Assert.False(track.MidiSound);
        Assert.False(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.False(track.MidiSound);
    }

    [Fact]
    public void AutoLoadIgnoresAnotherSongsManualGmChoice()
    {
        var settings = new PluginSettings();
        settings.AutoChains.Add(new AutoChain { Key = "drums", MidiSound = true, GmBesideInstrument = true, Plugins = new List<PluginSlot> { new() { Name = "SD3", Type = PluginSlotType.Instrument } } });
        var track = new TrackModel { Name = "Drums", Kind = TrackKind.Drums, MidiChannel = 9 };
        AutoChains.Apply(settings, track);
        MixerGroups.ApplyAutoGm(track, new MixerOptions());
        Assert.False(track.MidiSound);
        Assert.False(track.MidiSoundManualOn);
    }

    [Fact]
    public void StaleGmFlagCannotLayerBeforeTheNextSync()
    {
        var track = Track(instrument: true);
        track.MidiSound = true;
        Assert.False(MixerGroups.GmSounds(track, new MixerOptions()));
        MixerGroups.SetGmByHand(track, true);
        Assert.True(MixerGroups.GmSounds(track, new MixerOptions()));
        MixerGroups.SetGmByHand(track, false);
        track.Rig.Plugins.Clear();
        track.SoundSource = SoundSources.Midi;
        Assert.True(MixerGroups.IsSilentRoute(track));
    }

    // ---- Root cause of the recurring bug: a GM tick with no instrument loaded used to become a permanent "GM beside the instrument" override. ----

    [Fact]
    public void TickingGmWithNoInstrumentIsNotAnOverride()
    {
        var track = Track(instrument: false);
        MixerGroups.SetGmByHand(track, false);
        MixerGroups.SetGmByHand(track, true);   // the user ticks GM back on a plain track
        Assert.True(track.MidiSound);
        Assert.False(track.MidiSoundManualOn);
        Assert.False(track.MidiSoundManualOff);
        track.SoundSource = SoundSources.Plugins;   // later the instrument (auto-)loads
        track.Rig.Plugins.Add(new PluginSlot { Name = "Superior Drummer 3", Type = PluginSlotType.Instrument });
        Assert.True(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.False(track.MidiSound);
    }

    [Fact]
    public void TickingGmWhileTheInstrumentPlaysIsAnOverrideThatSticks()
    {
        var track = Track(instrument: true);
        MixerGroups.ApplyAutoGm(track, new MixerOptions());
        MixerGroups.SetGmByHand(track, true);
        Assert.True(track.MidiSoundManualOn);
        Assert.False(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.Empty(MixerGroups.EnforceNoDoubleSound(new[] { track }));
        Assert.True(track.MidiSound);
        MixerGroups.SetGmByHand(track, false);   // the user changes their mind: the override ends
        Assert.False(track.MidiSoundManualOn);
        Assert.False(track.MidiSound);
    }

    [Fact]
    public void AnInstrumentTurnsGmOffEvenWithTheAutoSwitchOff()
    {
        var track = Track(instrument: true);
        Assert.True(MixerGroups.ApplyAutoGm(track, new MixerOptions { AutoGmSound = false }));
        Assert.False(track.MidiSound);
        track.Rig.Plugins[0].Enabled = false;   // with the auto-switch off GM does not come back by itself
        Assert.False(MixerGroups.ApplyAutoGm(track, new MixerOptions { AutoGmSound = false }));
        Assert.False(track.MidiSound);
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("bypassed")]
    [InlineData("failed")]
    [InlineData("chainOff")]
    public void GmComesBackWheneverNoInstrumentRuns(string how)
    {
        var track = Track(instrument: true);
        MixerGroups.ApplyAutoGm(track, new MixerOptions());
        Assert.False(track.MidiSound);
        switch (how)
        {
            case "removed": track.Rig.Plugins.Clear(); break;
            case "bypassed": track.Rig.Plugins[0].Enabled = false; break;
            case "failed": track.Rig.Plugins[0].Unavailable = true; break;
            case "chainOff": track.SoundSource = SoundSources.Midi; break;
        }
        Assert.True(MixerGroups.ApplyAutoGm(track, new MixerOptions()));
        Assert.True(track.MidiSound);
        Assert.True(track.MidiSoundAuto);
    }

    [Fact]
    public void SavingTheAutoLoadChainAfterAGmTickWithNoInstrumentDoesNotCarryGmOn()
    {
        var settings = new PluginSettings();
        var track = new TrackModel { Name = "Drums", Kind = TrackKind.Drums, MidiChannel = 9 };
        MixerGroups.SetGmByHand(track, true);   // ticked before any plug-in was loaded
        track.SoundSource = SoundSources.Plugins;
        track.Rig.Plugins.Add(new PluginSlot { Name = "SD3", Type = PluginSlotType.Instrument });
        track.MidiSound = true;   // the stale state the bug left behind
        AutoChains.Save(settings, track);
        Assert.False(settings.AutoChains[0].GmBesideInstrument);
        var fresh = new TrackModel { Name = "Drums 2", Kind = TrackKind.Drums, MidiChannel = 9 };
        Assert.True(AutoChains.Apply(settings, fresh));
        Assert.False(fresh.MidiSound);
    }

    [Fact]
    public void ALegacyAutoLoadChainWithTheOldManualFlagNoLongerBringsGmBack()
    {
        var settings = new PluginSettings();
        settings.AutoChains.Add(new AutoChain { Key = "drums", MidiSound = true, MidiSoundManualOn = true, Plugins = new List<PluginSlot> { new() { Name = "SD3", Type = PluginSlotType.Instrument } } });
        var track = new TrackModel { Name = "Drums", Kind = TrackKind.Drums, MidiChannel = 9 };
        AutoChains.Apply(settings, track);
        MixerGroups.ApplyAutoGm(track, new MixerOptions());
        Assert.False(track.MidiSound);
        Assert.False(track.MidiSoundManualOn);
    }

    [Fact]
    public void AddingAnInstrumentByHandRespectsTheOverrideAndRestoringRespectsAnUntick()
    {
        var track = Track(instrument: false);
        track.MidiSoundManualOn = true;
        track.SoundSource = SoundSources.Plugins;
        track.Rig.Plugins.Add(new PluginSlot { Name = "SD3", Type = PluginSlotType.Instrument });
        Assert.False(TabForge.Presenters.FxChainPresenter.FollowsGmSound(track, hadInstrument: false, autoSwitch: true));
        Assert.True(track.MidiSound);
        MixerGroups.SetGmByHand(track, false);
        track.Rig.Plugins.Clear();
        Assert.False(TabForge.Presenters.FxChainPresenter.FollowsGmSound(track, hadInstrument: true, autoSwitch: true));
        Assert.False(track.MidiSound);
    }

    [Fact]
    public void TheSafetyNetSwitchesGmOffOnlyWhereAnInstrumentPlaysWithoutAnOverride()
    {
        var stuck = Track(instrument: true);   // GM on beside SD3, no override: the reported bug
        var chosen = Track(instrument: true); chosen.MidiSoundManualOn = true;
        var plain = Track(instrument: false);
        var bypassed = Track(instrument: true); bypassed.Rig.Plugins[0].Enabled = false;
        var bus = Track(instrument: true); bus.BusSlot = 0;
        var fixedNames = MixerGroups.EnforceNoDoubleSound(new[] { stuck, chosen, plain, bypassed, bus });
        Assert.Equal(new[] { "Drums" }, fixedNames);
        Assert.False(stuck.MidiSound);
        Assert.True(chosen.MidiSound);
        Assert.True(plain.MidiSound);
        Assert.True(bypassed.MidiSound);
        Assert.Empty(MixerGroups.EnforceNoDoubleSound(new[] { stuck }));   // runs once; nothing left to fix
    }

    [Fact]
    public void TheManualOverrideIsSavedWithTheSong()
    {
        var track = Track(instrument: true);
        MixerGroups.SetGmByHand(track, true);
        var json = System.Text.Json.JsonSerializer.Serialize(track);
        var reopened = System.Text.Json.JsonSerializer.Deserialize<TrackModel>(json)!;
        Assert.True(reopened.MidiSoundManualOn);
        Assert.False(MixerGroups.ApplyAutoGm(reopened, new MixerOptions()));
        Assert.True(reopened.MidiSound);
    }
}
