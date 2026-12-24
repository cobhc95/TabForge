using System.Collections.Generic;
using System.Linq;
using TabForge.Models;
using TabForge.Services.Clips;
using TabForge.Services.Editing;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: what a bar paste does with Mix Table marks and tempo marks: which question it raises, what each answer gives, and that a remembered answer never
/// takes a tempo mark away unasked.
/// Tests: PasteCommands (EditCommands.Paste), BeatMix.TakeShared.
/// </summary>
public class PasteMixAndTempoTests
{
    private sealed class Answering(PasteAnswers answers) : IPasteQuestionAsker
    {
        public IReadOnlyCollection<PasteQuestion> Asked { get; private set; } = [];
        public PasteAnswers? Ask(IReadOnlyCollection<PasteQuestion> questions) { Asked = questions; return answers; }
    }

    private static SongProject Song()
    {
        var song = new SongProject { Tracks = [] };
        for (var t = 0; t < 2; t++)
        {
            var track = new TrackModel { Name = $"T{t}", StringTunings = [64, 59, 55, 50, 45, 40] };
            for (var b = 0; b < 3; b++)
            {
                var bar = new MeasureModel { Number = b + 1, Cells = Enumerable.Range(0, 16).Select(_ => new TabCell()).ToList() };
                bar.Cells[0].Notes.Add(new TabNote { StringIndex = 1, Fret = 3 + b, MidiValue = 62 + b });
                track.Measures.Add(bar);
            }
            song.Tracks.Add(track);
        }
        return song;
    }

    private static MixChange? MixOf(SongProject song, int track, int bar) => song.Tracks[track].Measures[bar].Cells.Select(c => c.Mix).FirstOrDefault(m => m is not null);

    [Theory]
    [InlineData(MixMarksAnswer.CopyMarks, 0, true)]
    [InlineData(MixMarksAnswer.CopyMarks, 1, true)]
    [InlineData(MixMarksAnswer.LeaveOut, 0, false)]
    [InlineData(MixMarksAnswer.LeaveOut, 1, false)]
    public void ABarWithAMixMarkAsksAndDoesAsAnswered(MixMarksAnswer answer, int toTrack, bool copied)
    {
        var song = Song();
        song.Tracks[0].Measures[0].Cells[0].Mix = new MixChange { Volume = 9 };
        var clip = TimelineClips.CopyBar(song, 0, 0, allTracks: false);
        var asker = new Answering(new PasteAnswers(MixMarks: answer));
        Assert.True(PasteCommands.Paste(song, clip, new PasteTarget(toTrack, 0, 2, 0), new EditingSettings(), asker).Changed);
        Assert.Contains(PasteQuestion.MixMarks, asker.Asked);
        Assert.Equal(copied ? 9 : null, MixOf(song, toTrack, 2)?.Volume);
    }

    [Fact]
    public void AMarkAnotherTrackSetForAllTracksComesWithTheCopiedTrack()
    {
        var song = Song();
        song.Tracks[1].Measures[0].Cells[0].Mix = new MixChange { Pan = -4, AllTracks = true };
        var clip = TimelineClips.CopyBar(song, 0, 0, allTracks: false);
        PasteCommands.Paste(song, clip, new PasteTarget(0, 0, 2, 0), new EditingSettings(), new Answering(new PasteAnswers(MixMarks: MixMarksAnswer.CopyMarks)));
        Assert.Equal((-4, false), (MixOf(song, 0, 2)?.Pan, MixOf(song, 0, 2)?.AllTracks));
        Assert.Null(MixOf(song, 0, 0));   // the song that was copied from is not touched
    }

    [Fact]
    public void ABarWithNoMarksAsksNothingAboutThem()
    {
        var song = Song();
        var asker = new Answering(new PasteAnswers());
        PasteCommands.Paste(song, TimelineClips.CopyBar(song, 0, 0, allTracks: false), new PasteTarget(0, 0, 2, 0), new EditingSettings(), asker);
        Assert.Equal([PasteQuestion.BarsOntoNotes], asker.Asked);
    }

    [Theory]
    [InlineData(BarSettingsAnswer.CopySettings, null)]
    [InlineData(BarSettingsAnswer.KeepTarget, 180)]
    public void PastingOverATempoMarkAsksFirst(BarSettingsAnswer answer, int? left)
    {
        var song = Song();
        foreach (var track in song.Tracks) track.Measures[2].TempoChange = 180;
        var asker = new Answering(new PasteAnswers(BarSettings: answer));
        PasteCommands.Paste(song, TimelineClips.CopyBar(song, 0, 0, allTracks: false), new PasteTarget(0, 0, 2, 0), new EditingSettings(), asker);
        Assert.Contains(PasteQuestion.BarSettings, asker.Asked);
        Assert.Equal(left, song.Tracks[0].Measures[2].TempoChange);
    }

    [Fact]
    public void ARememberedAnswerNeverTakesATempoMarkAway()
    {
        var song = Song();
        foreach (var track in song.Tracks) track.Measures[2].TempoChange = 180;
        var settings = new EditingSettings { PasteBarSettings = nameof(BarSettingsAnswer.CopySettings) };
        PasteCommands.Paste(song, TimelineClips.CopyBar(song, 0, 0, allTracks: false), new PasteTarget(0, 0, 2, 0), settings, new Answering(new PasteAnswers()));
        Assert.All(song.Tracks, t => Assert.Equal(180, t.Measures[2].TempoChange));
    }
}
