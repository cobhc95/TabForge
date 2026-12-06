using TabForge.Models;
using TabForge.Plugins;

namespace TabForge.Services.Project;

// Owns: what of a song travels inside a PDF (the attachment a PDF export adds and a PDF import opens): the notes, bars, tempo, sections,
//   lyrics and tracks (name, tuning, instrument, program, channel); never the plug-ins and their state, effects, mixer and bus settings,
//   audio and MIDI clips (their file paths), the import source path or the devices and inputs of the computer it was made on.
// Does not own: writing or reading the attachment (ScorePdfExport, PdfScoreImport) or project files (ProjectService).
// Tests: ImportSecurityReviewTests, ScorePdfExportOutputTests.
/// <summary>The song as it is shared inside a PDF.</summary>
public static class SharedSong
{
    /// <summary>A copy of <paramref name="song"/> with only what may be shared; the song itself is not changed.</summary>
    public static SongProject Copy(SongProject song)
    {
        var copy = ProjectService.CloneProject(song);
        Strip(copy);
        return copy;
    }

    /// <summary>Takes everything but the music off <paramref name="song"/> (in place: call it on a copy or on a song just read).</summary>
    internal static void Strip(SongProject song)
    {
        song.ImportedFrom = null;
        song.Mixer = new MixerSettings();   // groups, rules and the buses with their plug-in chains
        foreach (var track in song.Tracks)
        {
            track.Rig = new RigPreset { ArticulationMap = track.Rig.ArticulationMap };   // plug-ins, their state, files and routing; effects
            track.SoundSource = SoundSources.Midi;
            track.AudioClips = new();
            track.Lanes = new();
            track.RecordArm = false;
            track.AudioInput = AudioInputs.Input1;
            track.MidiInputs = new();
            track.MidiOutputDeviceId = -1;
            track.MidiOutputDeviceName = "";
            track.MixerGroup = null;
            (track.Volume, track.Pan, track.MixBaseVolume, track.MixBasePan, track.Mute, track.Solo) = (100, 64, null, null, false, false);
            track.ArticulationBindings = null;
            track.StartupTemplateId = null;
        }
    }
}
