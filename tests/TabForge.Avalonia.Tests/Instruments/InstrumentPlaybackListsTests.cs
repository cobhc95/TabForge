using System;
using System.Linq;
using TabForge.Playback;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the checks of the Core lit-note lists (now, recent, next, upcoming) on a small hand-made note stream.
/// Does not own: the drawing of the lists (the instrument pane) or the selection they will replace.
/// Tests: this class.
/// </summary>
public class InstrumentPlaybackListsTests
{
    private static NoteEvent Note(double onset, double duration, int stringIndex) =>
        new() { OnsetMs = onset, DurationMs = duration, StringIndex = stringIndex, Midi = 40 + stringIndex };

    [Fact]
    public void SoundingNotesAreNowAndRecentlyReleasedOnesAreRecent()
    {
        // A note ended at 400; a chord at 1000 (lasting 500) and a single note at 1200 (lasting 800); the song time is 1600.
        var notes = new[] { Note(0, 400, 0), Note(1000, 500, 1), Note(1000, 500, 2), Note(1200, 800, 3) };
        var snapshot = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(snapshot, notes, 1600, previewHorizon: 6);

        Assert.Equal(new[] { 3 }, snapshot.Now.Select(n => n.StringIndex).ToArray());
        Assert.Equal(new[] { 2, 1, 0 }, snapshot.Recent.Select(n => n.StringIndex).ToArray());
    }

    [Fact]
    public void SameNotesHoldBetweenNoteBoundariesAndChangeAtOne()
    {
        // The chord at 1000 (ends 1500) stays lit from 1100 to 1200; at 1600 it has been released and sits in Recent.
        var notes = new[] { Note(1000, 500, 0), Note(2000, 100, 1) };
        var first = new InstrumentPlaybackSnapshot();
        var second = new InstrumentPlaybackSnapshot();
        var third = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(first, notes, 1100, previewHorizon: 6);
        InstrumentPlaybackLists.Fill(second, notes, 1200, previewHorizon: 6);
        InstrumentPlaybackLists.Fill(third, notes, 1600, previewHorizon: 6);

        Assert.True(first.SameNotesAs(second));
        Assert.False(first.SameNotesAs(third));
    }

    [Fact]
    public void RestKeepsTheLastStruckNoteAndUpcomingCarriesItsMovementDepth()
    {
        // Nothing sounds at 1500 (the note at 1000 ended at 1100): the last struck note stays as the released position.
        // Movements: 2000 (next, the chord), then 3000 (depth 1).
        var notes = new[] { Note(1000, 100, 0), Note(2000, 100, 1), Note(2000.3, 100, 2), Note(3000, 100, 3) };
        var snapshot = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(snapshot, notes, 1500, previewHorizon: 6);

        Assert.Empty(snapshot.Now);
        Assert.Equal(new[] { 0 }, snapshot.Released.Select(n => n.StringIndex).ToArray());
        Assert.Equal(new[] { 3 }, snapshot.Upcoming.Select(n => n.StringIndex).ToArray());
        Assert.Equal(new[] { 1 }, snapshot.UpcomingDepth.ToArray());
    }

    [Fact]
    public void NextIsTheFirstOnsetGroupAndUpcomingIsTheRest()
    {
        var notes = new[] { Note(1000, 100, 0), Note(2000, 100, 1), Note(2000.3, 100, 2), Note(3000, 100, 3) };
        var snapshot = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(snapshot, notes, 500, previewHorizon: 6);

        Assert.Equal(new[] { 0 }, snapshot.Next.Select(n => n.StringIndex).ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, snapshot.Upcoming.Select(n => n.StringIndex).ToArray());
    }

    [Fact]
    public void UpcomingStopsAfterThePreviewHorizonNotes()
    {
        // Ten single-note movements; horizon 1 shows one note ahead in total (the next movement, nothing after it).
        var notes = Enumerable.Range(0, 10).Select(i => Note(1000 + i * 100, 50, i % 6)).ToArray();
        var snapshot = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(snapshot, notes, 0, previewHorizon: 1);

        Assert.Single(snapshot.Next);
        Assert.Empty(snapshot.Upcoming);

        InstrumentPlaybackLists.Fill(snapshot, notes, 0, previewHorizon: 4);

        Assert.Single(snapshot.Next);
        Assert.Equal(3, snapshot.Upcoming.Count);
        Assert.Equal(new[] { 1, 2, 3 }, snapshot.UpcomingDepth);
    }

    [Fact]
    public void TheNextMovementIsAlwaysShownWholePastTheHorizon()
    {
        // A three-note chord is the next movement; the horizon counts notes, so one more note follows it.
        var notes = new[] { Note(1000, 100, 0), Note(1000, 100, 1), Note(1000, 100, 2), Note(2000, 100, 3), Note(3000, 100, 4) };
        var snapshot = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(snapshot, notes, 0, previewHorizon: 4);

        Assert.Equal(3, snapshot.Next.Count);
        Assert.Single(snapshot.Upcoming);
    }

    [Fact]
    public void ReleasedNotesOutsideTheHoldWindowAreDropped()
    {
        var notes = new[] { Note(0, 100, 0) };
        var snapshot = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(snapshot, notes, InstrumentPlaybackLists.DefaultHoldMs + 500, previewHorizon: 6);

        Assert.Empty(snapshot.Recent);
        Assert.Empty(snapshot.Now);
    }

