// Owns: the one-time load rule for a 0.9.13 settings file that remembers a MIDI import mode without the fingering and tuning keys: it keeps the lowest
//   fret and standard tuning it imported with; every other file (asks each time, no Tabs section, keys present) keeps what it holds or the new defaults.
// Does not own: the import question or the stored values' meaning (MidiImportChoiceTests, MidiImportOptionsTests).
// Tests: this class.
using System.Text.Json;
using TabForge.Services.Midi;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

public sealed class MidiImportSettingsMigrationTests
{
    private static TabSettings Load(string json) => SettingsMigration.Normalize(json, JsonSerializer.Deserialize<AppSettings>(json)!).Tabs;

    [Theory]
    [InlineData(MidiImportModes.Tab)]
    [InlineData(MidiImportModes.Midi)]
    public void ARememberedModeFromBeforeTheNewKeysKeepsLowestFretAndStandardTuning(string mode)
    {
        var tabs = Load($"{{\"Tabs\":{{\"MidiImportMode\":\"{mode}\"}}}}");
        Assert.Equal(mode, tabs.MidiImportMode);
        Assert.Equal(MidiImportModes.LowestFret, tabs.MidiImportFingering);
        Assert.Equal(MidiImportModes.StandardTuning, tabs.MidiImportTuning);
    }

    [Fact]
    public void AskingEachTimeOrNoRememberedModeKeepsTheNewDefaults()
    {
        foreach (var json in new[] { "{\"Tabs\":{\"MidiImportMode\":\"Ask each time\"}}", "{\"Tabs\":{}}", "{}" })
        {
            var tabs = Load(json);
            Assert.Equal(MidiImportModes.PlayableFingering, tabs.MidiImportFingering);
            Assert.Equal(MidiImportModes.DetectTuning, tabs.MidiImportTuning);
        }
    }

    [Fact]
    public void StoredFingeringAndTuningAreKeptOnceTheFileHasThem()
    {
        var tabs = Load("{\"Tabs\":{\"MidiImportMode\":\"Always as tab tracks\",\"MidiImportFingering\":\"Playable fingering\",\"MidiImportTuning\":\"Detect from the notes\"}}");
        Assert.Equal(MidiImportModes.PlayableFingering, tabs.MidiImportFingering);
        Assert.Equal(MidiImportModes.DetectTuning, tabs.MidiImportTuning);

        // Saved after the rule ran, the file holds both keys: loading it again changes nothing.
        var once = SettingsMigration.Normalize("{\"Tabs\":{\"MidiImportMode\":\"Always as MIDI tracks\"}}",
            JsonSerializer.Deserialize<AppSettings>("{\"Tabs\":{\"MidiImportMode\":\"Always as MIDI tracks\"}}")!);
        once.Tabs.MidiImportFingering = MidiImportModes.PlayableFingering;
        var saved = JsonSerializer.Serialize(once, AppJsonContext.Default.AppSettings);
        Assert.Equal(MidiImportModes.PlayableFingering, Load(saved).MidiImportFingering);
        Assert.Equal(MidiImportModes.StandardTuning, Load(saved).MidiImportTuning);
    }
}
