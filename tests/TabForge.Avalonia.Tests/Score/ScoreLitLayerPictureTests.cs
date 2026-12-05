using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Documents;
using TabForge.Playback;
using TabForge.Presets.FullDemoSong;
using TabForge.Score;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the lit-note layer drawn as one native picture: a headless render of a lit bar is byte-equal to the same bar drawn with direct Avalonia calls.
// Does not own: what is lit (ScorePlayStateTests), when the layer repaints (ScoreFollowContinuousPlayTests).
// Tests: TabForge.Avalonia.Platform.ScoreLitLayer, TabForge.Avalonia.Platform.RetainedPicture (tiles: false).
public class ScoreLitLayerPictureTests
{
    // The layer's drawing as it was before the picture: the lit systems straight into the control's render data.
    private sealed class DirectLitLayer(ScoreGeometryProbe probe, Func<double> zoom) : Control
    {
        private readonly AvaloniaDrawContext _draw = new();

        public override void Render(DrawingContext context)
        {
            if (!probe.Play.Active) return;
            var z = zoom();
            using (context.PushTransform(Matrix.CreateScale(z, z)))
                probe.DrawLitSystems(_draw.Use(context));
        }
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static byte[] Pixels(Window window)
    {
        Settle(window);
        using (window.CaptureRenderedFrame()) { }   // the first frame after a change can be the one before it
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window rendered no frame.");
        using var locked = frame.Lock();
        var bytes = new byte[locked.RowBytes * locked.Size.Height];
        Marshal.Copy(locked.Address, bytes, 0, bytes.Length);
        return bytes;
    }

    [AvaloniaFact]
    public void ALitBarDrawnAsAPictureIsByteEqualToItsDirectDrawing()
    {
        var score = new ScorePreviewView();
        var scoreWindow = new Window { Content = new ScrollViewer { Content = score }, Width = 900, Height = 400 };
        scoreWindow.Show();
        var project = FullDemoSongFactory.Create();
        score.Show(new SongDocument(() => null) { Project = project });
        Settle(scoreWindow);
        var timeline = MidiTimelineBuilder.Build(project, new PlaybackOptions());
        var note = timeline.NotesFor(0).First();
        score.Probe.Play.Set(timeline, 0, note.Bar, note.Cell, 0.3, note.OnsetMs + 1);

        var host = new Window { Width = 900, Height = 400 };
        host.Show();
        try
        {
            var systems = score.Probe.LitSystemDrawCount;
            host.Content = new ScoreLitLayer(score.Probe, new AvaloniaDrawContext(), () => score.Zoom);
            var picture = Pixels(host);
            Assert.True(score.Probe.LitSystemDrawCount > systems, "the picture layer drew no lit system");

            systems = score.Probe.LitSystemDrawCount;
            host.Content = new DirectLitLayer(score.Probe, () => score.Zoom);
            var direct = Pixels(host);
            Assert.True(score.Probe.LitSystemDrawCount > systems, "the direct layer drew no lit system");

            Assert.Contains(direct, b => b != direct[0]);   // the lit bar is on screen, not an empty window
            Assert.Equal(direct.Length, picture.Length);
            var first = Enumerable.Range(0, direct.Length).FirstOrDefault(i => direct[i] != picture[i], -1);
            Assert.True(first < 0, $"the pictures differ first at byte {first} of {direct.Length}");
        }
        finally
        {
            host.Close();
            scoreWindow.Close();
        }
    }
}
