using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Platform.Theme;
using TabForge.Playback;
using TabForge.Presenters;
using TabForge.Score;
using TabForge.Services.Instruments;

namespace TabForge.Avalonia.Platform;

public enum InstrumentPanelKind { Fretboard, Keyboard, Drums }

/// <summary>The note under a click: its MIDI note, and for the fretboard its string and fret. Nothing sounds in the preview.</summary>
public readonly record struct InstrumentNotePick(int Midi, int? StringIndex, int? Fret);

/// <summary>
/// The instrument panel (fretboard, keyboard or drum key map) with the score cursor's notes lit; a click raises <see cref="NotePicked"/>.
/// Geometry and hit tests come from the Core rules (<see cref="FretboardGeometryRules"/>, <see cref="KeyboardGeometryRules"/>,
/// <see cref="PercussionKeyMapRules"/>); colours are the Instrument palette keys the panel reads.
/// Owns: the Avalonia drawing of the three layouts (the fretboard with its string and fret numbers and the colour legend), the click mapping,
/// the score-cursor lit notes and the playing notes (now, next, upcoming, recent) from <see cref="InstrumentPlaybackLists"/>. The playing
/// notes replace the cursor's while playback shows them, and the panel repaints only when the lists change (note boundaries).
/// Does not own: the rules, the artwork of the panel (shaded markers, strum arrows, scale highlights), the
/// Scales button (<see cref="InstrumentPanelStrip"/>), the instrument icons, the playback clock or audio.
/// Over 300 lines: the fretboard layout and its marker drawing are here. The playing notes (InstrumentPanelView.Playback.cs), the labels
/// (InstrumentPanelView.Labels.cs), the keyboard and drum layouts (InstrumentPanelView.Layouts.cs) and the fretboard drawing with its markers
/// and legend (InstrumentPanelView.Fretboard.cs) are partial files of this class.
/// Tests: TabForge.Avalonia.Tests.InstrumentPanelViewTests, TabForge.Avalonia.Tests.InstrumentPlaybackListsTests.
/// </summary>
public sealed partial class InstrumentPanelView : Control
{
    public const double PanelHeight = 150;
    /// <summary>The width at the pane's right edge kept clear for the close X: its 20 DIP button, 2 DIPs in from the edge, and a margin.</summary>
    public const double CloseButtonReserve = 30;

    /// <summary>The board's caps in this panel: the board keeps the real proportions of its frets and strings (scaled to the pane, centred, clear of
    /// the legend), so there is no width or aspect cap; the string gap cap of 44 only sets how far the pane's height grows.
    /// Only this panel uses them.</summary>
    internal static readonly FretboardBoardLimits BoardLimits = new(double.PositiveInfinity, 44, double.PositiveInfinity, ClearsLegend: true, RealProportions: true);
    /// <summary>Width kept clear to the right of the board while the legend is folded into its round restore button (gap + button + margin).</summary>
    private const double MinimisedLegendReserve = (LegendGap - LegendCardPad) + LegendRestoreSize + 8;
    internal static readonly FretboardBoardLimits MinimisedBoardLimits = new(double.PositiveInfinity, 44, double.PositiveInfinity, ClearsLegend: true, RealProportions: true, LegendReserve: MinimisedLegendReserve);
    internal FretboardBoardLimits ActiveLimits => LegendMinimised ? MinimisedBoardLimits : BoardLimits;
    internal const string Font = ChromeMetrics.UiFontFamily;
    /// <summary>The placeholder texts and size: no track selected, and an audio track selected.</summary>
    private const string NoTrackPlaceholderText = "Select a track to see the instrument";
    private const string AudioTrackPlaceholderText = "Audio/MIDI track — no instrument view";
    private const double NoTrackFontSize = ChromeMetrics.TextDialog;
    private const double NoTrackLift = 8;
    // The legend column beside the board: now and recent always, plus next and upcoming while previewing (sizes).
    private const double LegendGap = 28;
    private const double LegendTopMinimum = 10;
    private const double LegendRowHeight = 18;
    /// <summary>The legend card: its title row, the room round its contents and its width.</summary>
    private const double LegendTitleHeight = 28, LegendCardPad = 12, LegendCardWidth = 180;
    /// <summary>The legend with the technique animation switch: the room over its title, the title row, the flat Scales and Modify tiles and the switch row (board units),
    /// chosen so the card keeps its height: 6 + 22 + 26 + 6 + 24 equals 12 + 28 + 44.</summary>
    private const double LegendCompactTopPad = 6, LegendCompactTitleHeight = 22;
    internal const double LegendFlatTileHeight = 26, LegendSwitchHeight = 24;
    /// <summary>The now, next and upcoming tiles share one row inside the card: each tile's height, the gap between tiles and its corner radius (board units).</summary>
    internal const double LegendTileHeight = 44, LegendTileRadius = 8;
    private const double LegendTileGap = 6;
    private const double LegendScalesGap = LegendTileGap;
    /// <summary>Text on a lit fret marker (black on the lit green), whatever the theme.</summary>
    private static readonly int[] StandardTuning = { 64, 59, 55, 50, 45, 40 };

