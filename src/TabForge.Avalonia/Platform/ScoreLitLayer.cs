// Owns: the layer between the score page and its playhead that shows the playing state: the lit notes and the playing-bar band, redrawn on a note change
//   so the page itself stays retained during playback.
// Does not own: which notes are lit (ScorePlayState), the drawing (ScoreGeometryProbe.DrawLitSystems), when it repaints (ScorePlayheadBinding, ScorePreviewView).
// Tests: TabForge.Avalonia.Tests.ScoreFollowContinuousPlayTests.
// Threads: UI thread only.
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TabForge.Score;

namespace TabForge.Avalonia.Platform;

internal sealed class ScoreLitLayer : Control
{
    private readonly ScoreGeometryProbe _probe;
    private readonly AvaloniaDrawContext _draw;
    private readonly Func<double> _zoom;

    public ScoreLitLayer(ScoreGeometryProbe probe, AvaloniaDrawContext draw, Func<double> zoom)
    {
        (_probe, _draw, _zoom) = (probe, draw, zoom);
        IsHitTestVisible = false;
    }

    // Recorded as one native picture: every playhead frame crosses the lit bars, and the render thread replays a picture without a managed call per node.
    // No tiles: the layer changes with every note, so a kept raster would never be reused.
    public override void Render(DrawingContext context)
    {
        if (!_probe.Play.Active) return;
        RetainedPicture.Draw(context, new Rect(Bounds.Size), RetainedPicture.OptionsOf(this), null, _drawLit ??= DrawLit, tiles: false);
    }

    private Action<DrawingContext>? _drawLit;

    private void DrawLit(DrawingContext layer)
    {
        var zoom = _zoom();
        using (layer.PushTransform(Matrix.CreateScale(zoom, zoom)))
            _probe.DrawLitSystems(_draw.Use(layer));
    }
}
