using TabForge.Models;

namespace TabForge.Documents;

// Owns: one track's inputs (audio input, input monitoring, MIDI inputs) as the unsaved-changes hash sees them, and their exact compare with a song's.
//   An undo state leaves these three fields out, so the clean baseline keeps them beside its state.
// Does not own: the state chunks (ProjectState), the baseline (SongDocument), the save's own copy of the inputs (SaveCapture).
// Tests: SongDocumentUnsavedMarkTests, SongDocumentUnsavedSweepTests.
/// <summary>A track's inputs at the clean baseline; null <paramref name="Midi"/> is a null list, which the hash tells from an empty one.</summary>
internal readonly record struct TrackInputs(string? Audio, bool Monitor, string[]? Midi)
{
    /// <summary>The inputs of every track of <paramref name="project"/>; null when the song has no track list or holds a null track.</summary>
    public static TrackInputs[]? Of(SongProject project)
    {
        if (project.Tracks is not { } tracks) return null;
        var inputs = new TrackInputs[tracks.Count];
        for (var index = 0; index < inputs.Length; index++)
        {
            if (tracks[index] is not { } track) return null;
            inputs[index] = new TrackInputs(track.AudioInput, track.MonitorInput, track.MidiInputs?.ToArray());
        }
        return inputs;
    }

    /// <summary>True when <paramref name="tracks"/> hold exactly the inputs <paramref name="clean"/>, track by track (ordinal, null apart from empty).</summary>
    public static bool Same(TrackInputs[] clean, List<TrackModel> tracks)
    {
        if (clean.Length != tracks.Count) return false;
        for (var index = 0; index < clean.Length; index++)
        {
            var (audio, monitor, midi) = clean[index];
            var track = tracks[index];
            if (!string.Equals(audio, track.AudioInput, StringComparison.Ordinal) || monitor != track.MonitorInput) return false;
            if (midi is null || track.MidiInputs is null) { if (midi is not null || track.MidiInputs is not null) return false; }
            else if (!midi.AsSpan().SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(track.MidiInputs))) return false;
        }
        return true;
    }
}