    /// <summary>Fade of a note the instrument shows after it stops: quick release (ms), then the trace over the hold.</summary>
    private const double ReleaseFadeMs = 320;
    private const double QuickReleaseWeight = 0.55;
    private const double TraceWeight = 0.16;
    private const double RecentFloor = 0.06;
    private const double RecentCeiling = 0.7;
    /// <summary>The first upcoming movement (depth 1) shows its colour's full opacity; each one after it fades by this share, never below the floor.</summary>
    private const double UpcomingStep = 0.28;
    private const double UpcomingFloor = 0.26;


    private readonly AvaloniaDrawContext _draw = new();
    private TrackModel? _track;
    private bool _audioTrack;
    private IReadOnlyList<InstrumentLitNotes.Lit> _lit = Array.Empty<InstrumentLitNotes.Lit>();
    private InstrumentPanelKind _kind;
    private InstrumentPlaybackSnapshot _playing = new();
    private InstrumentPlaybackSnapshot _scratch = new();
    private bool _playbackShown;
    /// <summary>The settings-driven look; key: none; thread: the UI thread. Set by FretboardSettingsBinding.</summary>
    private FretboardSettingsBinding.Look _look = FretboardSettingsBinding.Look.From(new TabForge.Services.Settings.AppSettings());
    private double _playbackNowMs;
    /// <summary>The string and fret under the pointer on the fretboard, or null off the board. Key: the pointer position; thread: the UI thread.</summary>
    private (int String, int Fret)? _hover;


    /// <summary>A click on a fret, key or drum piece.</summary>
    public event Action<InstrumentNotePick>? NotePicked;

    /// <summary>The string and fret under the pointer on the fretboard (the ghost dot's cell), or null off the board.</summary>
    internal (int String, int Fret)? Hovered => _hover;

    public InstrumentPanelKind Kind
    {
        get => _kind;
        set { if (_kind == value) return; _kind = value; ReleaseKeyMasks(); ReleaseBoardBitmap(); InvalidateMeasure(); InvalidateVisual(); }
    }

    /// <summary>True while the look previews the next notes; false shows sounding (now) and recent notes only, like the drum map.</summary>
    internal bool PreviewEnabled => _look.PreviewHorizon >= 0;

    /// <summary>The colour legend's rows: now and recent always, plus next and upcoming while previewing.</summary>
    internal int LegendRowCount => 1 + (PreviewEnabled ? 2 : 0) + (_look.PreviewPrevious ? 1 : 0);

    /// <summary>The settings-driven look (frets, keys, preview, sizes). Redraws and re-lays out only when the value changes.</summary>
    public FretboardSettingsBinding.Look Look
    {
        get => _look;
        set
        {
            if (_look == value) return;
            _look = value;
            if (!value.PreviewPrevious) _playing.Recent.Clear();
            if (value.PreviewHorizon < 0 && (_playing.Next.Count > 0 || _playing.Upcoming.Count > 0 || _playing.Cues.Count > 0))
            {
                // Toggled off live (menu or Settings) while notes show: drop the look-ahead lists at once,
                // so every view repaints without them before the next frame fills (no restart, invalidate only).
                _playing.Next.Clear();
                _playing.Upcoming.Clear();
                _playing.UpcomingDepth.Clear();
                _playing.Cues.Clear();
                _movement = MovementOf(_playing);
            }
            InvalidateMeasure(); InvalidateVisual();
        }
    }

