using System;
using Avalonia;
using TabForge.Platform;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Avalonia.Transport;
using TabForge.Models;
using TabForge.Presenters;
using TabForge.Score;
using TabForge.Menus;
using TabForge.Services.Settings;
using TabForge.Services.Instruments;
using TabForge.Services.Tracks;
using TabForge.Avalonia.Metrics;

namespace TabForge.Avalonia.Platform;

/// <summary>
/// The instrument pane: the panel (fretboard, keyboard or drum key map) of the track with the score cursor's notes lit,
/// the Scales button under the colour legend, and a small close (X) button at the top-right corner. No title tab and no kind buttons: the kind
/// follows the track.
/// Owns: the pane's layout (the panel and the two overlay buttons), the cursor-to-panel wiring and the kind a track shows. Does not own: the panel's
/// drawing and hit tests (<see cref="InstrumentPanelView"/>), the cursor (<see cref="ScorePreviewView"/>), the notes lit for a cell
/// (<see cref="InstrumentLitNotes"/>), or what closing does (the window passes its close action in).
/// Tests: TabForge.Avalonia.Tests.InstrumentPanelViewTests, MainWindowMenuTests.
/// </summary>
public sealed class InstrumentPanelStrip : Grid
{
    /// <summary>The string count of a track with no tuning list: a six-string guitar.</summary>
    private const int StandardStrings = 6;
    /// <summary>The Scales button's top when the panel has no legend to sit under: a few DIPs below the pane's top edge.</summary>
    private const double CornerScalesTop = 4;

    private readonly ScorePreviewView _score;
    private readonly Button _scales = ScalesButton();
    private readonly Button _customize = CustomizeButton();
    private readonly LargeSwitch _motionKnob = new() { IsHitTestVisible = false, Focusable = false };
    private readonly Button _motionSwitch;

    /// <summary>What the Customize button does: the window host opens the Fretboard settings window. Null leaves the button doing nothing.</summary>
    internal Action? CustomizeRequested { get; set; }

    /// <summary>The Scales button, the anchor of the scale popup; invisible when the pane has no scale (a drum track).</summary>
    internal Control ScalesAnchor => _scales;
    private readonly Canvas _scalesLayer = new();
    private readonly FretboardLegendToggle _legendToggle;
    private readonly FretboardLegendRows _legendRows;

    /// <summary>The legend's now, next and upcoming row targets (tests read them).</summary>
    internal FretboardLegendRows LegendRows => _legendRows;

    /// <summary>The settings the legend's colour rows read and write, and the save that tells every observer; null keeps the rows off.</summary>
    internal (Func<AppSettings?> Settings, Action Save)? NoteColourStore
    {
        get => _legendRows.Store;
        set
        {
            _legendRows.Store = value;
            Panel.ShowsMotionSwitch = value is not null;   // only a strip that can save the setting lists the animation switch in its legend
            Panel.InvalidateVisual();
            _legendRows.Place();
        }
    }
    private readonly Func<AvaloniaPlaybackSession?> _activePlayback;
    private readonly FretboardContextMenu? _contextMenu;
    private AvaloniaPlaybackSession? _playback;
    private TrackModel? _track;
    // The song whose edits this pane follows (swapped when another song is shown).
    private readonly TabForge.Documents.DocumentWatch _timelineWatch = new();

    // What ShowPlaybackNotes last showed: a bar-change frame raises PlayheadBarChanged and then PlayheadFrame with the same clock, so the second
    // call would repeat the whole fill for an identical result. Remembering the inputs skips only that exact repeat; Refresh (a cursor/track change),
    // RebindPlayback and detach clear the key so an edit at the same playhead time still repaints. A paused seek moves only the bar and cell
    // (the transport keeps the old song time while paused), so the key holds them too and the paused time is read from the timeline.
    private bool _notesShown;
    private int _notesTrack = -1;
    private double _notesMs = double.NaN;
    private int _notesBar = -1;
    private int _notesCell;
    private bool _notesMoving;

