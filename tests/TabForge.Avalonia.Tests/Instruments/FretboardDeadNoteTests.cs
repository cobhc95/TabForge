using System;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Platform;
using TabForge.Models;
using TabForge.Playback;
using TabForge.Presenters;
using TabForge.Presets;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: a dead note at the score cursor is lit as a dead note (the fretboard draws it as a ring with an X) and lights no keyboard key; during
/// playback a dead note is drawn with the same X while it sounds and while it fades as a recent note, never as a numbered dot.
/// Does not own: the look of the mark (InstrumentPanelView.Labels, checked by eye in the parity captures) or the sound of dead notes.
/// Tests: TabForge.Avalonia.Tests.FretboardDeadNoteTests.
/// </summary>
public sealed class FretboardDeadNoteTests
{
    private const int DeadString = 0;
    private const int DeadFret = 3;

    [AvaloniaFact]
    public void DeadNoteAtTheCursorIsLitAsDeadAndSoundsNoKey()
    {
        var track = DemoSongFactory.Create().Tracks[0];
        var cell = track.Measures[0].Cells[0];
        cell.IsRest = false;
        cell.Notes.Clear();
        cell.Notes.Add(new TabNote { StringIndex = DeadString, Fret = DeadFret, Dead = true });

        var lit = InstrumentLitNotes.At(track, 0, 0);

        var dead = Assert.Single(lit);
        Assert.True(dead.Dead);
        Assert.Equal((DeadString, DeadFret), (dead.StringIndex, dead.Fret));
        var keyboard = new InstrumentPanelView { Kind = InstrumentPanelKind.Keyboard };
        keyboard.Show(track, lit);
        Assert.DoesNotContain(dead.Midi, keyboard.LitMidis());
    }

    [AvaloniaTheory]
    [InlineData(200)]    // sounding
    [InlineData(1500)]   // released: the marker kept at the rest (and the recent note, when the look shows it)
    public void DeadNoteDuringPlaybackIsDrawnAsAnX(double nowMs)
    {
        var view = new InstrumentPanelView();
        view.Show(DemoSongFactory.Create().Tracks[0], Array.Empty<InstrumentLitNotes.Lit>());
        view.Measure(new Size(1300, 180));
        view.Arrange(new Rect(0, 0, 1300, 180));
        var at = FretboardGeometryRules.PositionOfTab(view.FretboardLayout(), DeadString, DeadFret);

        InstrumentFretNumberTests.RecordingDrawContext Draw(bool dead)
        {
            view.ShowPlayback(null, 0);
            view.ShowPlayback(new[] { new NoteEvent { OnsetMs = 0, DurationMs = 1000, StringIndex = DeadString, Fret = DeadFret, Midi = 67, Dead = dead } }, nowMs);
            var draw = new InstrumentFretNumberTests.RecordingDrawContext();
            view.Draw(draw, false);
            return draw;
        }
        int CrossArms(InstrumentFretNumberTests.RecordingDrawContext d) => d.LineOps.Count(l => l.X1 != l.X2 && l.Y1 != l.Y2
            && Math.Abs((l.X1 + l.X2) / 2 - at.X) < 1e-6 && Math.Abs((l.Y1 + l.Y2) / 2 - at.Y) < 1e-6);
        bool FilledDot(InstrumentFretNumberTests.RecordingDrawContext d) => d.Ellipses.Any(e => e.X == at.X && e.Y == at.Y && e.Fill is not null);

        var plain = Draw(dead: false);
        var deadNote = Draw(dead: true);
        Assert.Equal(0, CrossArms(plain));
        Assert.Contains(plain.Ellipses, e => e.X == at.X && e.Y == at.Y);   // the numbered marker (a filled dot, or the released ring at a rest)
        Assert.True(CrossArms(deadNote) >= 2, "two arms of an X per dead marker (a released note at a rest is drawn as released and as recent)");
        Assert.False(FilledDot(deadNote), "a dead note shows the X, not a numbered dot");
        Assert.True(deadNote.Texts.Count < plain.Texts.Count, "no fret number is drawn on a dead note");
    }
}
