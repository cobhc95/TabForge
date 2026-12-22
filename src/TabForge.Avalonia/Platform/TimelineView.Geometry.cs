using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using TabForge.Avalonia.Features.Recording.Presenter;
using TabForge.Avalonia.Features.Recording.View;
using TabForge.Avalonia.Platform;
using TabForge.Audio;
using TabForge.Features.Recording.Rules;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Presenters;
using TabForge.Services.Clips;
using TabForge.Services.Sections;
using TabForge.Services.Timeline;

namespace TabForge.Avalonia.Platform;

// Owns: the timeline's hit-testing, geometry, clip selection and row height queries.
// Does not own: the rest of the class (see the main file).
// Tests: no dedicated test class.
public sealed partial class TimelineView
{
    public int BarAtX(double x) => TimelineGeometryRules.BarAt(_boundaries, x);

    /// <summary>Raised when <see cref="HoverRow"/> changes, so the track header column repaints its row too.</summary>
    public event Action? HoverRowChanged;

    /// <summary>Raised when the rows were rebuilt (a new stretch, height or track list): the header column measures and arranges again at once.</summary>
    public event Action? RowsChanged;

    private void SetHoverClip((int Row, int Index)? clip)
    {
        if (clip == HoverClip) return;
        HoverClip = clip;
        // A clip whose file could not be read says why on hover.
        var failed = clip is { } hit && hit.Row < _song.Tracks.Count && hit.Index < _song.Tracks[hit.Row].AudioClips.Count && _song.Tracks[hit.Row].AudioClips[hit.Index] is { IsMidi: false } audio
            && Waveforms.StatusOf(audio).State == WaveState.Failed;
        var missing = failed && Waveforms.StatusOf(_song.Tracks[clip!.Value.Row].AudioClips[clip.Value.Index]).IsMissing;
        global::Avalonia.Controls.ToolTip.SetTip(this, missing ? TimelineWaveforms.MissingTip : failed ? TimelineWaveforms.FailedTip : null);
        InvalidateVisual();
    }

    private void SetHoverRow(int row)
    {
        if (row == HoverRow) return;
        HoverRow = row;
        InvalidateVisual();
        HoverRowChanged?.Invoke();
    }

    /// <summary>The track row under <paramref name="y"/> (scrolled), or -1 over the ruler, sections, master lane, Add track strip and below the rows.</summary>
    public int RowAtY(double y) => y < TrackRowsTop || y >= TrackRowsBottom ? -1 : ArrangementRowPresenter.RowIndexAt(_rows, y - RulerHeight - SectionHeight + _rowScrollOffset);

    /// <summary>The tab cell (track row, bar) at <paramref name="x"/>, <paramref name="y"/>, or null over anything else (the ruler, a section, a lane band, a track without notation, the empty grid).</summary>
    public (int Row, int Bar)? TabCellAt(double x, double y)
    {
        var row = RowAtY(y);
        var bar = row >= 0 && IsOverNotationBand(y, row) ? BarAtX(x) : -1;
        return bar >= 0 && bar < BarCount && row < _song.Tracks.Count && _song.Tracks[row].HasNotation ? (row, bar) : null;
    }

    /// <summary>Whether <paramref name="y"/> is over the tab (notation band) of <paramref name="row"/>; the audio lanes and the armed strip in them are not the tab.</summary>
    public bool IsOverNotationBand(double y, int row) => row >= 0 && row < _rows.Count && y >= RowTop(row) && y < RowTop(row) + NotationHeightOf(row);

    /// <summary>Shows the hover row under <paramref name="y"/> (-1 clears it); the header column calls it for its pointer.</summary>
    public void HoverRowAtY(double y) => SetHoverRow(RowAtY(y));

    /// <summary>Where a resize drag shows its section's edges before the release: the sorted section index and the bars it would span (no model change until the drop).</summary>
    internal (int Index, int Start, int End)? SectionResizePreview { get; set; }

    /// <summary>The first bar and the exclusive end bar of section <paramref name="i"/>, as drawn (a resize in progress shows its preview).</summary>
    private (int Start, int End) SectionBars(int i) =>
        SectionResizePreview is { } p && p.Index == i ? (p.Start, p.End) : (Math.Clamp(_sections[i].MeasureIndex, 0, BarCount), SectionLayout.End(_sections, i, BarCount));

    internal int SectionEndBar(int i) => SectionLayout.End(_sections, i, BarCount);

    /// <summary>Width (px) of the grab zone inside each side edge of a section chip.</summary>
    internal const double SectionEdgeZone = 10;

