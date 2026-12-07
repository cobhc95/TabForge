using System;
using System.IO;
using TabForge.Services.Audio;
using TabForge.Services.Files;
using TabForge.Services.Midi;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the bounded file read every MIDI clip path shares (MidiClipImport.ReadFile): a file over the clip limit is refused with the size-limit
/// message before any byte is read, the drop names that limit in its notice, and the drag-length probe reads it as 0 instead of throwing.
/// Does not own: parsing the MIDI bytes (TakeLaneMenuTests) or the drop plan itself (AudioDropPlannerTests).
/// Tests: this class.
/// </summary>
public sealed class MidiClipFileReadTests : IDisposable
{
    private static readonly byte[] OneNote =
    {
        0x4D, 0x54, 0x68, 0x64, 0, 0, 0, 6, 0, 0, 0, 1, 0x01, 0xE0,
        0x4D, 0x54, 0x72, 0x6B, 0, 0, 0, 13, 0x00, 0x90, 0x3C, 0x64, 0x83, 0x60, 0x80, 0x3C, 0x40, 0x00, 0xFF, 0x2F, 0x00,
    };

    private readonly string _folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tf-midi-clip-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Big()
    {
        var path = Path.Combine(_folder, "big.mid");
        using (var stream = File.Create(path)) stream.SetLength(MidiClipImport.MaxFileBytes + 1);
        return path;
    }

    [Fact]
    public void AFileOverTheLimitIsRefusedWithTheSizeLimitMessage()
    {
        var error = Assert.Throws<InvalidDataException>(() => MidiClipImport.ReadFile(Big()));
        Assert.True(InputLimits.IsTooLarge(error));
        Assert.Equal("The MIDI file exceeds the 16 MiB size limit.", error.Message);
    }

    [Fact]
    public void AFileWithinTheLimitReadsAsAClipNamedAfterTheFile()
    {
        var path = Path.Combine(_folder, "riff.mid");
        File.WriteAllBytes(path, OneNote);
        var clip = MidiClipImport.ReadFile(path);
        Assert.Equal("riff", clip!.Name);
        Assert.Equal(0.5, clip.SourceLengthSec, 6);
    }

    [Fact]
    public void ADroppedFileOverTheLimitIsSkippedWithTheSizeLimitInTheNotice()
    {
        var big = Big();
        var midiOf = MainWindowAudioDrop.ReadMidis(new[] { big });
        var plan = AudioDropPlanner.Plan(new[] { big }, AudioDropTarget.NewTrack, 0, _ => 0, midiOf: midiOf);

        Assert.False(plan.Accepted);
        Assert.Equal("Could not add big.mid: The MIDI file exceeds the 16 MiB size limit.", AudioDropPlanner.SkippedNotice(plan));
    }

    [Fact]
    public void TheSameFileDroppedTwiceReadsOnceAndLandsTwice()
    {
        var path = Path.Combine(_folder, "riff.mid");
        File.WriteAllBytes(path, OneNote);
        var midiOf = MainWindowAudioDrop.ReadMidis(new[] { path, path });
        var plan = AudioDropPlanner.Plan(new[] { path, path }, AudioDropTarget.NewTrack, 0, _ => 0, midiOf: midiOf);
        Assert.Equal(2, plan.Items.Count);
    }

    [Fact]
    public void TheDragLengthProbeReadsAFileOverTheLimitAsNoLength() =>
        Assert.Equal(0, AudioDropLanding.LengthOf(Big(), _ => throw new InvalidOperationException("a MIDI file is not measured as audio")));
}
