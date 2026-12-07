using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Playback;
using TabForge.Presenters;
using TabForge.Presets;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the strings moving with the techniques that change their pitch: the pitch curve each note records for the fretboard (bend, vibrato,
//   tremolo bar, never a slide), how far that pushes or sways a string, the view reading it at the playback time, the drawing, and the setting.
// Tests: this class.
public sealed class FretboardTechniqueMotionTests
{
    private static ScoreTimeline Build(Action<TabNote, TabCell> shape, int fret = 7)
    {
        var song = new SongProject { Title = "T", Tempo = 120 };
        var track = new TrackModel
        {
            Name = "Lead", Kind = TrackKind.Guitar, MidiChannel = 0,
            StringTunings = new List<int> { 64, 59, 55, 50, 45, 40 }, Measures = TemplateFactory.Measures(1)
        };
        song.Tracks.Add(track);
        var cell = track.Measures[0].Cells[0];
        cell.DurationDenominator = 1;   // a whole note: two seconds at 120
        var note = new TabNote { StringIndex = 1, Fret = fret, MidiValue = track.PitchOf(1, fret) };
        shape(note, cell);
        cell.Notes.Add(note);
        return MidiTimelineBuilder.Build(song, new PlaybackOptions { StartBar = 0 });
    }

    private static void BendUp(TabNote note, TabCell _)
    {
        note.BendPoints = new List<BendPointModel> { new() { Offset = 0, Value = 0 }, new() { Offset = 60, Value = 4 } };   // a whole tone
        note.BendTypeName = "Bend";
        note.Techniques.Add("Bend");
    }

    [Fact]
    public void ABentNoteRecordsTheFingersBendAsTheWheelPlaysIt()
    {
        var note = Assert.Single(Build(BendUp).Notes);
        Assert.NotNull(note.Motion);
        var (start, _, _) = FretboardStringMotion.At(note.Motion, note.OnsetMs, note.EndMs);
        var (held, bar, _) = FretboardStringMotion.At(note.Motion, note.OnsetMs + note.DurationMs * 0.75, note.EndMs);
        Assert.Equal(0, start, 2);
        Assert.Equal(2, held, 2);                                   // the plain bend reaches its tone by the middle of the note and holds it
        Assert.Equal(0, bar);
        Assert.Equal(default, FretboardStringMotion.At(note.Motion, note.EndMs, note.EndMs));   // released when the note ends
    }

    [Fact]
    public void VibratoShakesTheStringAtTheSpeedItIsHeard()
    {
        var note = Assert.Single(Build((n, _) => n.Techniques.Add("Vibrato")).Notes);
        Assert.NotNull(note.Motion);
        var finger = note.Motion!.Select(s => (double)s.Vibrato).ToList();
        Assert.Contains(finger, f => f > 0.05);
        Assert.Contains(finger, f => f < -0.05);
        var crossings = finger.Zip(finger.Skip(1)).Count(p => p.First < 0 && p.Second >= 0);
        Assert.InRange(crossings, 4, 40);                           // several shakes a second over two seconds
        Assert.All(note.Motion, s => Assert.Equal(0, s.Bar));
        Assert.All(note.Motion, s => Assert.Equal(0, s.Finger));     // a shake, not a bend
        // and a subtle one: a normal vibrato moves the string a small share of a string gap
        Assert.All(note.Motion, s => Assert.True(Math.Abs(FretboardStringMotion.VibratoReach(s.Vibrato)) <= 0.15));
    }

    [Fact]
    public void ATremoloBarDiveRecordsTheBarNotTheFinger()
    {
        var note = Assert.Single(Build((n, _) => { n.Techniques.Add("TremBar"); n.Techniques.Add("TremBarDive"); }).Notes);
        Assert.NotNull(note.Motion);
        Assert.Contains(note.Motion!, s => s.Bar < -1);
        Assert.All(note.Motion!, s => Assert.Equal(0, s.Finger));
    }

    [Fact]
    public void APlainNoteAndASlideRecordNoMotion()
    {
        Assert.Null(Assert.Single(Build((_, _) => { }).Notes).Motion);
        Assert.Null(Assert.Single(Build((n, _) => n.Techniques.Add("SlideOutUp")).Notes).Motion);
    }

    [Fact]
    public void ABendPushesTheStringAsFarAsItsPitchNeeds()
    {
        Assert.Equal(FretboardStringMotion.WholeToneReach, FretboardStringMotion.BendReach(2), 6);
        Assert.Equal(0, FretboardStringMotion.BendReach(0));
        Assert.True(FretboardStringMotion.BendReach(1) < FretboardStringMotion.BendReach(2));
        Assert.True(FretboardStringMotion.BendReach(2) - FretboardStringMotion.BendReach(1) < FretboardStringMotion.BendReach(1));   // the stretch grows faster than the push
        Assert.Equal(-FretboardStringMotion.BendReach(0.3), FretboardStringMotion.BendReach(-0.3), 6);
        Assert.Equal(FretboardStringMotion.MaxReach, FretboardStringMotion.BendReach(40));
        // smooth through the rest position, so a vibrato does not snap
        Assert.True(Math.Abs(FretboardStringMotion.BendReach(0.01)) < 0.03);
    }

    [Fact]
    public void ADiveSlackensTheStringsAndAPullUpKeepsThemStraight()
    {
        Assert.Equal(0, FretboardStringMotion.Sway(0, 100, 0, 6));
        Assert.Equal(0, FretboardStringMotion.Sway(2, 100, 0, 6));
        var deep = Enumerable.Range(0, 200).Max(ms => Math.Abs(FretboardStringMotion.Sway(-12, ms * 5, 3, 6)));
        var shallow = Enumerable.Range(0, 200).Max(ms => Math.Abs(FretboardStringMotion.Sway(-2, ms * 5, 3, 6)));
        Assert.InRange(deep, FretboardStringMotion.FullDiveSway * 0.9, FretboardStringMotion.FullDiveSway);
        Assert.True(shallow < deep && shallow > 0);
        Assert.NotEqual(FretboardStringMotion.Sway(-12, 300, 0, 6), FretboardStringMotion.Sway(-12, 300, 5, 6));   // the strings sway on their own
    }

    [Fact]
    public void MotionIsReadBetweenSamplesAndHeldThroughATie()
    {
        var motion = new List<StringMotionSample> { new(100, 0, 0), new(200, 2, 0), new(300, 2, -1) };
        Assert.Equal(default, FretboardStringMotion.At(motion, 50, 1000));
        Assert.Equal(1, FretboardStringMotion.At(motion, 150, 1000).Finger, 6);
        Assert.Equal(-0.5, FretboardStringMotion.At(motion, 250, 1000).Bar, 6);
        Assert.Equal((2.0, -1.0, 0.0), FretboardStringMotion.At(motion, 900, 1000));
        Assert.Equal(0.5, FretboardStringMotion.Eased(new List<StringMotionSample> { new(0, 0, 0), new(100, 1, 0) }, 100, 1000).Finger, 6);   // eased over the window
        Assert.Equal(default, FretboardStringMotion.At(null, 150, 1000));
    }

    private static InstrumentPanelView View(bool motion)
    {
        var view = new InstrumentPanelView();
        view.Look = FretboardSettingsBinding.Look.From(new AppSettings { Editing = new EditingSettings { FretboardTechniqueMotion = motion } });
        view.Show(DemoSongFactory.Create().Tracks[0], Array.Empty<InstrumentLitNotes.Lit>());
        return view;
    }

    private static NoteEvent[] BentAndDived() => new[]
    {
        new NoteEvent { OnsetMs = 1000, DurationMs = 1000, StringIndex = 1, Fret = 7,
            Motion = new List<StringMotionSample> { new(1000, 0, 0), new(1500, 2, 0), new(2000, 2, 0) } },
        new NoteEvent { OnsetMs = 1000, DurationMs = 1000, StringIndex = 4, Fret = 5,
            Motion = new List<StringMotionSample> { new(1000, 0, 0), new(1500, 0, -12), new(2000, 0, -12) } },
    };

    [AvaloniaFact]
    public void TheViewMovesTheSoundingStringAndTheBarSlackensEveryString()
    {
        var view = View(motion: true);
        view.ShowPlayback(BentAndDived(), 1600);
        Assert.Equal(FretboardStringMotion.WholeToneReach, view.StringMotion(1).Bend, 6);
        Assert.Equal(0, view.StringMotion(0).Bend);
        var sways = Enumerable.Range(0, 6).Select(i => view.StringMotion(i).Sway).ToList();
        Assert.True(sways.Count(s => s != 0) >= 5);                 // the dive slackens strings that are not sounding too
        view.ShowPlayback(BentAndDived(), 2100);
        Assert.Equal(default, view.StringMotion(1));                // the note ended: the string is straight again
    }

    [AvaloniaFact]
    public void TurnedOffTheStringsStayStill()
    {
        var view = View(motion: false);
        view.ShowPlayback(BentAndDived(), 1600);
        Assert.All(Enumerable.Range(0, 6), i => Assert.Equal(default, view.StringMotion(i)));
        Assert.True(new EditingSettings().FretboardTechniqueMotion);   // on by default
    }

    [AvaloniaFact]
    public void TheLegendsSwitchRowTurnsTheAnimationOffAndOnAtOnce()
    {
        var settings = new AppSettings();
        var saves = 0;
        var score = new ScorePreviewView();
        score.Show(new TabForge.Documents.SongDocument(() => null) { Project = DemoSongFactory.Create() });
        var strip = new InstrumentPanelStrip(score) { NoteColourStore = (() => settings, () => saves++) };
        strip.Panel.Look = FretboardSettingsBinding.Look.From(settings);
        var window = new Window { Width = 1300, Height = 260, Content = strip };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        strip.Refresh();
        var button = strip.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "FretboardTechniqueMotionSwitch");
        var knob = strip.GetLogicalDescendants().OfType<TabForge.Avalonia.Platform.Controls.LargeSwitch>().Single();
        Assert.True(button.IsVisible);
        Assert.True(knob.IsChecked);
        Assert.DoesNotContain(strip.GetLogicalDescendants().OfType<Button>(), b => b.Name == "FretboardTechniqueMotionButton");   // the old button under the X is gone
        Assert.Contains(": on", ToolTip.GetTip(button) as string);

        button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(settings.Editing.FretboardTechniqueMotion);
        Assert.Equal(1, saves);
        strip.Panel.Look = FretboardSettingsBinding.Look.From(settings);   // what the settings binding does on the save
        strip.Refresh();
        Assert.Contains(": off", ToolTip.GetTip(button) as string);
        Assert.False(knob.IsChecked);

        button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(settings.Editing.FretboardTechniqueMotion);
        window.Close();
    }

    [AvaloniaFact]
    public void ABentStringIsPushedTowardTheMiddleOfTheNeckAtTheFret()
    {
        var layout = FretboardGeometryRules.Compute(new FretboardGeometryRules.Input(6, 24, 24, 1, false, 0), new UiRect(0, 0, 1100, 200));
        var anchor = FretboardGeometryRules.FretX(layout, 7);
        foreach (var (stringIndex, down) in new[] { (0, true), (5, false) })
        {
            var draw = new InstrumentFretNumberTests.RecordingDrawContext();
            var scene = new FretboardScene(draw, _ => default, layout, FretboardStyles.DefaultLook, false, new FretboardAssets(), new FretboardInlayPlan());
            FretboardArtist.DrawStrings(scene, i => i == stringIndex ? (0, 7, 0) : default, i => i == stringIndex ? (1.0, 0) : default);
            var y = FretboardGeometryRules.StringY(layout, stringIndex);
            var pushed = y + (down ? 1 : -1) * layout.StringGap;
            Assert.Contains(draw.LineOps, l => Math.Abs(l.X2 - anchor) < 0.5 && Math.Abs(l.Y2 - pushed) < 0.5);   // the kink sits at the fret
        }
    }
}