    /// <summary>True while an audio track is the selected one: the panel shows its no-instrument note instead of an instrument.</summary>
    public bool AudioTrack
    {
        get => _audioTrack;
        set { if (_audioTrack == value) return; _audioTrack = value; InvalidateVisual(); }
    }

    /// <summary>The track whose tuning, capo and fret count the fretboard uses, and the notes lit now. Null: no track is selected, and the panel shows
    /// the placeholder (see <see cref="AudioTrack"/> for the audio case).</summary>
    public void Show(TrackModel? track, IReadOnlyList<InstrumentLitNotes.Lit> lit)
    {
        _track = track;
        _lit = lit;
        InvalidateVisual();
    }

    private IReadOnlyList<int> Tuning => _track is { StringTunings.Count: > 0 } t ? t.StringTunings : StandardTuning;

    /// <summary>The layout input of the board for the current track and look: the band card sizes its pane by it too.</summary>
    internal FretboardGeometryRules.Input FretInput => new(Tuning.Count, _look.Frets, _track?.NumberOfFrets ?? 24, _look.StringSpacing, _look.LeftHanded, _lit.Count > 0 ? _lit[0].Fret : 0, _track?.Kind == TrackKind.Bass,
        _track is { IsDrumTrack: false } capoTrack ? FretboardGeometryRules.PackCapos(ShownCapo, capoTrack.PartialCapos, Tuning.Count) : 0);

    private double _contentScale = 1;

    /// <summary>The score's text scale (its zoom times its spacing; see <see cref="ScoreInstrumentScale"/>): the fitted drawing scale is multiplied by it.</summary>
    public double ContentScale
    {
        get => _contentScale;
        set
        {
            if (!double.IsFinite(value) || Math.Abs(value - _contentScale) < 0.001) return;
            _contentScale = value;
            InvalidateVisual();
        }
    }

    /// <summary>The smallest drawing scale of the fretboard in this pane: the Core minimum, lower for a Band card whose fretboard may be small.</summary>
    public double MinDrawingScale
    {
        get => _minDrawingScale;
        set
        {
            if (!double.IsFinite(value) || Math.Abs(value - _minDrawingScale) < 0.001) return;
            _minDrawingScale = value;
            InvalidateVisual();
        }
    }

    private double _minDrawingScale = FretboardScaleRules.MinScale;

    /// <summary>True: the pane paints no backdrop of its own, so what lies under it (a Band card's fill) shows through.</summary>
    public bool TransparentBackdrop
    {
        get => _transparentBackdrop;
        set
        {
            if (_transparentBackdrop == value) return;
            _transparentBackdrop = value;
            InvalidateVisual();
        }
    }

    private bool _transparentBackdrop;

    /// <summary>The fretboard's drawing scale for this pane (see <see cref="FretboardScaleRules"/>): it is drawn in a virtual space this many times smaller.</summary>
    internal double FretboardScale()
    {
        var natural = FretboardScaleRules.NaturalHeight(Tuning.Count, 1.0);
        // A locked pane keeps the drawing at its natural size, whatever the pane's height.
        var fit = FretboardScaleRules.Scale(Bounds.Width, _look.LockInstrumentSize ? natural : Bounds.Height, natural, _minDrawingScale);
        return ScoreInstrumentScale.DrawingScale(fit, _contentScale);
    }

    /// <summary>The virtual area the fretboard may use: the panel at the drawing scale, narrowed when the board would run under the legend column.</summary>
    private UiRect FretboardArea()
    {
        var s = FretboardScale();
        var pane = new UiRect(0, 0, (Bounds.Width - CloseButtonReserve) / s, Bounds.Height / s);
        return FretboardGeometryRules.ContentArea(FretInput, pane, _look.FretboardPosition, ActiveLimits);
    }