    /// <summary>The section chip edge under (<paramref name="x"/>, <paramref name="y"/>): the section's sorted index and which side, inside the 10 px zone at the chip's left/right edge; null elsewhere (the middle moves the section).</summary>
    internal (int Index, bool Right)? SectionEdgeAt(double x, double y)
    {
        if (DragSection >= 0 || SectionResizePreview is not null || y < RulerHeight + 1 || y >= RulerHeight + SectionHeight - 3) return null;
        for (var i = 0; i < _sections.Count; i++)
        {
            var start = Math.Clamp(_sections[i].MeasureIndex, 0, BarCount);
            var end = SectionLayout.End(_sections, i, BarCount);
            if (end <= start) continue;
            var left = BarX(start) + 1;
            var right = BarX(end) - 1;   // the chip's edges as DrawSections draws them
            if (x < left || x > right) continue;
            var zone = Math.Min(SectionEdgeZone, (right - left) / 2);
            return x - left <= zone ? (i, false) : right - x <= zone ? (i, true) : null;
        }
        return null;
    }

    private (int Index, bool Right)? _hoverSectionEdge;

    /// <summary>The chip edge shown with a thin highlight (hover, or the edge being dragged); repaints only on change.</summary>
    internal (int Index, bool Right)? HoverSectionEdge
    {
        get => _hoverSectionEdge;
        set { if (_hoverSectionEdge == value) return; _hoverSectionEdge = value; InvalidateVisual(); }
    }

    public SectionSlot[] SectionSlots()
    {
        var slots = new List<SectionSlot>();
        for (var i = 0; i < _sections.Count; i++)
        {
            var start = Math.Clamp(_sections[i].MeasureIndex, 0, BarCount);
            var end = SectionLayout.End(_sections, i, BarCount);
            if (end > start) slots.Add(new SectionSlot(i, start, BarX(start) + 1, RulerHeight + 1, Math.Max(2, BarX(end) - BarX(start) - 2), SectionHeight - 4));
        }
        return slots.ToArray();
    }

    private int _selectedRow = -1;

    /// <summary>The row of the selected track (the document's TrackIndex); its lane is tinted and the playhead arrow sits on it. Redraws only on change.</summary>
    public int SelectedRow
    {
        get => _selectedRow;
        set { if (_selectedRow == value) return; _selectedRow = value; InvalidateVisual(); PlayheadLayer.Redraw(); }
    }

    public int BarCount => _boundaries.Length - 1;
    public int RowCount => _rows.Count;
    public int SectionCount => _sections.Count;
    public double BarX(int bar) => TimelineGeometryRules.XOfBar(_boundaries, bar);

    /// <summary>The written-bar grid the bar-span file ghost continues past the song's end at: the last bar's width (the timeline's own ghost-bar rule), so a groove that appends bars there previews at its full length.</summary>
    internal double BarWidthAtEnd => BarCount > 0 ? _boundaries[^1] - _boundaries[^2] : BarUnitWidth * _zoomFactor;

    /// <summary>The x span of <paramref name="bars"/> written bars from <paramref name="startBar"/>, continued past the song's end at the last bar's width.</summary>
    internal (double X1, double X2) BarSpanX(int startBar, int bars)
    {
        var endBar = startBar + Math.Max(1, bars);
        var x2 = endBar <= BarCount ? BarX(endBar) : BarX(BarCount) + (endBar - BarCount) * BarWidthAtEnd;
        return (BarX(startBar), x2);
    }

    /// <summary>The x of a song time in seconds: the bar that holds it, at the same fraction of the bar's width as the playhead uses.</summary>
    public double XOfSeconds(double seconds)
    {
        var (bar, fraction) = AudioClipTimelineRules.BarAtSeconds(RenderTiming(), AudioClipTimelineRules.BarCount(_song), seconds);
        if (bar >= BarCount) return ContinuesPastEnd ? ExtraXOfSeconds(seconds) : _boundaries[^1];
        var left = BarX(bar);
        return left + (_boundaries[bar + 1] - left) * fraction;
    }

