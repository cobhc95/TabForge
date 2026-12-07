using System;
using System.Linq;
using Avalonia.Headless.XUnit;
using TabForge.Documents;
using TabForge.Presets;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Track output window's edit after an undo: it finds the track by its id in the song as it is now (an undo replaces the track objects),
//   and reports a track that is gone so the window closes, instead of editing a detached track.
// Does not own: the window's list (TrackOutputWindow tests) or the undo itself (DocumentEdits).
// Tests: MainWindowTrackOutputMenu.SetTrackOutput.
public sealed class TrackOutputAfterUndoTests
{
    [AvaloniaFact]
    public void TheOutputEditFollowsTheTrackAfterAnUndoAndRefusesAGoneTrack()
    {
        var doc = new SongDocument(() => null) { Project = DemoSongFactory.Create() };
        doc.MarkClean();
        var id = doc.Project.Tracks[0].Id;
        DocumentEdits.Run(doc, project => { project.Tracks[0].Name = "Renamed"; return true; });
        Assert.NotNull(DocumentEdits.Undo(doc));
        Assert.True(MainWindowTrackOutputMenu.SetTrackOutput(doc, id, 5, "Synth"));
        Assert.Equal((5, "Synth"), (doc.Project.Tracks.Single(t => t.Id == id).MidiOutputDeviceId, doc.Project.Tracks.Single(t => t.Id == id).MidiOutputDeviceName));
        Assert.False(MainWindowTrackOutputMenu.SetTrackOutput(doc, Guid.NewGuid(), 5, "Synth"));
    }
}
