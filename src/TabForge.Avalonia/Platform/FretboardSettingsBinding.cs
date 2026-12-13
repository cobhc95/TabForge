using System;
using TabForge.Avalonia.Views.Docking;
using TabForge.Docking;
using TabForge.Models;
using TabForge.Platform;
using TabForge.Presenters;
using TabForge.Services.Music;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Platform;

// Owns: mapping the Fretboard & Keyboard settings onto the instrument panel: its Look (frets, left-handed, keyboard keys, preview,
//   marker and number sizes, string spacing, board position, note names, scale highlight, colours, follow), the kind override
//   (InstrumentView), the instrument pane's visibility and its side of the score (FretboardAtBottom through
//   DockLayoutTree.WithInstrumentSide). Colour names map to theme-table keys here; every target is written only when its value changes.
// Does not own: the drawing and geometry (InstrumentPanelView, FretboardGeometryRules, KeyboardGeometryRules), the dock rules
//   (DockLayoutTree), the settings file (MainWindowSettings), the palette values (Platform/Theme/Palette).
// Tests: TabForge.Avalonia.Tests.FretboardSettingsBindingTests.
public sealed class FretboardSettingsBinding
{
    /// <summary>The dock pane id of the instrument (fretboard) pane.</summary>
    internal const string InstrumentPaneId = "instrument";

    private readonly Func<FretboardMode>? _mode;
    private AppSettings _settings;
    private DockWorkspaceController? _dock;
    private InstrumentPanelStrip? _strip;
    private Look? _applied;
    private bool _bottomApplied;
    private bool _lockApplied;
    private bool _showApplied;

    /// <param name="mode">The editor mode on screen: the show/hide row applies that mode's remembered value (Tab when null).</param>
    public FretboardSettingsBinding(AppSettings settings, Func<FretboardMode>? mode = null)
    {
        _settings = settings;
        _mode = mode;
        _bottomApplied = settings.Appearance.FretboardAtBottom;
        _lockApplied = settings.Appearance.LockInstrumentSize;
        _showApplied = FretboardVisibilityMemory.Remembered(settings, mode?.Invoke() ?? FretboardMode.Tab)
            ?? settings.Appearance.ShowFretboard;
    }