    /// <param name="close">What the X button does (the window hides the pane); null leaves the button doing nothing.</param>
    /// <param name="activePlayback">The playback session of the shown tab; the strip follows it while attached and after <see cref="RebindPlayback"/>. Null: no playback.</param>
    /// <param name="findScale">What the Scales button does (the window opens the scale finder); null leaves the button doing nothing.</param>
    public InstrumentPanelStrip(ScorePreviewView score, Action? close = null, Func<AvaloniaPlaybackSession?>? activePlayback = null, FretboardContextMenu? contextMenu = null, Action? findScale = null)
    {
        _score = score;
        _activePlayback = activePlayback ?? (() => null);
        Panel = new InstrumentPanelView { VerticalAlignment = VerticalAlignment.Top };
        _scales.Click += (_, _) => findScale?.Invoke();
        _contextMenu = contextMenu;
        contextMenu?.Attach(Panel, () => Panel.Kind, () => _scales.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
        _scalesLayer.Children.Add(_scales);
        _scalesLayer.Children.Add(_customize);
        _legendRows = new FretboardLegendRows(Panel, _scalesLayer);
        _legendToggle = new FretboardLegendToggle(() => NoteColourStore);
        _scalesLayer.Children.Add(_legendToggle);
        _customize.Click += (_, _) => CustomizeRequested?.Invoke();
        _motionSwitch = MotionSwitch(_motionKnob);
        _motionSwitch.Click += (_, _) => FlipTechniqueMotion();
        _scalesLayer.Children.Add(_motionSwitch);
        Children.Add(Panel);
        Children.Add(_scalesLayer);
        Children.Add(CloseButton(close));
        score.CursorChanged += Refresh;
        score.ZoomChanged += ApplyScoreTextScale;
        Panel.NotePicked += OnNotePicked;
        Panel.PlacementCommitted += place => _contextMenu?.SetFretboardPosition(place);
        Panel.CapoCommitRequested += CommitCapoDrag;
        Panel.PartialCapoCommitRequested += CommitPartialCapoDrag;
        ApplyScoreTextScale();
        Refresh();
    }

    /// <summary>The pane's text scale follows the score's spacing only (never its zoom: the fretboard size is independent of score zoom).</summary>
    private void ApplyScoreTextScale() => Panel.ContentScale = ScoreInstrumentScale.ContentScaleFor(_score.Probe.Appearance.ScoreSpacing);

    private bool CommitCapoDrag(int fret)
    {
        var track = _track;
        if (track is null || track.IsDrumTrack) return false;
        fret = FretboardCapoRules.Clamp(fret);
        if (track.Capo == fret) return false;
        // One undo step through the score's own edit path: the release writes, the drag itself only previewed.
        // The capo moves the sounding pitch (TrackSetup.SetCapo); the written frets stay. The strip refreshes
        // through CursorChanged, which re-reads the track's capo for the drawing.
        return _score.Edit(editor => editor.RunEdit(() =>
        {
            if (track.Capo == fret) return false;
            TrackSetup.SetCapo(track, fret);
            return true;
        }));
    }

    /// <summary>One undo step per partial-capo drag: the release moves that partial's fret and repitches only its strings.</summary>
    private bool CommitPartialCapoDrag(int index, int fret)
    {
        var track = _track;
        if (track is null || track.IsDrumTrack || index < 0) return false;
        fret = FretboardCapoRules.Clamp(fret);
        return _score.Edit(editor => editor.RunEdit(() =>
        {
            if (track.PartialCapos is not { } current || index >= current.Count) return false;
            if (current[index].Fret == fret) return false;
            var next = PartialCapoRules.Copy(current);
            next![index].Fret = fret;
            TrackSetup.SetPartialCapos(track, next);
            return true;
        }));
    }

    /// <summary>A fretboard click writes or removes that note at the cursor's cell; a drum-pad click writes its sound on the drum track's line; a
    /// key click auditions the note on the track's instrument without editing the score. Through the score's own edit/preview path, as a typed note is.</summary>
    private void OnNotePicked(InstrumentNotePick pick)
    {
        bool written;
        if (pick.StringIndex is { } stringIndex && pick.Fret is { } fret)
            written = _score.Edit(editor => FretboardNoteEntry.Toggle(editor, stringIndex, fret));
        else if (_track is { } drumTrack && KindOf(drumTrack) == InstrumentPanelKind.Drums)
            written = _score.Edit(editor => FretboardNoteEntry.ToggleDrumSound(editor, drumTrack, pick.Midi));
        else
            written = _score.Edit(editor => FretboardNoteEntry.ToggleKeyboardNote(editor, pick.Midi));
        if (written)
        {
            if (_playback is not { IsPlaying: true, IsPaused: false }) { ClearPlaybackNotesKey(); Panel.ShowPlayback(null, 0); }
            _score.Focus();
        }
    }

    /// <summary>Follows the playback session of the shown tab (called when the tab changes).</summary>
    public void RebindPlayback()
    {
        UnsubscribePlayback();
        _playback = _activePlayback();
        if (_playback is not null)
        {
            _playback.PlayheadFrame += ShowPlaybackNotes;
            _playback.PlayheadBarChanged += ShowPlaybackNotes;
            _playback.StateChanged += ShowPlaybackNotes;
        }
        ClearPlaybackNotesKey();
        ShowPlaybackNotes();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RebindPlayback();
        FollowSongTimeline(_score.ShownSong);
        if (_contextMenu is not null) _contextMenu.TrackViewChanged += Refresh;
    }

    // A detached strip follows no session. It must not ask the window for its shown song: a window whose last song just moved away has none.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        FollowSongTimeline(null);
        if (_contextMenu is not null) _contextMenu.TrackViewChanged -= Refresh;
        UnsubscribePlayback();
        _playback = null;
        ClearPlaybackNotesKey();
        ShowPlaybackNotes();
    }

