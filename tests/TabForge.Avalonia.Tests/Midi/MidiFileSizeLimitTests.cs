// Owns: the two MIDI file size limits and their messages: a MIDI file read as a clip on a track (16 MiB, its refusal names that limit and the song
//   limit) and a MIDI file opened as a song (128 MiB, the usual score-file refusal); a file between the two is not refused for its size as a song.
// Does not own: the drop and take-lane paths that show the clip refusal (MidiClipFileReadTests) or parsing the bytes (MidiImportChoiceTests).
// Tests: this class.
using System;
using System.IO;
using TabForge.Services.Files;
using TabForge.Services.Import;
using TabForge.Services.Midi;
using Xunit;

namespace TabForge.Avalonia.Tests;

public sealed class MidiFileSizeLimitTests : IDisposable
{
    private const long MiB = 1024 * 1024;

    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tf-midi-limit-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Sized(string name, long length)
    {
        var path = Path.Combine(_folder, name);
        using (var stream = File.Create(path)) stream.SetLength(length);
        return path;
    }

    [Fact]
    public void AClipIsLimitedTo16MiBAndASongTo128MiB()
    {
        Assert.Equal(16 * MiB, MidiClipImport.MaxFileBytes);
        Assert.Equal(128 * MiB, InputLimits.MaxGuitarProFileBytes);
    }

    [Fact]
    public void TheClipRefusalNamesTheClipLimitAndTheSongLimit()
    {
        Assert.Equal("The MIDI file exceeds the 16 MiB size limit for a clip on a track (open it as a song for up to 128 MiB).", MidiClipImport.TooLargeMessage);
        var error = Assert.Throws<InvalidDataException>(() => MidiClipImport.ReadFile(Sized("clip.mid", 16 * MiB + 1)));
        Assert.True(InputLimits.IsTooLarge(error));
        Assert.Equal(MidiClipImport.TooLargeMessage, error.Message);
    }

    [Fact]
    public void ASongOverItsLimitGetsTheScoreFileRefusal()
    {
        var path = Sized("song.mid", 128 * MiB + 1);
        var open = Assert.Throws<InvalidDataException>(() => GuitarProImporter.Import(path));
        Assert.True(InputLimits.IsTooLarge(open));
        Assert.Equal("The score file exceeds the 128 MiB size limit.", open.Message);
        Assert.Equal(open.Message, Assert.Throws<InvalidDataException>(() => MidiImportPreview.Inspect(path)).Message);
    }

    [Fact]
    public void ASongOverTheClipLimitIsNotRefusedForItsSize()
    {
        var error = Assert.Throws<InvalidDataException>(() => GuitarProImporter.Import(Sized("song.mid", 16 * MiB + 1)));
        Assert.False(InputLimits.IsTooLarge(error));
    }
}