    /// <summary>The panel's settings-driven values; each is the setting's own type, a Core helper's number, or a theme-table key.</summary>
    public sealed record Look(
        int Frets,
        bool LeftHanded,
        int KeyboardKeys,
        int PreviewHorizon,
        double FretNumberScale,
        int MarkerSizePercent,
        double StringSpacing,
        string InstrumentView,
        bool ShowNoteNames,
        bool FollowFretboard,
        FretboardHorizontalPosition FretboardPosition,
        bool LockInstrumentSize,
        int ScaleRoot,
        string ScalePitches,
        string ScaleStyle,
        string ScaleColourKey,
        double ScaleStrength,
        double MarkerBrightness,
        string WhiteKeyKey,
        double ScaleOpacity = 0.6,
        bool ScaleEmphasiseRoot = true,
        bool ScaleDimOutside = false,
        bool ScaleOnlyInView = false,
        UiColor? ScaleCustom = null,
        bool PreviewPrevious = true,
        FretboardStyles.Look? StyleOverride = null,
        double VibrationPeak = 1.0,
        double VibrationRate = 1.0,
        bool StringNumbers = false,
        int BoardBrightness = FretboardStyles.DefaultBoardBrightness,
        int NoteBrightness = FretboardStyles.DefaultNoteBrightness,
        TabForge.Platform.UiColor? NowColour = null,
        TabForge.Platform.UiColor? NextColour = null,
        TabForge.Platform.UiColor? UpcomingColour = null,
        bool RingDots = false,
        bool LegendMinimised = false,
        bool TechniqueTags = true,
        bool MovementLine = false,
        bool TechniqueMotion = true, double GlowIntensity = .5, double GlowRadius = 1.8,
        bool NextFollowUpcoming = false)
    {
        /// <summary>True when the person picked a colour of their own for any playing role (null colours follow the theme).</summary>
        public bool HasNoteColours => NowColour is not null || NextColour is not null || UpcomingColour is not null;

        /// <summary>The fretboard look drawn: the settings' own names (the Rosewood preset until they are read).</summary>
        public FretboardStyles.Look Style => StyleOverride ?? FretboardStyles.DefaultLook;

        /// <summary>The look the settings describe; preview is -1 (skip the look-ahead, like the drum map) when preview notes are off.</summary>
        public static Look From(AppSettings settings)
        {
            var editing = settings.Editing;
            var scale = ScaleOf(editing.ScaleHighlight);
            return new Look(
                Frets: editing.FretboardFrets,
                LeftHanded: editing.LeftHanded,
                KeyboardKeys: editing.KeyboardKeys,
                PreviewHorizon: editing.PreviewNotesEnabled ? editing.PreviewHorizon : -1,
                FretNumberScale: FretNumberSizes.Scale(editing.FretNumberSize),
                MarkerSizePercent: editing.FretMarkerSizePercent,
                StringSpacing: FretStringSpacings.Factor(editing.FretStringSpacing),
                InstrumentView: editing.InstrumentView,
                ShowNoteNames: editing.ShowNoteNames,
                FollowFretboard: settings.Follow.FollowFretboard,
                FretboardPosition: HorizontalPosition(settings.Appearance.FretboardPosition),
                LockInstrumentSize: settings.Appearance.LockInstrumentSize,
                ScaleRoot: scale.Root,
                ScalePitches: scale.Pitches,
                ScaleStyle: ScaleHighlightStyles.Normalize(editing.ScaleHighlightStyle),
                ScaleColourKey: ColourKey(editing.ScaleHighlightColour),
                ScaleStrength: ScaleHighlightStyles.StrengthFactor(editing.ScaleHighlightStrength),
                MarkerBrightness: FretMarkerLevels.Level(editing.FretMarkerBrightness),
                WhiteKeyKey: WhiteKeysPaletteKey(editing.KeyboardKeyColours),
                ScaleOpacity: ScaleHighlightStyles.OpacityFactor(editing.ScaleHighlightOpacity),
                ScaleEmphasiseRoot: editing.ScaleEmphasiseRoot,
                ScaleDimOutside: editing.ScaleDimOutside,
                ScaleOnlyInView: editing.ScaleOnlyInView,
                ScaleCustom: CustomColour(editing.ScaleHighlightColour, editing.ScaleHighlightCustomColour),
                PreviewPrevious: editing.PreviewPreviousNotesEnabled,
                StyleOverride: FretboardStyles.Normalize(FretboardStyles.LookOf(editing)),
                VibrationPeak: FretboardStyles.VibrationPeak(editing.FretboardVibration),
                VibrationRate: FretboardStyles.VibrationRate(editing.FretboardVibrationSpeed),
                StringNumbers: editing.FretboardStringNumbers,
                BoardBrightness: FretboardStyles.ClampBrightness(editing.FretboardBrightness),
                NoteBrightness: FretboardStyles.ClampBrightness(editing.FretboardNoteBrightness),
                NowColour: CustomColour("Custom", editing.FretNowColour),
                NextColour: CustomColour("Custom", editing.FretNextColour),
                UpcomingColour: CustomColour("Custom", editing.FretUpcomingColour),
                RingDots: FretNoteColours.NormalizeStyle(editing.FretDotStyle) == FretNoteColours.Ring,
                LegendMinimised: editing.FretLegendMinimised,
                TechniqueTags: editing.FretboardTechniqueTags,
                MovementLine: editing.FretboardMovementLine,
                TechniqueMotion: editing.FretboardTechniqueMotion,
                GlowIntensity: editing.FretboardGlow ? editing.FretboardGlowIntensity / 100.0 : 0,
                GlowRadius: editing.FretboardGlowRadius / 100.0,
                NextFollowUpcoming: editing.FretNextFollowUpcoming);
        }
    }

    /// <summary>Where the board sits beside the legend column: the Left, Centre or Right setting; anything else is Centre.</summary>
    public static FretboardHorizontalPosition HorizontalPosition(string? position) => position switch
    {
        "Left" => FretboardHorizontalPosition.Left,
        "Right" => FretboardHorizontalPosition.Right,
        _ => FretboardHorizontalPosition.Centre,
    };

    /// <summary>The colour of the "Custom" scale colour setting ("#RRGGBB" or see-through "#AARRGGBB"); null for any other colour name or an unreadable value.</summary>
    public static TabForge.Platform.UiColor? CustomColour(string? name, string? hex)
    {
        if (name != "Custom" || hex is not { Length: 7 or 9 } || hex[0] != (char)35 || !ColourHex.TryParseStrict(hex, out var c)) return null;
        return new TabForge.Platform.UiColor(c.A, c.R, c.G, c.B);
    }