    /// <summary>The board's layout in the panel's virtual space: the Core rules place it (Left, Centre or Right) beside the legend column.</summary>
    internal FretboardGeometryRules.Layout FretboardLayout() =>
        FretboardGeometryRules.Compute(FretInput, FretboardArea(), _look.FretboardPosition, horizontalOffset: _dragOffset / FretboardScale(), limits: ActiveLimits);

    /// <summary>The pane height at which the board of this track stops growing at <paramref name="paneWidth"/> (see <see cref="FretboardSizeRules.WidthLimitedPaneHeight"/>).</summary>
    internal double WidthLimitedPaneHeight(double paneWidth) => FretboardSizeRules.WidthLimitedPaneHeight(FretInput, paneWidth, CloseButtonReserve, ActiveLimits);

    /// <summary>The white keys of the keyboard size this look shows.</summary>
    internal int WhiteKeyCount => KeyboardPaneSizeRules.WhiteKeysFor(_look.KeyboardKeys);

    /// <summary>The keys' rectangle in the panel: the keyboard fills the pane between its insets, at most one white key width per 24 DIPs.</summary>
    internal UiRect KeysArea()
    {
        var (lowest, highest) = KeyRange();
        var available = Math.Max(0, Bounds.Width - CloseButtonReserve - KeyboardLegendColumn);   // the legend card sits to the right of the keys, as on the fretboard
        var whites = KeyboardGeometryRules.WhiteKeysIn(lowest, highest);
        var width = Math.Min(available, whites * KeyboardPaneSizeRules.MaxWhiteKeyWidth);
        // The keys keep a real piano's shape: never taller than their width allows (a tall pane, as in Band view, centres them).
        var natural = KeyboardPaneSizeRules.MaxPaneHeight(width, whites) - 2 * KeyboardPaneSizeRules.KeyInset;
        var height = Math.Max(0, Math.Min(Bounds.Height - 2 * KeyboardPaneSizeRules.KeyInset, natural));
        return new UiRect((available - width) / 2, (Bounds.Height - height) / 2, width, height);
    }

    private (int Lowest, int Highest) KeyRange()
    {
        var low = int.MaxValue; var high = int.MinValue; var any = false;
        foreach (var midi in LitMidis()) { any = true; low = Math.Min(low, midi); high = Math.Max(high, midi); }
        return KeyboardGeometryRules.RangeShownFor(_look.KeyboardKeys, low, high, any);
    }

    public override void Render(DrawingContext context)
    {
        var light = ActualThemeVariant == ThemeVariant.Light;
        Draw(_draw.Use(context), light);
    }

    /// <summary>Draws the pane into <paramref name="d"/> in the light or dark palette; Render calls it, tests call it with a recording context.</summary>
    internal void Draw(IDrawContext d, bool light)
    {
        var ink = AvaloniaPalette.InkOf(light);
        if (!_transparentBackdrop) d.Rect(ink("InstrumentBackground"), null, 0, 0, Bounds.Width, Bounds.Height);
        if (_track is null) { DrawNoTrack(d, ink); return; }
        switch (_kind)
        {
            case InstrumentPanelKind.Fretboard: DrawScaledFretboard(d, ink); break;
            case InstrumentPanelKind.Keyboard: DrawKeyboard(d, ink); break;
            default: DrawDrums(d, ink); break;
        }
        DrawFocusRing(d, ink);
    }

    /// <summary>The placeholder that stands in for the instrument when no track or an audio track is selected, centred.</summary>
    private void DrawNoTrack(IDrawContext d, Func<string, UiColor> ink)
    {
        var text = d.Text(_audioTrack ? AudioTrackPlaceholderText : NoTrackPlaceholderText, Font, NoTrackFontSize, ink("InstrumentMuted"), d.PixelsPerDip);
        d.DrawText(text, Bounds.Width / 2 - text.Width / 2, Bounds.Height / 2 - NoTrackLift - text.Height / 2);
    }


    protected override Size MeasureOverride(Size available)
    {
        // The panel takes the width its parent gives it.
        var width = double.IsFinite(available.Width) ? available.Width : 900;
        return new Size(0, _kind == InstrumentPanelKind.Drums ? Math.Max(PanelHeight, PercussionKeyMapRules.RequiredHeight(width)) : PanelHeight);
    }