    /// <summary>The song time in seconds under <paramref name="x"/>: the inverse of <see cref="XOfSeconds"/>, within the bars drawn.</summary>
    public double SecondsOfX(double x)
    {
        if (BarCount == 0) return 0;
        if (x > _boundaries[^1] && ContinuesPastEnd) return ExtraSecondsOfX(x);
        var bar = Math.Clamp(BarAtX(x), 0, BarCount - 1);
        var left = BarX(bar);
        var width = _boundaries[bar + 1] - left;
        return AudioClipTimelineRules.SecondsAtBar(RenderTiming(), bar, width > 0 ? (x - left) / width : 0);
    }
    /// <summary>
    /// <see cref="SecondsOfX"/> at the pass nearest to <paramref name="referenceSec"/> (performed seconds) instead of the first one: a repeated bar is drawn once,
    /// so a clip drag that holds a time of a later pass reads the pointer in that pass (see <see cref="AudioClipTimelineRules.SecondsAtBarNear"/>).
    /// </summary>
    public double SecondsOfXNear(double x, double referenceSec)
    {
        if (BarCount == 0) return 0;
        if (x > _boundaries[^1] && ContinuesPastEnd) return ExtraSecondsOfX(x);
        var bar = Math.Clamp(BarAtX(x), 0, BarCount - 1);
        var left = BarX(bar);
        var width = _boundaries[bar + 1] - left;
        return AudioClipTimelineRules.SecondsAtBarNear(RenderTiming(), bar, width > 0 ? (x - left) / width : 0, referenceSec);
    }
    /// <summary>
    /// <see cref="SecondsOfX"/> read along the pass that holds <paramref name="referenceSec"/>, continuous across repeat signs and volta bars (see
    /// <see cref="AudioClipTimelineRules.SecondsAtBarAlong"/>): a clip drag moves by the pointer's distance and never jumps to another pass or to 0.
    /// </summary>
    public double SecondsOfXAlong(double x, double referenceSec)
    {
        if (BarCount == 0) return 0;
        if (x > _boundaries[^1] && ContinuesPastEnd) return ExtraSecondsOfX(x);
        var bar = Math.Clamp(BarAtX(x), 0, BarCount - 1);
        var left = BarX(bar);
        var width = _boundaries[bar + 1] - left;
        return AudioClipTimelineRules.SecondsAtBarAlong(RenderTiming(), bar, width > 0 ? (x - left) / width : 0, referenceSec);
    }
    /// <summary>The audio clips the timeline has selected (the white outlines), in the order they were added; the selection model holds them.</summary>
    public IReadOnlyList<TimelineClipSelection> SelectedClips => FocusModel.Clips;
    /// <summary>True when <paramref name="clip"/> is one of the selected clips.</summary>
    public bool IsClipSelected(AudioClip clip)
    {
        var clips = FocusModel.Clips;
        for (var i = 0; i < clips.Count; i++)
            if (ReferenceEquals(clips[i].Clip, clip)) return true;
        return false;
    }
    /// <summary>Ctrl+click: adds the clip to the selected clips, or takes it out when it is already one of them.</summary>
    public void ToggleClip(TimelineClipSelection clip)
    {
        var next = FocusModel.Clips.Where(c => !ReferenceEquals(c.Clip, clip.Clip)).ToList();
        var added = next.Count == FocusModel.Clips.Count;
        if (added) next.Add(clip);
        FocusModel.SetClips(next);
        if (added) FocusModel.SetFocus(FocusTarget.Clips);
        DropStaleSplitMarker();
        InvalidateVisual();
    }
    /// <summary>Selects exactly these clips (a paste or duplicate leaves its copies selected); the edit keys go to the clips when there are any.</summary>
    public void SelectClips(IEnumerable<TimelineClipSelection> clips)
    {
        FocusModel.SetClips(clips);
        if (FocusModel.Clips.Count > 0) FocusModel.SetFocus(FocusTarget.Clips);
        DropStaleSplitMarker();
        InvalidateVisual();
    }
    /// <summary>The split marker only lives inside a selected clip: a selection of other clips (or none) ends it.</summary>
    internal void DropStaleSplitMarker()
    {
        if (LaneCursor is { } cursor && !cursor.InsideClip(FocusModel.Clips.Select(c => c.Clip))) LaneCursor = null;
    }
    /// <summary>The first selected clip (the one the clip keys act on) or null; setting it selects that clip alone (null: none).</summary>
    public TimelineClipSelection? SelectedClip
    {
        get => FocusModel.Clips.Count > 0 ? FocusModel.Clips[0] : null;
        set
        {
            var newlySelected = value is not null && SelectedClip?.Clip.Id != value.Clip.Id;
            FocusModel.SetClips(value is null ? Array.Empty<TimelineClipSelection>() : new[] { value });
            if (newlySelected) FocusModel.SetFocus(FocusTarget.Clips);   // selecting a clip puts the edit keys on clips (a restore re-selecting the same clip keeps the focus)
            DropStaleSplitMarker();
            InvalidateVisual();
        }
    }
    /// <summary>Which pass of each repeat region the timeline shows (the pill picker's choice per region, default pass 1).
    /// View state only: never saved, never undone. Reset when the song reloads.</summary>
    public RepeatViewState RepeatShown { get; } = new();
    /// <summary>The repeat map and clip folds of the performed order, kept between frames.</summary>
    internal TimelineFoldCache Folds { get; } = new();
    /// <summary>The repeat region whose pass popover floats above its lane (all its pills), or null when it is closed.
    /// S3 opens and closes it; S2 only draws it.</summary>
    public RepeatRegion? PickerPopoverRegion { get; set; }
    private SongTimingMeasure? _renderTiming;
    private int _renderTimingRevision;