    /// <summary>The theme-table key of a Scale highlight colour name; anything else is the lit-note green.</summary>
    public static string ColourKey(string? name) => name switch
    {
        "Accent" => "Accent",   // the applied accent, live
        "Blue" => "InstrumentAccent",
        "Amber" => "InstrumentNext",
        "Purple" => "InstrumentPurple",
        "Red" => "InstrumentRed",
        "Teal" => "InstrumentTeal",
        "Grey" => "InstrumentGrey",
        "Green" => "InstrumentCurrent",
        _ => "InstrumentCurrent",
    };

    /// <summary>The theme-table key of the white keys under the Keyboard key colours setting.</summary>
    public static string WhiteKeysPaletteKey(string? style) => style switch
    {
        KeyboardKeyStyles.Grey => "KeyboardGreyKey",
        KeyboardKeyStyles.White => "KeyboardWhiteKeyBright",
        _ => "KeyboardWhiteKey",
    };

    /// <summary>The root's pitch-class index and the 12 pitch classes of a "Root Scale" highlight ("Off" or empty gives none).</summary>
    private static (int Root, string Pitches) ScaleOf(string? highlight)
    {
        var none = (-1, "");
        if (string.IsNullOrWhiteSpace(highlight) || highlight == ScaleFinderPresenter.OffHighlight) return none;
        var parts = highlight.Split(' ', 2);
        if (parts.Length < 2) return none;
        var pitches = new char[12];
        Array.Fill(pitches, '0');
        foreach (var note in MusicTheoryService.ScaleNotes(parts[0], parts[1]))
        {
            var index = Array.IndexOf(MusicTheoryService.NoteNames, note);
            if (index >= 0) pitches[index] = '1';
        }
        return (Array.IndexOf(MusicTheoryService.NoteNames, parts[0]), new string(pitches));
    }

    /// <summary>The panel kind for a track under the InstrumentView setting: a named view wins, "Match the instrument" follows the track.</summary>
    public static InstrumentPanelKind KindFor(TrackModel track, string instrumentView) => instrumentView switch
    {
        InstrumentViews.Fretboard => InstrumentPanelKind.Fretboard,
        InstrumentViews.Keyboard => InstrumentPanelKind.Keyboard,
        InstrumentViews.Drums => InstrumentPanelKind.Drums,
        _ => InstrumentPanelStrip.KindOf(track),
    };

    /// <summary>The dock this binding moves the instrument pane in; set once the window's dock exists.</summary>
    public void BindDock(DockWorkspaceController dock) => _dock = dock;

    /// <summary>Makes <paramref name="strip"/> the panel the settings reach (the dock rebuilds it on change) and gives it the current look.</summary>
    public InstrumentPanelStrip Attach(InstrumentPanelStrip strip)
    {
        _strip = strip;
        _applied = null;
        Apply(_settings);
        return strip;
    }

    /// <summary>Applies the settings to the panel and the dock; called on every settings change.</summary>
    public void Apply(AppSettings settings)
    {
        _settings = settings;
        var look = Look.From(settings);
        if (_strip is not null && look != _applied)
        {
            _applied = look;
            _strip.Panel.Look = look;
            _strip.Refresh();
        }
        if (_dock is null) return;
        var locked = settings.Appearance.LockInstrumentSize;
        if (locked != _lockApplied)
        {
            _lockApplied = locked;
            _dock.SetNaturalHeightLock(InstrumentPaneId, locked);
        }
        // Only a change of the current mode's remembered value moves the pane: a mode switch (the piano roll's hold) is not a setting change,
        // and Band mode has no shared value (its cards keep their own per-track settings).
        if (FretboardVisibilityMemory.Remembered(settings, _mode?.Invoke() ?? FretboardMode.Tab) is { } shown)
        {
            if (_showApplied != shown && _dock.IsPanelVisible(InstrumentPaneId) != shown)
                _dock.SetPanelVisible(InstrumentPaneId, shown);
            _showApplied = shown;
        }
        var bottom = settings.Appearance.FretboardAtBottom;
        if (bottom != _bottomApplied)
        {
            _bottomApplied = bottom;
            _dock.ApplyLayout(DockLayoutTree.WithInstrumentSide(_dock.SnapshotLayout(), bottom));
        }
    }
}