    [Fact]
    public void FillAllocatesNothingOnceWarmOverAThousandFrames()
    {
        var notes = Enumerable.Range(0, 200).Select(i => Note(i * 250.0, 400, i % 6)).ToArray();
        var snapshot = new InstrumentPlaybackSnapshot();
        // One full pass grows each list to its ceiling; the measured pass must then reuse that capacity.
        for (var frame = 0; frame < 1000; frame++)
            InstrumentPlaybackLists.Fill(snapshot, notes, frame * 16.7, previewHorizon: 6);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 1000; frame++)
            InstrumentPlaybackLists.Fill(snapshot, notes, frame * 16.7, previewHorizon: 6);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    // The audit's case (f009): an open string, then 10/8 legato-sliding to 9/7 (glides end at 1400, the merged 9/7 at 1500), then 7/5 picked at 2000.
    private static NoteEvent Slid(int stringIndex, int fret, int to) => new()
    {
        OnsetMs = 1000, DurationMs = 1000, StringIndex = stringIndex, Fret = fret, Midi = 40 + fret, SlideToFret = to, SlideStartMs = 1100, SlideEndMs = 1400,
        Continuations = new System.Collections.Generic.List<NoteContinuation> { new() { OnsetMs = 1500, EndMs = 2000, StringIndex = stringIndex, Fret = to } },
    };

    private static NoteEvent[] SlideSong() => new[]
    {
        new NoteEvent { OnsetMs = 0, DurationMs = 1000, StringIndex = 3, Fret = 0, Midi = 50 },
        Slid(1, 10, 9), Slid(2, 8, 7),
        new NoteEvent { OnsetMs = 2000, DurationMs = 500, StringIndex = 1, Fret = 7, Midi = 47 },
        new NoteEvent { OnsetMs = 2000, DurationMs = 500, StringIndex = 2, Fret = 5, Midi = 45 },
    };

    [Fact]
    public void LegatoTargetsAppearAsSlideCuesInOrder()
    {
        var notes = SlideSong();
        var snapshot = new InstrumentPlaybackSnapshot();

        // On the open string: next 10/8, then the slide to 9/7 (depth 1), then 7/5 (depth 2).
        InstrumentPlaybackLists.Fill(snapshot, notes, 500, previewHorizon: 6);
        Assert.Equal(new[] { 10, 8 }, snapshot.Next.Select(n => n.Fret).ToArray());
        Assert.Equal(new[] { (9, 1), (7, 1) }, snapshot.Cues.Select(c => (c.Fret, c.Depth)).ToArray());
        Assert.Equal(new[] { (7, 2), (5, 2) }, snapshot.Upcoming.Select(n => n.Fret).Zip(snapshot.UpcomingDepth).ToArray());

        // On 10/8 before the glide ends: the slide is the next movement, 7/5 after it. (Now lists the sounding notes newest index first.)
        InstrumentPlaybackLists.Fill(snapshot, notes, 1200, previewHorizon: 6);
        Assert.Equal(new[] { 8, 10 }, snapshot.NowFrets.ToArray());
        Assert.Empty(snapshot.Next);
        Assert.Equal(new[] { (8, 7, 0), (10, 9, 0) }, snapshot.Cues.Select(c => (c.FromFret, c.Fret, c.Depth)).ToArray());
        Assert.Equal(new[] { 1, 1 }, snapshot.UpcomingDepth.ToArray());

        // Landed: the sounding notes show 9/7 and 7/5 is next.
        InstrumentPlaybackLists.Fill(snapshot, notes, 1450, previewHorizon: 6);
        Assert.Equal(new[] { 7, 9 }, snapshot.NowFrets.ToArray());
        Assert.Empty(snapshot.Cues);
        Assert.Equal(new[] { 7, 5 }, snapshot.Next.Select(n => n.Fret).ToArray());
    }

    [Fact]
    public void ASlideLandingChangesTheSnapshotAndIsTheNextChange()
    {
        var notes = SlideSong();
        var before = new InstrumentPlaybackSnapshot();
        var after = new InstrumentPlaybackSnapshot();

        InstrumentPlaybackLists.Fill(before, notes, 1200, previewHorizon: 6);
        InstrumentPlaybackLists.Fill(after, notes, 1450, previewHorizon: -1);
        Assert.Equal(1400, InstrumentPlaybackLists.NextChangeMs(before, notes, 1200));
        // The merged 9/7 at 1500 does not move the dot again: the next change is the notes' end.
        Assert.Equal(2000, InstrumentPlaybackLists.NextChangeMs(after, notes, 1450));

        // Without the look-ahead only the frets differ: the same notes at another fret are a change, so the pane repaints at the landing.
        var stillBefore = new InstrumentPlaybackSnapshot();
        InstrumentPlaybackLists.Fill(before, notes, 1200, previewHorizon: -1);
        InstrumentPlaybackLists.Fill(stillBefore, notes, 1390, previewHorizon: -1);
        Assert.True(before.SameNotesAs(stillBefore));
        Assert.False(before.SameNotesAs(after));
    }

    [Fact]
    public void FillWithSlidesAllocatesNothingOnceWarm()
    {
        var notes = Enumerable.Range(0, 100).SelectMany(i => new[] { Shifted(Slid(1, 10, 9), i * 2000), Shifted(Slid(2, 8, 7), i * 2000) }).ToArray();
        var snapshot = new InstrumentPlaybackSnapshot();
        for (var frame = 0; frame < 1000; frame++)
            InstrumentPlaybackLists.Fill(snapshot, notes, frame * 16.7, previewHorizon: 6);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 1000; frame++)
        {
            InstrumentPlaybackLists.Fill(snapshot, notes, frame * 16.7, previewHorizon: 6);
            InstrumentPlaybackLists.NextChangeMs(snapshot, notes, frame * 16.7);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    private static NoteEvent Shifted(NoteEvent note, double byMs)
    {
        note.OnsetMs += byMs;
        note.SlideStartMs += byMs;
        note.SlideEndMs += byMs;
        foreach (var c in note.Continuations!) { c.OnsetMs += byMs; c.EndMs += byMs; }
        return note;
    }
}
