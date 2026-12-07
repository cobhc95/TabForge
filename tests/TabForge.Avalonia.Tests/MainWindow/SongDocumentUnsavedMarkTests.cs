using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using TabForge.Documents;
using TabForge.Models;
using TabForge.Presets.FullDemoSong;
using TabForge.Services.Project;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the unsaved mark after an edit is answered from the song's state chunks, without a whole-song hash, and is the answer the content hashes give:
/// for an edit and its undo, a change the dirty flag misses, the track inputs, the view state the hash leaves out, every saved property of a bar, cell,
/// note, bend point and mix change (so a new one that the chunks miss fails here), minus zero, a null entry in a list, and the baseline a save leaves.
/// Does not own: the sweep over every property the hash writes (SongDocumentUnsavedSweepTests), the save flow (SaveWorkerTests, MainWindowSaveTests) or the tab strip drawing.
/// Tests: this class.
/// </summary>
public sealed class SongDocumentUnsavedMarkTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tf-unsavedmark-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); } catch (IOException) { } }

    // A clean demo song whose first note carries a bend point and whose cell carries a mix change, so every saved type has a live object.
    private static (SongDocument Document, byte[] CleanHash, MeasureModel Bar, TabCell Cell, TabNote Note) CleanDemo()
    {
        var document = new SongDocument(() => null) { Project = FullDemoSongFactory.Create() };
        var bar = document.Project.FirstNotationTrack!.Measures.First(m => m.Cells.Any(c => c.Notes.Count > 0));
        var cell = bar.Cells.First(c => c.Notes.Count > 0);
        var note = cell.Notes[0];
        note.BendPoints.Add(new BendPointModel { Offset = 0, Value = 1 });
        note.GraceOnsetOffsetSlots = 0;
        cell.Mix = new MixChange { Volume = 5 };
        cell.BrushStepSlots = 0;
        document.MarkClean();
        return (document, ProjectService.ContentHash(document.Project), bar, cell, note);
    }

    // The answer the content hashes give, computed here (not through the document), beside the document's own answer.
    private static bool AssertAnswersAsTheHash(SongDocument document, byte[] cleanHash, string what)
    {
        document.Project.BumpEditVersion();
        var unsaved = !ProjectService.ContentHash(document.Project).AsSpan().SequenceEqual(cleanHash);
        Assert.True(unsaved == document.HasUnsavedChanges, $"{what}: the hashes say unsaved={unsaved}, the document says {document.HasUnsavedChanges}");
        return unsaved;
    }

    [Fact]
    public void AnEditShowsUnsavedAndItsUndoShowsCleanWithoutAWholeSongHash()
    {
        var (document, cleanHash, _, _, note) = CleanDemo();
        var hashes = document.HashCount;
        Assert.False(document.HasUnsavedChanges);

        Assert.True(DocumentEdits.Run(document, _ => { note.Fret++; return true; }).Changed);
        Assert.True(document.HasUnsavedChanges);
        Assert.True(document.IsDirty);
        Assert.True(document.HasUnsavedChanges);   // asked again at play, pause and stop

        Assert.NotNull(DocumentEdits.Undo(document));
        Assert.False(document.HasUnsavedChanges);
        Assert.False(document.IsDirty);
        Assert.True(ProjectService.ContentHash(document.Project).AsSpan().SequenceEqual(cleanHash));

        Assert.NotNull(DocumentEdits.Redo(document));
        Assert.True(document.HasUnsavedChanges);
        Assert.Equal(hashes, document.HashCount);
    }

    [Fact]
    public void AChangeTheDirtyFlagMissesTheInputsAndTheViewStateAnswerAsTheHash()
    {
        var (document, cleanHash, _, _, _) = CleanDemo();
        var hashes = document.HashCount;
        var project = document.Project;
        var track = project.Tracks[0];

        var title = project.Title;
        project.Title = title + " changed";   // no dirty mark: only the version moves
        Assert.False(project.IsDirty);
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "title"));
        project.Title = title;
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "title back"));

        var audio = track.AudioInput;
        track.AudioInput = audio + "x";
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "audio input"));
        track.AudioInput = audio;
        track.MonitorInput = !track.MonitorInput;
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "input monitoring"));
        track.MonitorInput = !track.MonitorInput;
        track.MidiInputs.Add("a keyboard");
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "MIDI inputs"));
        track.MidiInputs.Clear();
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "inputs back"));

        project.Mixer.CollapsedGroups.Add("a group");   // view state: outside the hash
        project.BandLayout = new BandLayoutData();
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "view state"));

        var tracks = project.Tracks.ToList();
        project.Tracks.RemoveAt(project.Tracks.Count - 1);
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "a track removed"));
        project.Tracks = tracks;
        var bars = track.Measures;
        bars.Add(new MeasureModel { Number = bars.Count + 1 });
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "a bar added"));
        bars.RemoveAt(bars.Count - 1);
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "structure back"));
        Assert.Equal(hashes, document.HashCount);

        track.Measures = null!;   // the chunks do not tell a null bar list from an empty one: the hash decides
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "a null bar list"));
        Assert.Equal(hashes + 1, document.HashCount);
    }

    [Fact]
    public void EverySavedPropertyOfABarAnswersAsTheHash()
    {
        var (document, cleanHash, bar, cell, note) = CleanDemo();
        var hashes = document.HashCount;
        foreach (var target in new object[] { bar, cell, note, note.BendPoints[0], cell.Mix! })
            foreach (var property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || !property.CanWrite) continue;
                if (property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always }) continue;
                var what = $"{target.GetType().Name}.{property.Name}";
                var before = property.GetValue(target);
                var undo = Change(target, property, before, what);
                Assert.True(AssertAnswersAsTheHash(document, cleanHash, what), $"{what}: the content hash does not see the change");
                undo();
                Assert.False(AssertAnswersAsTheHash(document, cleanHash, what + " back"), $"{what}: not back to the clean content");
            }

        // Minus zero: the JSON form leaves 0.0 and -0.0 out alike, the state chunks tell them apart; the answer is the hash's.
        cell.BrushStepSlots = -0.0;
        note.GraceOnsetOffsetSlots = -0.0;
        note.BendPoints[0].Offset = -0.0;
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "minus zero"));
        note.Fret++;
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "minus zero and a fret"));
        Assert.Equal(hashes, document.HashCount);
    }

    // Changes one property to a different value and returns how to put the old one back. A property type not handled here fails the test:
    // a new kind of saved value must be shown to answer as the hash.
    private static Action Change(object target, PropertyInfo property, object? before, string what)
    {
        void Set(object? value) => property.SetValue(target, value);
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var nullable = type != property.PropertyType;
        if (nullable && before is not null) { Set(null); return () => Set(before); }
        if (type == typeof(bool)) Set(!(bool)(before ?? false));
        else if (type == typeof(int)) Set((int)(before ?? 0) + 1);
        else if (type == typeof(double)) Set((double)(before ?? 0.0) + 0.25);
        else if (type == typeof(string)) Set(before is null ? "" : before + "x");
        else if (type.IsEnum) Set(Enum.ToObject(type, Convert.ToInt32(before) + 1));
        else if (type == typeof(MixChange)) Set(null);
        else if (before is null && type == typeof(List<TempoPoint>)) Set(new List<TempoPoint> { new(4, 90) });
        else if (before is HashSet<string> names) { names.Add("a new technique"); return () => names.Remove("a new technique"); }
        else if (before is IList list)
        {
            list.Add(Activator.CreateInstance(type.GetGenericArguments()[0]));
            return () => list.RemoveAt(list.Count - 1);
        }
        else Assert.Fail($"{what}: no change is defined for a {property.PropertyType.Name}");
        return () => Set(before);
    }

    [Fact]
    public void ASongWithANullEntryInAListAnswersAsTheHash()
    {
        var (document, cleanHash, bar, cell, note) = CleanDemo();
        var hashes = document.HashCount;
        var track = document.Project.FirstNotationTrack!;
        var barAt = track.Measures.IndexOf(bar);

        cell.Notes[0] = null!;
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "a null note"));
        cell.Notes[0] = note;
        var cellAt = bar.Cells.IndexOf(cell);
        bar.Cells[cellAt] = null!;
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "a null cell"));
        bar.Cells[cellAt] = cell;
        track.Measures[barAt] = null!;
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "a null bar"));
        track.Measures[barAt] = bar;
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "the entries back"));
        Assert.Equal(hashes, document.HashCount);   // the state chunks take a null entry and tell it from a real one
    }

    [Fact]
    public async Task TheBaselineASaveLeavesAnswersAsTheHash()
    {
        Directory.CreateDirectory(_folder);
        var (document, _, _, _, note) = CleanDemo();
        var track = document.Project.Tracks[0];
        track.MidiInputs.Add("a keyboard");
        DocumentEdits.Run(document, _ => { note.Fret++; return true; });
        await new DocumentController().SaveToFileAsync(document, Path.Combine(_folder, "saved.tforge"));
        var cleanHash = ProjectService.ContentHash(document.Project);
        var hashes = document.HashCount;
        Assert.False(document.HasUnsavedChanges);

        DocumentEdits.Run(document, _ => { note.Fret++; return true; });
        Assert.True(document.HasUnsavedChanges);
        Assert.NotNull(DocumentEdits.Undo(document));
        Assert.False(document.HasUnsavedChanges);
        Assert.True(ProjectService.ContentHash(document.Project).AsSpan().SequenceEqual(cleanHash));

        track = document.Project.Tracks[0];   // the undo replaced the song
        track.MidiInputs.Add("a second keyboard");
        Assert.True(AssertAnswersAsTheHash(document, cleanHash, "MIDI inputs after a save"));
        track.MidiInputs.RemoveAt(1);
        Assert.False(AssertAnswersAsTheHash(document, cleanHash, "inputs back after a save"));
        Assert.Equal(hashes, document.HashCount);
    }
}