    /// <summary>The song's timing, kept while the song is unchanged: every clip edge of a paint and every pointer move of a drag asks for it.</summary>
    internal SongTimingMeasure RenderTiming()
    {
        var revision = Song.ContentRevision;
        if (_renderTiming is null || _renderTimingRevision != revision)
        {
            _renderTiming = SongExtent.Timing(Song);
            _renderTimingRevision = revision;
        }
        return _renderTiming;
    }

    /// <summary>The repeat regions of the song now, in bar order (derived from the performed bar order).</summary>
    public IReadOnlyList<RepeatRegion> RepeatRegionsNow() => Folds.MapOf(RenderTiming().Performed).Regions;
    public double RowTop(int row) => RulerHeight + SectionHeight + ArrangementRowPresenter.RowTop(_rows, row) - _rowScrollOffset;

    /// <summary>
    /// Every track as one row: no collapsed groups, no master lane, no audio lanes. An armed track takes the armed strip (<see cref="ArmedRowPainter.SubRowHeight"/>)
    /// directly under its main line; the row grows only by what its base band lacks for that (see <see cref="ArmedExtraOf"/>). Read from the song at each
    /// layout, so the rows below it move with it.
    /// </summary>
    private readonly struct Rows : IArrangementRowSource
    {
        public Rows(int count, double topOffset, double rowHeight, IReadOnlyList<TrackModel> tracks, TimelineView view)
        {
            Count = count;
            TopOffset = topOffset;
            _rowHeight = rowHeight;
            _tracks = tracks;
            _view = view;
        }
        private readonly double _rowHeight;
        private readonly IReadOnlyList<TrackModel> _tracks;
        private readonly TimelineView _view;
        public int Count { get; }
        public double TopOffset { get; }
        public double HeaderHeight => 0;
        public double HeightOf(int index)
        {
            if (index < 0 || index >= _tracks.Count) return _rowHeight;
            var track = _tracks[index];
            var lanes = _view.LaneBandsOf(track);
            var band = (track.IsAudio ? 0 : _rowHeight) + lanes * ClipLanes.AudioLaneHeight;
            return band + ArmedExtraOf(track.RecordArm, _rowHeight, band) + _view.LiveStackHeightOf(index);
        }
        public bool StartsGroup(int index) => false;
    }

    /// <summary>
    /// The lane bands a track lays out, including the one a live recording take needs before it lands. Recording never writes
    /// <see cref="TrackModel.Lanes"/>: only this layout and the overlay see the extra lane until the landing edit stores it.
    /// </summary>
    internal int LaidOutLaneCountOf(TrackModel track)
    {
        var laidOut = ClipLanes.LaidOutCount(track);
        // A live recording take grows its lane before it lands, and keeps it after a mid-take disarm until the global stop.
        // A file-drag preview grows it the same way, so its ghost draws inside the row (over a tab track's notation band the new lane sits
        // under it, below the old bounds) at the span it will land with; the landed clip then keeps the lane, so nothing jumps on the drop.
        // A drum groove (a bar span) grows nothing: its lane is only chosen at the Tab/MIDI prompt, so its ghost lies over the row as it is.
        var previewLane = _fileDropPreview is { Track: { } previewTrack, BarSpan: null } preview && ReferenceEquals(previewTrack, track) ? preview.Lane + 1 : 0;
        return Math.Max(Math.Max(laidOut, LiveTakes.LaneCountOf(track)), previewLane);
    }