    private void UnsubscribePlayback()
    {
        if (_playback is null) return;
        _playback.PlayheadFrame -= ShowPlaybackNotes;
        _playback.PlayheadBarChanged -= ShowPlaybackNotes;
        _playback.StateChanged -= ShowPlaybackNotes;
    }

    /// <summary>The playing notes of the shown track at the playhead, or none when nothing is shown. While playing or paused they follow
    /// the transport; while stopped they preview at the seek position (or the song start), so the look-ahead setting auditions without playing.</summary>
    private void ShowPlaybackNotes()
    {
        if (!Panel.Look.FollowFretboard)
        {
            ClearPlaybackNotesKey();
            Panel.ShowPlayback(null, 0);
            return;
        }
        var project = _score.Editor.Project;
        var index = _track is null || project is null ? -1 : project.Tracks.IndexOf(_track);
        if (_playback is not { } session || !session.IsPlaying || index < 0 || session.Transport.Timeline is not { } timeline)
        {
            ClearPlaybackNotesKey();
            Panel.ShowPlayback(null, 0);
            return;
        }
        var transport = session.Transport;
        var bar = transport.PlayheadBar;
        var cell = transport.PlayheadCell;
        if (!session.IsPlaying && transport.SeekPosition is { } seek)
        {
            bar = seek.Bar;
            cell = seek.Cell;
        }
        var nowMs = transport.PlayheadMs;
        if ((!session.IsPlaying || session.IsPaused) && bar >= 0 && bar < timeline.Bars.Count)
        {
            var scoreBar = timeline.Bars[bar];
            var slots = Math.Max(1, scoreBar.Slots);
            nowMs = scoreBar.MsAtFraction(Math.Clamp((double)cell / slots, 0, 1));
        }
        var moving = session.IsPlaying && !session.IsPaused && !transport.StartPending && !session.InCountIn;
        if (_notesShown && _notesTrack == index && _notesMs == nowMs && _notesBar == bar && _notesCell == cell && _notesMoving == moving) return;
        _notesShown = true;
        _notesTrack = index;
        _notesMs = nowMs;
        _notesBar = bar;
        _notesCell = cell;
        _notesMoving = moving;
        Panel.ShowPlayback(timeline.NotesFor(index), nowMs, moving);
    }

    /// <summary>Forgets the last shown playhead state, so the next ShowPlaybackNotes fills even at the same clock (edits, a rebound session, detach).</summary>
    private void ClearPlaybackNotesKey()
    {
        _notesShown = false;
        _notesTrack = -1;
        _notesMs = double.NaN;
        _notesBar = -1;
        _notesCell = 0;
    }

    public InstrumentPanelView Panel { get; }