    private bool IsLit(int midi)
    {
        foreach (var n in _lit) if (!n.Dead && n.Midi == midi) return true;
        return false;
    }

    private const byte MidiRoleNone = 0, MidiRoleNow = 1, MidiRoleNext = 2, MidiRoleUpcoming = 3, MidiRoleRecent = 4;
    private readonly byte[] _midiRole = new byte[128];
    private readonly int[] _midiUpcomingDepth = new int[128];
    private readonly NoteEvent?[] _midiRecentNote = new NoteEvent?[128];

    private void RebuildMidiLookup()
    {
        Array.Clear(_midiRole);
        if (!_playbackShown) return;
        if (_look.PreviewPrevious)
            foreach (var n in _playing.Recent)
                if ((uint)n.Midi < 128) { _midiRole[n.Midi] = MidiRoleRecent; _midiRecentNote[n.Midi] = n; }
        if (PreviewEnabled && _kind != InstrumentPanelKind.Drums)
        {
            for (var i = _playing.Upcoming.Count - 1; i >= 0; i--)
            {
                var m = _playing.Upcoming[i].Midi;
                if ((uint)m < 128) { _midiRole[m] = MidiRoleUpcoming; _midiUpcomingDepth[m] = _playing.UpcomingDepth[i]; }
            }
            foreach (var n in _playing.Next)
                if ((uint)n.Midi < 128) _midiRole[n.Midi] = MidiRoleNext;
        }
        foreach (var n in _playing.Released)
            if ((uint)n.Midi < 128) _midiRole[n.Midi] = MidiRoleNow;
        foreach (var n in _playing.Now)
            if ((uint)n.Midi < 128) _midiRole[n.Midi] = MidiRoleNow;
    }

    /// <summary>The fill of a key or pad that is lit, or null: the playing notes while playback shows them, else null.</summary>
    private UiColor? LitFill(int midi, Func<string, UiColor> ink)
    {
        if (!_playbackShown || (uint)midi >= 128) return null;
        return _midiRole[midi] switch
        {
            MidiRoleNow => ink("InstrumentCurrent"),
            MidiRoleNext => ink("InstrumentNext"),   // the note ink gives it the upcoming colour while it follows that
            MidiRoleUpcoming => ink("InstrumentAccent").WithOpacity(UpcomingBrightness(_midiUpcomingDepth[midi])),
            MidiRoleRecent when _midiRecentNote[midi] is { } recent => ink("InstrumentPast").WithOpacity(RecentBrightness(recent)),
            _ => null,
        };
    }

    private static bool AnyMidi(List<NoteEvent> notes, int midi)
    {
        foreach (var n in notes) if (n.Midi == midi) return true;
        return false;
    }

    /// <summary>The note at a point in the panel, or null off the instrument; the same mapping a click uses.</summary>
    public InstrumentNotePick? Pick(UiPoint point)
    {
        if (_track is null) return null;   // the placeholder has nothing to pick
        switch (_kind)
        {
            case InstrumentPanelKind.Fretboard:
                var scale = FretboardScale();
                if (!FretboardGeometryRules.HitTest(FretInput, FretboardArea(), new UiPoint(point.X / scale, point.Y / scale), out var s, out var fret, _look.FretboardPosition, limits: ActiveLimits)) return null;
                return new InstrumentNotePick(_track?.PitchOf(s, fret) ?? Tuning[s] + fret, s, fret);
            case InstrumentPanelKind.Keyboard:
                var (lowest, highest) = KeyRange();
                return KeyboardGeometryRules.KeyAt(KeysArea(), lowest, highest, point) is { } midi ? new InstrumentNotePick(midi, null, null) : null;
            default:
                return PercussionKeyMapRules.NoteAt(Bounds.Width, Bounds.Height, point) is { } note ? new InstrumentNotePick(note, null, null) : null;
        }
    }

    /// <summary>The centre of a fret on a string, in panel coordinates (where a click picks it).</summary>
    public UiPoint FretCentre(int stringIndex, int fret)
    {
        var p = FretboardGeometryRules.PositionOfTab(FretboardLayout(), stringIndex, fret);
        var s = FretboardScale();
        return new UiPoint(p.X * s, p.Y * s);
    }
}