    /// <summary>
    /// The lane bands a track's row draws: its laid-out lanes, and at least one for an audio/MIDI track (its main row is a take lane, so an empty one is a lane too,
    /// with no tab cells; a click on it opens the piano roll on lane 0). A tab track's row is its tab, with lane bands only under it when it has takes.
    /// </summary>
    internal int LaneBandsOf(TrackModel track) => Math.Max(LaidOutLaneCountOf(track), track.IsAudio ? 1 : 0);

    /// <summary>Live laps are full lane bands counted in <see cref="LaidOutLaneCountOf"/>; nothing stacks below the lanes (always 0).</summary>
    internal double LiveStackHeightOf(int row) =>
        0;

    /// <summary>
    /// The height an armed track adds under its base band so its strip (<see cref="ArmedRowPainter.SubRowHeight"/>) sits directly under the main line
    /// (one row height or the band, whichever is smaller) without overlapping it: the whole strip for a track with no lanes, the shortfall for a track whose
    /// lane bands are too short, 0 for an unarmed track or a band that already holds main line and strip.
    /// </summary>
    internal static double ArmedExtraOf(bool armed, double rowHeight, double baseBand) =>
        armed ? Math.Max(0, Math.Min(rowHeight, baseBand) + ArmedRowPainter.SubRowHeight - baseBand) : 0;

    /// <summary>The height a track adds under its base row band (the armed strip, then the live stack); 0 for an index outside the tracks.</summary>
    private double ExtraHeightOf(int index)
    {
        if (index < 0 || index >= _song.Tracks.Count) return 0;
        return ArmedExtraOf(_song.Tracks[index].RecordArm, RowHeight, BaseBandHeightOf(index)) + LiveStackHeightOf(index);
    }

    /// <summary>Whether the track at <paramref name="row"/> is armed, so its row draws the armed strip (directly under its main line, see <see cref="ArmedStripTopOf"/>).</summary>
    public bool IsArmed(int row) => row >= 0 && row < _song.Tracks.Count && _song.Tracks[row].RecordArm;

    /// <summary>The base band of a track's row: its notation band (see <see cref="ClipLanes.NotationBandHeight"/>) plus its lane bands; an armed track's strip sits directly under the main line (see <see cref="ArmedStripTopOf"/>).</summary>
    public double BaseBandHeightOf(int row)
    {
        if (row < 0 || row >= _song.Tracks.Count) return RowHeight;
        var track = _song.Tracks[row];
        var lanes = LaneBandsOf(track);
        return (track.IsAudio ? 0 : RowHeight) + lanes * ClipLanes.AudioLaneHeight;
    }

    /// <summary>
    /// The height the track list's main line (icons, name, FX, M, S, sliders) is centred in: one normal row height at the row's top, however tall the
    /// lane bands below it are, so a track with a take keeps the layout of an empty one (never centred in the whole taller row).
    /// </summary>
    public double HeaderLineHeightOf(int row) => Math.Min(RowHeight, BaseBandHeightOf(row));

    /// <summary>The top of the armed strip in layout coordinates: directly under the main line, the same offset from the row's top in every track state.</summary>
    public double ArmedStripTopOf(int row) => RowTop(row) + HeaderLineHeightOf(row);

    /// <summary>Whether the track at <paramref name="row"/> is one of the header-selected rows (the selection model's Rows).</summary>
    internal bool IsRowPicked(int row) => row >= 0 && row < _song.Tracks.Count && FocusModel.Rows.Contains(_song.Tracks[row].Id);

    /// <summary>The top of a track's lane bands in layout coordinates: below its notation band (none for an audio track with lanes).</summary>
    public double LaneBandTopOf(int row) => RowTop(row) + NotationHeightOf(row);

    /// <summary>The top of one lane band: the lane bands' top plus the lane index.</summary>
    public double LaneBandTopOf(int row, int lane) =>
        LaneBandTopOf(row) + (row >= 0 && row < _song.Tracks.Count ? Math.Max(0, lane) * ClipLanes.AudioLaneHeight : lane * ClipLanes.AudioLaneHeight);

    /// <summary>The whole height of a track's row: the base band, plus what the armed strip needs below it (see <see cref="ArmedExtraOf"/>).</summary>
    public double RowHeightOf(int row) => BaseBandHeightOf(row) + ExtraHeightOf(row);

    /// <summary>The notation band of the track at <paramref name="row"/>; <see cref="RowHeight"/> outside the tracks.</summary>
    internal double NotationHeightOf(int row)
    {
        if (row < 0 || row >= _song.Tracks.Count) return RowHeight;
        var track = _song.Tracks[row];
        return track.IsAudio ? 0 : RowHeight;
    }
}