    /// <summary>The kind a track shows under "Match the instrument": the one Core rule (<see cref="InstrumentViewRules"/>).</summary>
    internal static InstrumentPanelKind KindOf(TrackModel track) => InstrumentViewRules.For(track) switch
    {
        InstrumentViewKind.DrumMap => InstrumentPanelKind.Drums,
        InstrumentViewKind.Keyboard => InstrumentPanelKind.Keyboard,
        _ => InstrumentPanelKind.Fretboard,
    };

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        PlaceScalesButton();
        PlaceCustomizeButton();
        PlaceLegendToggle();
        _legendRows.Place();
        ShowMotionSwitch();
        return size;
    }

    /// <summary>Whether the dock locks the instrument row to its content height when the window starts: only the "Lock fretboard size"
    /// setting does, as in the dock. Unlocked (the default), the splitter resizes the row and the drawing scales with it.</summary>
    public static bool LocksRowHeight(AppearanceSettings? appearance) => appearance?.LockInstrumentSize ?? false;

    /// <summary>The pane's height limits by kind. A fretboard stops growing where its board stops growing (the gap cap, or the width's own limit when
    /// lower) and never shrinks below the smallest gap. A keyboard stops at its natural key height for the pane's width, plus the keys' insets, and
    /// never shrinks below the shortest keys. A drum map has no limit. The caps follow the pane's width, so a width change re-applies them.</summary>
    private void ApplyPaneHeightLimits(TrackModel? track)
    {
        var strings = track is { StringTunings.Count: > 0 } ? track.StringTunings.Count : StandardStrings;
        var padding = FretboardGeometryRules.TopPad + FretboardGeometryRules.BottomPad;
        (MinHeight, MaxHeight) = Panel.Kind switch
        {
            InstrumentPanelKind.Fretboard => (FretboardSizeRules.MinPaneHeight(strings, padding), FretboardMaxHeight(strings, padding)),
            InstrumentPanelKind.Keyboard => (KeyboardPaneSizeRules.MinPaneHeight, KeyboardMaxHeight()),
            _ => (0.0, double.PositiveInfinity),
        };
        // A fretboard or keyboard panel fills the pane so its drawing scales with the pane's height; a drum map keeps its own height.
        Panel.VerticalAlignment = Panel.Kind == InstrumentPanelKind.Drums ? VerticalAlignment.Top : VerticalAlignment.Stretch;
    }

    /// <summary>The keyboard's pane height cap at this width. Before the strip has a width (not yet arranged) the tallest keys apply.</summary>
    private double KeyboardMaxHeight() =>
        KeyboardPaneSizeRules.MaxPaneHeight(Bounds.Width > 0 ? Math.Max(0, Bounds.Width - Panel.KeysSideReserve) : double.PositiveInfinity, Panel.WhiteKeyCount);

    /// <summary>The fretboard's pane height cap: the gap cap's height, or the height this width alone allows when that is lower. Before the
    /// strip has a width (not yet arranged) only the gap cap applies.</summary>
    private double FretboardMaxHeight(int strings, double padding)
    {
        var gapCapHeight = FretboardSizeRules.GapCapPaneHeight(strings, padding, Bounds.Width, Panel.ActiveLimits);
        return Bounds.Width > 0 ? Math.Min(gapCapHeight, Panel.WidthLimitedPaneHeight(Bounds.Width)) : gapCapHeight;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) ApplyPaneHeightLimits(_track);
    }

    /// <summary>Re-reads the selected track and the cursor into the panel; FretboardSettingsBinding calls it when the look changes. The selected track is
    /// the one the score shows and a fretboard click writes to (<see cref="ScorePreviewEditor.Track"/>), so hover, lit notes and clicks agree.
    /// An audio track, or no track, shows the placeholder.</summary>
    internal void Refresh()
    {
        FollowSongTimeline(_score.ShownSong);
        if (_score.Editor.Project is not { Tracks.Count: > 0 }) return;
        var selected = _score.Editor.Track;
        _track = selected is { IsAudio: false } ? selected : null;
        Panel.AudioTrack = selected is { IsAudio: true };
        var cursor = _score.Editor.Cursor;
        var view = _contextMenu is { } menu ? menu.ViewFor(_track, Panel.Look.InstrumentView) : Panel.Look.InstrumentView;
        Panel.Kind = _track is null ? InstrumentPanelKind.Fretboard : FretboardSettingsBinding.KindFor(_track, view);
        Panel.Show(_track, _track is not null && cursor is { } c ? InstrumentLitNotes.At(_track, c.Measure, c.Cell) : System.Array.Empty<InstrumentLitNotes.Lit>());
        ApplyPaneHeightLimits(_track);
        ClearPlaybackNotesKey();
        if (_playback is { IsPlaying: true, IsPaused: false }) ShowPlaybackNotes();
        else Panel.ShowPlayback(null, 0);
        // Drum tracks have no scale: the Scales button stays hidden on the drum map.
        _scales.IsVisible = _track is not null && Panel.Kind != InstrumentPanelKind.Drums && !Panel.LegendMinimised;
        PlaceScalesButton();
        PlaceCustomizeButton();
        PlaceLegendToggle();
        _legendRows.Place();
        ShowMotionSwitch();
    }

    /// <summary>The technique animation switch row at the bottom of the fretboard's legend: shown with a track, its switch on while the strings move with bends, vibrato and the bar.</summary>
    private void ShowMotionSwitch()
    {
        var bounds = Panel.MotionSwitchBounds();
        _motionSwitch.IsVisible = bounds is not null && _track is not null;
        var on = Panel.Look.TechniqueMotion;
        _motionKnob.IsChecked = on;
        ToolTip.SetTip(_motionSwitch, on ? "Animate bends, vibrato and the tremolo bar: on (click to keep the strings still)" : "Animate bends, vibrato and the tremolo bar: off (click to turn on)");
        if (bounds is not { } b) return;
        var row = b.Rect;
        _motionSwitch.Width = row.Width;
        _motionSwitch.Height = row.Height;
        _motionSwitch.CornerRadius = new CornerRadius(InstrumentPanelView.LegendTileRadius * b.Unit);
        _motionSwitch.FontSize = FretboardChromeMetrics.PillFontSize * b.Unit;
        _motionSwitch.WithPadding(FretboardChromeMetrics.SwitchRowPadX * b.Unit, 0);
        var content = (DockPanel)_motionSwitch.Content!;
        var icon = (Viewbox)content.Children[0];
        icon.Width = FretboardChromeMetrics.MotionIconWidth * b.Unit;
        icon.Height = icon.Width / FretboardChromeMetrics.MotionIconAspect;   // the bending string is wider than it is tall
        icon.WithMargin(0, 0, FretboardChromeMetrics.PillIconGap * b.Unit, 0);
        ((TextBlock)content.Children[2]).FontSize = FretboardChromeMetrics.PillFontSize * b.Unit;
        var knob = (Viewbox)content.Children[1];
        knob.Height = Math.Min(row.Height * FretboardChromeMetrics.SwitchShare, FretboardChromeMetrics.SwitchMaxHeight * b.Unit);
        knob.Width = knob.Height * LargeSwitch.TrackWidth / LargeSwitch.TrackHeight;
        Canvas.SetLeft(_motionSwitch, row.X);
        Canvas.SetTop(_motionSwitch, row.Y);
    }

    /// <summary>Turns the technique animation off or on for every fretboard and saves; the settings change comes back through Refresh.</summary>
    private void FlipTechniqueMotion()
    {
        if (NoteColourStore is not { } store || store.Settings() is not { } settings) return;
        settings.Editing.FretboardTechniqueMotion = !settings.Editing.FretboardTechniqueMotion;
        store.Save();
    }

    // A window's OK edits through DocumentEdits.Run, which marks the song's timeline but does not raise the
    // score's CursorChanged; following the mark lets the pane refresh after that committed write, through the
    // same CursorChanged notification every other view already uses. Display-only: the handler edits nothing.
    private void FollowSongTimeline(TabForge.Documents.SongDocument? song)
    {
        _timelineWatch.Marked ??= _ => _score.RaiseCursorChanged();
        _timelineWatch.Bind(song);
    }

    /// <summary>A tile under the fretboard's colour tiles when the panel has a legend; otherwise Scales sits at the top-right, left of the close X (a keyboard or drum panel).</summary>
    private void PlaceScalesButton()
    {
        _scales.IsVisible = _track is not null && Panel.Kind != InstrumentPanelKind.Drums && !Panel.LegendMinimised;
        if (Panel.LegendMinimised) return;   // the legend is folded into its round button
        if (Panel.ActionTileBounds() is { } tiles)
        {
            Canvas.SetRight(_scales, double.NaN);
            Place(_scales, tiles.Scales, tiles.Unit, Panel.LegendActionsFlat);
            return;
        }
        FitButton(_scales, null, 1);
        Canvas.SetLeft(_scales, double.NaN);
        Canvas.SetRight(_scales, InstrumentPanelView.CloseButtonReserve);
        Canvas.SetTop(_scales, CornerScalesTop);
    }

    /// <summary>Beside Scales in the legend (fretboard and keyboard); hidden on the drum map, which has no legend.</summary>
    private void PlaceCustomizeButton()
    {
        var tiles = Panel.ActionTileBounds();
        _customize.IsVisible = tiles is not null && _track is not null && !Panel.LegendMinimised;
        if (tiles is { } both) Place(_customize, both.Customize, both.Unit, Panel.LegendActionsFlat);
    }

    // The legend's minimise / restore button: beside the title while open, a round button while minimised; hidden on the drum map.
    private void PlaceLegendToggle()
    {
        var bounds = Panel.LegendToggleBounds();
        _legendToggle.IsVisible = bounds is not null && _track is not null && NoteColourStore is not null;
        if (bounds is not { } b) return;
        var reach = _legendToggle.Fit(b.Rect, b.Minimised, b.Unit);   // the clickable area reaches this far beyond the chip
        Canvas.SetLeft(_legendToggle, b.Rect.X - reach);
        Canvas.SetTop(_legendToggle, b.Rect.Y - reach);
    }

    private static void Place(Button button, UiRect tile, double unit, bool flat)
    {
        FitButton(button, tile, unit, flat);
        Canvas.SetLeft(button, tile.X);
        Canvas.SetTop(button, tile.Y);
    }

    // A legend tile (icon over label, the colour tiles' height and corners, its icon and text at the legend's unit), a flat legend tile (icon beside label, while the
    // legend lists the animation switch) or the corner pill (icon beside label).
    private static void FitButton(Button button, UiRect? tile, double unit, bool flat = false)
    {
        var content = (StackPanel)button.Content!;
        var icon = (Viewbox)content.Children[0];
        var beside = tile is null || flat;
        content.Orientation = beside ? Orientation.Horizontal : Orientation.Vertical;
        content.HorizontalAlignment = HorizontalAlignment.Center;
        content.VerticalAlignment = VerticalAlignment.Center;
        var size = tile is null ? FretboardChromeMetrics.PillIcon : (flat ? FretboardChromeMetrics.FlatTileIcon : FretboardChromeMetrics.TileIcon) * unit;
        icon.Width = icon.Height = size;
        if (tile is null) icon.WithMargin(0, 0, FretboardChromeMetrics.PillIconGap, 0);
        else if (flat) icon.WithMargin(0, 0, FretboardChromeMetrics.PillIconGap * unit, 0);
        else icon.WithMargin(0, 0, 0, FretboardChromeMetrics.TileIconGap * unit);
        button.FontSize = ((TextBlock)content.Children[1]).FontSize = FretboardChromeMetrics.PillFontSize * (tile is null ? 1 : unit);
        button.Width = tile?.Width ?? FretboardChromeMetrics.PillWidth;
        button.Height = tile?.Height ?? FretboardChromeMetrics.PillHeight;
        button.CornerRadius = new CornerRadius(tile is { } t
            ? (flat ? InstrumentPanelView.LegendTileRadius * unit : t.Height * InstrumentPanelView.LegendTileRadius / InstrumentPanelView.LegendTileHeight)
            : FretboardChromeMetrics.PillRadius);
    }

    private static Button CustomizeButton()
    {
        var button = LegendButton("FretboardCustomizeButton", "Modify", FretboardChromeMetrics.PillIconPath);
        HotkeyTip.Set(button, CommandIds.View.InstrumentPanel, "Customize the fretboard's wood, inlays, capo, strings and vibration");
        return button;
    }

    private static Button ScalesButton() => LegendButton("ScalesButton", "Scales", global::TabForge.Platform.Theme.IconGeometry.ScaleSteps);

    // Both legend actions use identical typography and geometry, independent of inherited button styles.
    private static Button LegendButton(string name, string text, string iconPath)
    {
        var steps = new Path
        {
            Data = Geometry.Parse(iconPath), StrokeThickness = FretboardChromeMetrics.PillStroke, StrokeJoin = PenLineJoin.Round,
        };
        steps[!Shape.StrokeProperty] = new DynamicResourceExtension("IconActiveBrush");
        var icon = new Viewbox
        {
            Width = FretboardChromeMetrics.PillIcon, Height = FretboardChromeMetrics.PillIcon, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
            Child = steps,
        }.WithMargin(0, 0, FretboardChromeMetrics.PillIconGap, 0);
        var label = new TextBlock { Text = text, FontSize = FretboardChromeMetrics.PillFontSize, FontWeight = FontWeight.Normal, FontStyle = FontStyle.Normal, VerticalAlignment = VerticalAlignment.Center };
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextBrush");
        var button = new Button
        {
            Name = name, Width = FretboardChromeMetrics.PillWidth, Height = FretboardChromeMetrics.PillHeight,
            FontSize = FretboardChromeMetrics.PillFontSize, FontWeight = FontWeight.Normal,
            BorderThickness = FretboardChromeMetrics.PillBorder,
            CornerRadius = new CornerRadius(FretboardChromeMetrics.PillRadius), Focusable = false,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } },
        }.WithPadding(FretboardChromeMetrics.PillPadX, 0);
        button[!BackgroundProperty] = new DynamicResourceExtension("Panel2Brush");
        button[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderSoftBrush");
        // The hover shade replaces the panel fill under the pointer; leaving restores the theme's Panel2 fill.
        TabForge.Avalonia.Platform.HoverShade.Attach(button, hovered =>
        {
            if (hovered) button.Background = TabForge.Avalonia.Platform.HoverShade.Brush(button);
            else button[!BackgroundProperty] = new DynamicResourceExtension("Panel2Brush");
        });
        return button;
    }

    /// <summary>
    /// The legend's last row: a plucked string bending (the technique animation's icon), "Animate techniques", and an on/off switch at the right that shows the setting.
    /// The whole row is the button; the switch only shows the state. Sized and placed by <see cref="ShowMotionSwitch"/>.
    /// </summary>
    private static Button MotionSwitch(LargeSwitch knob)
    {
        var glyph = new Path { Data = Geometry.Parse(FretboardChromeMetrics.MotionIconPath), StrokeThickness = FretboardChromeMetrics.PillStroke,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
        glyph[!Shape.StrokeProperty] = new DynamicResourceExtension("IconActiveBrush");
        var icon = new Viewbox { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Child = glyph };
        var track = new Viewbox { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Child = knob };
        var label = new TextBlock { Text = "Animate techniques", FontWeight = FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextBrush");
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(track, Dock.Right);
        var button = new Button
        {
            Name = "FretboardTechniqueMotionSwitch", IsVisible = false, Focusable = false, BorderThickness = FretboardChromeMetrics.PillBorder,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new DockPanel { LastChildFill = true, Children = { icon, track, label } },
        };
        global::Avalonia.Automation.AutomationProperties.SetName(button, "Animate bends, vibrato and the tremolo bar");
        button[!BackgroundProperty] = new DynamicResourceExtension("Panel2Brush");
        button[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderSoftBrush");
        TabForge.Avalonia.Platform.HoverShade.Attach(button, hovered =>
        {
            if (hovered) button.Background = TabForge.Avalonia.Platform.HoverShade.Brush(button);
            else button[!BackgroundProperty] = new DynamicResourceExtension("Panel2Brush");
        });
        return button;
    }

    private static Button CloseButton(Action? close)
    {
        var glyph = new Path { Data = Geometry.Parse("M0,0 L9,9 M9,0 L0,9"), Width = 9, Height = 9, StrokeThickness = 1.4, StrokeLineCap = PenLineCap.Round };
        glyph[!Shape.StrokeProperty] = new DynamicResourceExtension("IconDefaultBrush");
        var button = new Button
        {
            Name = "InstrumentHideButton", Content = glyph, Width = 20, Height = 20, MinWidth = 20, MinHeight = 20,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Background = AvaloniaPalette.TransparentBrush, BorderThickness = FretboardChromeMetrics.NoBorder, Focusable = false,
        }.WithPadding(0, 0).WithMargin(0, FretboardChromeMetrics.CloseMarginTop, FretboardChromeMetrics.CloseMarginRight, 0);
        HotkeyTip.Set(button, CommandIds.View.InstrumentPanel, "Hide fretboard / keyboard");
        button.Click += (_, _) => close?.Invoke();
        return button;
    }
}
