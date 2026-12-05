using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using TabForge.Models;
using TabForge.Presets;
using TabForge.Presets.FullDemoSong;
using TabForge.Services.Project;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the song model reads and writes exactly as it did on reflection metadata (source-generated JSON context, step B of the memory work):
/// .tforge files, the unsaved-changes hash, undo headers, the in-memory compact form, the .tfaudio file and the embedded-project binding, for the
/// precision demo, the full demo and a song with every member set off its default.
/// Does not own: what the song model holds or how it is validated (ProjectSaveCopyTests and others).
/// Tests: this class.
/// </summary>
public sealed class ProjectJsonIdentityTests
{
    /// <summary>The options of the binding record and the band layout: the source-generated context's own.</summary>
    private static JsonSerializerOptions Context => SongJsonContext.Default.Options;

    /// <summary>Every options object of ProjectService with a reflection copy that carries the same modifiers.</summary>
    private static IEnumerable<(string Name, JsonSerializerOptions Production, JsonSerializerOptions Reflection)> ProjectOptions()
    {
        Action<JsonTypeInfo> Modifier(string name) => JsonIdentityKit.PrivateModifier(typeof(ProjectService), name);
        var omit = Modifier("OmitInitialValues");
        var view = Modifier("OmitViewState");
        var all = new (string, Action<JsonTypeInfo>[])[]
        {
            ("Options", new[] { omit, view }),
            ("HashOptions", new[] { omit, view }),
            ("DiskOptions", new Action<JsonTypeInfo>[] { info => { if (info.Type == typeof(TabCell)) omit(info); } }),
            ("CompactOptions", new[] { omit }),
            ("UndoHeaderOptions", new[] { omit, Modifier("OmitScoreBody"), view, Modifier("OmitArmState") }),
        };
        foreach (var (name, modifiers) in all)
        {
            var production = JsonIdentityKit.PrivateOptions(typeof(ProjectService), name);
            yield return (name, production, JsonIdentityKit.ReflectionCopy(production, modifiers));
        }
    }

    private static IEnumerable<SongProject> Songs()
    {
        yield return DemoSongFactory.Create();
        yield return FullDemoSongFactory.Create();
        yield return JsonIdentityKit.Filled(new SongProject(), JsonIdentityKit.ReflectionCopy(Context));
    }

    [Fact]
    public void EverySongFormWritesAndReadsTheSameBytes()
    {
        foreach (var song in Songs())
            foreach (var (_, production, reflection) in ProjectOptions())
            {
                JsonIdentityKit.AssertSameBytes(typeof(SongProject), song, production, reflection);
                JsonIdentityKit.AssertSameBytes(typeof(TrackModel), song.Tracks[0], production, reflection);
                JsonIdentityKit.AssertSameBytes(typeof(MeasureModel), song.Tracks[0].Measures[0], production, reflection);
            }
    }

    [Fact]
    public void TheFullySetSongReachesTheBandLayoutAndTheCells()
    {
        var song = Songs().Last();
        Assert.NotNull(song.BandLayout);
        Assert.NotEmpty(song.BandLayout!.Order);
        Assert.NotEmpty(song.Tracks[0].Measures[0].Cells);
        Assert.Contains("\"BandLayout\":{\"Order\":[", JsonSerializer.Serialize(song, JsonIdentityKit.PrivateOptions(typeof(ProjectService), "DiskOptions")));
    }

    [Fact]
    public void TheSongContractMatchesReflectionForEveryType()
    {
        foreach (var (name, production, reflection) in ProjectOptions())
        {
            JsonIdentityKit.AssertSameMetadata(typeof(SongProject), production, reflection);
            Assert.True(production.TryGetTypeInfo(typeof(MeasureModel), out _), name);
        }
        var audio = JsonIdentityKit.PrivateOptions(typeof(AudioDataFile), "Options");
        JsonIdentityKit.AssertSameMetadata(typeof(AudioDataFile.Contents), audio, JsonIdentityKit.ReflectionCopy(audio));
        var band = BandLayoutJsonContext.Default.Options;
        JsonIdentityKit.AssertSameMetadata(typeof(BandLayoutData), band, JsonIdentityKit.ReflectionCopy(band));
        var layout = JsonIdentityKit.Filled(new BandLayoutData(), JsonIdentityKit.ReflectionCopy(band));
        JsonIdentityKit.AssertSameBytes(typeof(BandLayoutData), layout, band, JsonSerializerOptions.Default);
        JsonIdentityKit.AssertSameMetadata(BindingRecord, Context, JsonIdentityKit.ReflectionCopy(Context));
    }

    [Fact]
    public void TheAudioDataFileAndTheBindingRecordWriteTheSameBytes()
    {
        var audio = JsonIdentityKit.PrivateOptions(typeof(AudioDataFile), "Options");
        var audioReflection = JsonIdentityKit.ReflectionCopy(audio);
        var saved = JsonSerializer.Deserialize<AudioDataFile.Contents>(AudioDataFile.Serialize(FullDemoSongFactory.Create(), "ab12"), audioReflection)!;
        Assert.NotEmpty(saved.Tracks);
        foreach (var contents in new[] { saved, JsonIdentityKit.Filled(new AudioDataFile.Contents(), audioReflection) })
            JsonIdentityKit.AssertSameBytes(typeof(AudioDataFile.Contents), contents, audio, audioReflection);

        var reflection = JsonIdentityKit.ReflectionCopy(Context);
        var record = JsonSerializer.Deserialize(EmbeddedBinding.Serialize(new byte[] { 1, 2 }, new byte[] { 3 }), BindingRecord, reflection)!;
        JsonIdentityKit.AssertSameBytes(BindingRecord, record, Context, reflection);
        using var zip = BindingZip(record, reflection);
        Assert.Equal(EmbeddedBinding.StaleReason, EmbeddedBinding.Check(zip, new byte[] { 3 }));   // read and matched; stale only because the zip has no score
    }

    private static Type BindingRecord =>
        typeof(EmbeddedBinding).GetNestedType("Record", BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("EmbeddedBinding.Record");

    /// <summary>A .gp-shaped zip holding only the binding entry (no score part): the record is read, its project hash checked.</summary>
    private static System.IO.Compression.ZipArchive BindingZip(object record, JsonSerializerOptions options)
    {
        var stream = new System.IO.MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry(TabForge.Services.Export.GuitarProExporter.EmbeddedBindingEntry).Open())
            JsonSerializer.Serialize(entry, record, BindingRecord, options);
        stream.Position = 0;
        return new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
    }
}
