// Owns: the geometry and spacing every dialog window repeats: the text size, the content inset, the gap above a footer row, the margin of a
//   row, the footer button padding and minimum widths, and the width of a small dialog. Each named value is the number the sites used before
//   the table existed, so the dialogs keep their exact layout; two button widths stay separate because the dialog families genuinely differ.
// Does not own: colours (theme keys), the dialogs' content, or the layout rules of a particular window (each window still builds its own).
// Tests: TabForge.Avalonia.Tests.DialogMetricsTests.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using TabForge.Platform.Theme;

namespace TabForge.Avalonia.Views.Dialogs;

/// <summary>The named geometry and spacing of the app's dialog windows.</summary>
internal static class DialogMetrics
{
    /// <summary>The default text size of a dialog window (the app's other windows take the settings font size).</summary>
    public const double FontSize = 13;

    /// <summary>The vibrato settings window: field column width, slider, value label and name widths, and the row and hint gaps.</summary>
    public const double VibratoFieldsWidth = 330, VibratoSliderWidth = 170, VibratoValueWidth = 64, VibratoNameWidth = 56, VibratoRowGap = 4, VibratoHintGap = 8;
    public static void SpaceVibratoRow(global::Avalonia.Controls.Control control) => control.Margin = new(0, VibratoRowGap);
    public static void SpaceVibratoHint(global::Avalonia.Controls.Control control) => control.Margin = new(0, VibratoHintGap, 0, 0);

    /// <summary>The width of a small, fixed-width dialog that sizes its height to the content.</summary>
    public const double SmallDialogWidth = 420;

    /// <summary>The size of a window that shows a long read-only text (the third-party licences).</summary>
    public const double TextWindowWidth = 760;
    public const double TextWindowHeight = 560;

    /// <summary>Gives <paramref name="control"/> the uniform dialog inset as its margin.</summary>
    public static T Inset<T>(T control) where T : Layoutable { control.Margin = ContentInset; return control; }

    /// <summary>Opens <paramref name="window"/> centred on its owner.</summary>
    public static void CentreOnOwner(Window window) => window.WindowStartupLocation = WindowStartupLocation.CenterOwner;

    /// <summary>The minimum width of a dialog's footer action button (OK, Cancel and the like).</summary>
    public const double DialogButtonMinWidth = 80;

    /// <summary>The gap between two footer action buttons (DialogButtons.Row).</summary>
    public const double FooterButtonSpacing = 8;

    /// <summary>The same gap as a right margin, for a footer whose buttons sit in a docked row rather than DialogButtons.Row.</summary>
    public static readonly Thickness FooterButtonGap = new(0, 0, FooterButtonSpacing, 0);

    /// <summary>The minimum width of a prompt dialog's OK/Cancel buttons, the tighter of the two dialog button widths.</summary>
    public const double PromptButtonMinWidth = 76;

    /// <summary>The uniform inset of a dialog's content (and of a docked footer beside it).</summary>
    public static readonly Thickness ContentInset = new(12);

    /// <summary>The gap between a dialog's content and its footer row of buttons.</summary>
    public static readonly Thickness FooterGap = new(0, 10, 0, 0);
    /// <summary>The margin of one Composer pattern step: <paramref name="left"/> to its left, then the step gap on its right.</summary>
    public static Thickness ComposerStepMargin(double left) => new(left, 0, TabForge.Platform.Theme.ChromeMetrics.ComposerStepGap, 0);

    public static readonly Thickness HairlineAll = new(1), HairlineTop = new(0, 1, 0, 0), HairlineBottom = new(0, 0, 0, 1);
    /// <summary>Focus track settings: a row's padding, the gap above a section, under a section label, and between footer buttons.</summary>
    public static readonly Thickness FocusSectionTop = new(0, 12, 0, 0), FocusLabelGap = new(0, 0, 0, 6), FocusButtonGap = new(0, 0, 8, 0), FocusValueGap = new(10, 0, 0, 0);
    /// <summary>The Focus track window's insets: segment strip, value badge, a segment, the thumb ring, the amount rule and its inset and margin, the mix track and a mix column.</summary>
    public static readonly Thickness FocusStripPad = new(2), FocusValuePad = new(8, 3), FocusSegmentPad = new(8, 4), FocusThumbRing = new(2),
        FocusAmountRule = new(2, 0, 0, 0), FocusAmountPad = new(10, 4, 0, 6), FocusAmountMargin = new(12, 0, 12, 6), FocusMixTrackPad = new(2), FocusMixColumnGap = new(3, 0);
    /// <summary>The Focus track slider's unfilled rest: square on the left where the fill meets it, rounded on the right.</summary>
    public static readonly CornerRadius FocusSliderRestCorner = new(0, ChromeMetrics.RadiusSmall, ChromeMetrics.RadiusSmall, 0);

    /// <summary>The top and bottom margin of a dialog row, so rows in a column keep their two-pixel rhythm.</summary>
    public static readonly Thickness RowMargin = new(0, 2, 0, 2);

    /// <summary>The padding inside a dialog's footer action button.</summary>
    public static readonly Thickness ActionButtonPadding = new(12, 3, 12, 3);

    /// <summary>The padding inside the status notice action button (10, 2), keeping its exact size.</summary>
    public static readonly Thickness NoticeActionPadding = new(10, 2);

    /// <summary>The padding inside the status notice close button (8, 2), keeping its exact size.</summary>
    public static readonly Thickness NoticeClosePadding = new(8, 2);

    /// <summary>The left gap before each status notice button (10, 0, 0, 0), keeping its exact spacing.</summary>
    public static readonly Thickness NoticeButtonGap = new(10, 0, 0, 0);

    /// <summary>The Sections panel action button: padding and the gap below and right of it.</summary>
    public static readonly Thickness SectionActionPadding = new(10, 3), SectionActionGap = new(0, 0, 4, 4);

    /// <summary>The Mix Table row: toggle column width, value readout width, accent bar width and minimum row height.</summary>
    public const double MixToggleWidth = 120, MixReadoutWidth = 64, MixBarWidth = 3, MixRowMinHeight = 32;
    /// <summary>Mix Table track tabs: the change dot, the arrow and list buttons, and how far one arrow click scrolls the strip.</summary>
    public const double MixTabDot = 7, MixTabArrowWidth = 26, MixTabArrowHeight = 26, MixTabScrollStep = 160,
        MixWindowWidth = 560, MixTempoBoxWidth = 80, MixTransitionWidth = 130, MixInstrumentWidth = 180, MixTitleSize = 18, MixTabRule = 1, MixTabDotStroke = 1, MixTempoGap = 12, MixTabStrip = 3, MixTabListBar = 16, MixTabSelectedShade = 0.38, MixTabHoverShade = 0.18;

    /// <summary>The Mix Table row gaps: around the readout, around the control, around the accent bar and between rows.</summary>
    public static readonly Thickness MixTabPad = new(10, 5), MixTabGap = new(0, 0, 2, 0), MixTabStripMargin = new(0, 4, 0, 8), MixTabArrowMargin = new(2, 0), MixTabDotGap = new(0, 0, 6, 0), MixTabNoteMargin = new(3, 8, 0, 0),
        MixWindowPad = new(16), MixHeaderMargin = new(0, 0, 0, 4), MixFooterMargin = new(3, 16, 3, 0), MixAllTracksMargin = new(16, 0, 0, 0), MixOptionsMargin = new(3, 12, 0, 8), MixTabArrowPad = new(0), MixTabStripBorder = new(0, 0, 0, 3);
    public static readonly Thickness MixReadoutMargin = new(8, 0, 6, 0), MixEditorMargin = new(0, 4), MixBarMargin = new(0, 3), MixRowGap = new(0, 1);

    /// <summary>The "Unsaved changes" question: its width range, content inset, the gaps between its parts and lines, and the colour swatch (size and corner).</summary>
    public const double DiscardMinWidth = 380, DiscardMaxWidth = 560, DiscardLineSpacing = 4, DiscardLineGap = 6, DiscardButtonSpacing = 8, DiscardButtonHeight = 28, SwatchSize = 18, SwatchCorner = 4;

    /// <summary>The "Unsaved changes" question: the content inset, the gap above the list and above the buttons, and the swatch outline.</summary>
    public static readonly Thickness DiscardInset = new(18), DiscardListGap = new(0, 12, 0, 0), DiscardActionsGap = new(0, 16, 0, 0), SwatchOutline = new(1);

    /// <summary>The Choose instrument family header row: its padding, the gap above it, its corner radius, the chevron gap, the closed and open chevron turn in degrees.</summary>
    public static readonly Thickness PickerHeaderPadding = new(8, 6), PickerHeaderGap = new(0, 6, 0, 2), PickerChevronGap = new(0, 0, 8, 0);
    public const double PickerHeaderCorner = 6, PickerChevronClosed = 0, PickerChevronOpen = 90;

    /// <summary>The Composer panel: its content inset, a category card's inset and outer margin, the card and results outline, the gap above the
    /// search box and the results box, the gap under a badge, and the gap beside a card's accent dot.</summary>
    public static readonly Thickness ComposerPanelInset = new(10, 8), ComposerCardInset = new(8, 6), ComposerCardMargin = new(2),
        ComposerOutline = new(1), ComposerNoPadding = new(0), ComposerSearchGap = new(0, 8, 0, 0), ComposerResultsGap = new(0, 8, 0, 0), ComposerBadgeGap = new(0, 0, 0, 4),
        ComposerDotGap = new(0, 0, 4, 0), ComposerEdge = new(0, 0, 1, 0), ComposerPatternGap = new(0, 6, 0, 0), ComposerGripGap = new(0, 0, 6, 0);

    /// <summary>The colour picker popup: its width, the square and hue strip sizes, a colour cell, the corner, the position marker (radius and line) and the code box width.</summary>
    public const double ColourPopupWidth = 272, ColourSquareWidth = 200, ColourSquareHeight = 140, HueStripWidth = 22, ColourCellSize = 22, ColourPopupCorner = 6, MarkerRadius = 6, MarkerLine = 2, CodeBoxWidth = 120;

    /// <summary>The colour picker popup: colours per row of the ready-made grid.</summary>
    public const int ColourPerRow = 8;

    /// <summary>The colour picker popup: the inset, the gap around a colour cell, the gap above each part, between buttons and beside the square.</summary>
    public static readonly Thickness ColourPopupInset = new(10);
    public static readonly Thickness ColourCellGap = new(2);
    public static readonly Thickness ColourPartGap = new(0, 8, 0, 0);
    /// <summary>The colour picker's opacity percentage: wide enough for "100%".</summary>
    public const double OpacityValueWidth = 40;
    public static readonly Thickness ColourButtonGap = new(0, 0, 6, 0);

    /// <summary>The width of a colour setting's button (ColourButton) in the settings windows (Settings and Fretboard settings), so the two cannot drift apart.</summary>
    public const double ColourSettingWidth = 200;

    /// <summary>The gaps beside the swatch and before the arrow inside a colour button.</summary>
    public static readonly Thickness ColourButtonSwatchGap = new(0, 0, 8, 0), ColourButtonArrowGap = new(8, 0, 0, 0);
    public static readonly Thickness ColourSquareGap = new(0, 0, 8, 0);
    public static readonly Thickness SelectedOutline = new(2);

    /// <summary>Score text &amp; fonts window: the area list, form rows, read-outs and button row.</summary>
    public const double TextStyleAreasWidth = 190, TextStyleSizeWidth = 140, TextStyleOutlineWidth = 100, TextStyleReadOutWidth = 44, TextStyleLabelWidth = 90, TextStyleWindowWidth = 520;
    public static readonly Thickness TextStyleAreasGap = new(0, 0, 12, 0), TextStyleItalicGap = new(12, 0, 0, 0), TextStyleOutlineGap = new(8, 0, 0, 0), TextStyleInset = new(14),
        TextStyleInheritGap = new(6, 0, 0, 0), TextStyleResetGap = new(0, 8, 0, 0), TextStyleRowGap = new(0, 3, 0, 3), TextStyleButtonsGap = new(0, 12, 0, 0);

    /// <summary>The settings rail: the header's subtitle gap and inset, a rail item with no margin and the inset of a band caption.</summary>
    public static readonly Thickness PrefsHeaderSubtitleGap = new(0, 2, 0, 0), PrefsHeaderInset = new(ChromeMetrics.SettingsRailRowInset, 14, 12, 10),
        PrefsRailItemMargin = default, PrefsRailLabelGap = new(ChromeMetrics.SettingsRailLabelGap, 0, 0, 0),
        PrefsRailCaptionPadding = new(ChromeMetrics.SettingsRailCaptionIndent, ChromeMetrics.SettingsRailCaptionTop, 0, ChromeMetrics.SettingsRailCaptionBottom);

    /// <summary>The settings title block's subtitle size and the minimum width of a settings pull-down.</summary>
    public const double PrefsSubtitleFontSize = 11.5, PrefsChoiceMinWidth = 200;

    /// <summary>The settings rail's padding, with room on the right when the window asks for it.</summary>
    public static Thickness PrefsRailPadding(double right) => new(0, 0, right, 0);

    /// <summary>Preferences window: the rail's right border, the page cards' margin, a row group's gap above and the "More options" toggle's pull to the left.</summary>
    public static readonly Thickness PrefsRailBorder = new(0, 0, 1, 0), PrefsCardsMargin = new(16, 8, 16, 16), PrefsRowsGap = new(0, 4, 0, 0), PrefsMoreToggleMargin = new(-6, 0, 0, 0);

    /// <summary>The Global tuning window: its width, the shift box, the card caption size, a string's note badge and its − / + step buttons.</summary>
    public const double GlobalTuningWindowWidth = 680, GlobalTuningShiftWidth = 56, GlobalTuningCaptionFontSize = 10.5,
        GlobalTuningBadgeWidth = 50, GlobalTuningBadgeHeight = 24, GlobalTuningStepWidth = 28, GlobalTuningStepHeight = 24;

    /// <summary>The media windows (copy question, copy progress, find missing media): widths, list heights, bar and button height, small text, corner.</summary>
    public const double MediaPromptWidth = 580, MediaTreeIndent = 12, MediaProgressWidth = 420, MediaRelinkWidth = 600, MediaRelinkMinWidth = 420,
        MediaListMaxHeight = 150, MediaRelinkListMaxHeight = 220, MediaBarHeight = 8, MediaButtonHeight = 28, MediaSmallText = 12, MediaCorner = 4;

    /// <summary>The media windows: the gaps above the Remember box, around the file list, above the bar, a list row's inset, the gap before a detail and a status, the button padding, the outline.</summary>
    public static readonly Thickness MediaListGap = new(0, 8, 0, 4), MediaBarGap = new(0, 10, 0, 4), MediaRowInset = new(6, 3),
        MediaDetailGap = new(10, 0, 0, 0), MediaStatusGap = new(8, 0), MediaButtonPadding = new(14, 0), MediaFrameGap = new(0, 0, 0, 6), MediaOutline = new(1),
        MediaLayoutHeadingGap = new(0, 10, 0, 4), MediaCardLeftGap = new(0, 0, 4, 8), MediaCardRightGap = new(4, 0, 0, 8);

    /// <summary>The left indent of a line of a folder-tree sketch, <paramref name="depth"/> levels in.</summary>
    public static Thickness MediaTreeIndentOf(int depth) => new(depth * MediaTreeIndent, 0, 0, 0);

    /// <summary>Sets the button's padding and returns it (builder code outside the metrics owner does not assign layout).</summary>
    public static global::Avalonia.Controls.Button WithPadding(this global::Avalonia.Controls.Button button, Thickness padding)
    {
        button.Padding = padding;
        return button;
    }

    /// <summary>A light-dismiss popup shown at <paramref name="placement"/> (under by default) the anchor; the one place anchored pickers are built.</summary>
    public static Popup AnchoredPopup(Control anchor, Control child, PlacementMode placement = PlacementMode.Bottom) =>
        new() { PlacementTarget = anchor, Placement = placement, IsLightDismissEnabled = true, Child = child };

    /// <summary>Gives a Choose instrument family header its padding, gap above and corner radius.</summary>
    public static void StylePickerHeader(global::Avalonia.Controls.Border header)
    {
        header.Padding = PickerHeaderPadding;
        header.Margin = PickerHeaderGap;
        header.CornerRadius = new CornerRadius(PickerHeaderCorner);
    }

    /// <summary>The margin with its top side set (the other sides as given).</summary>
    public static Thickness WithTop(this Thickness t, double top) => new(t.Left, top, t.Right, t.Bottom);

    /// <summary>The margin with its left side set (the other sides as given).</summary>
    public static Thickness WithLeft(this Thickness t, double left) => new(left, t.Top, t.Right, t.Bottom);

    /// <summary>Sets the inner padding of a templated control and returns it (builder code outside the metrics owner does not assign layout).</summary>
    public static T WithPadding<T>(this T control, Thickness padding) where T : TemplatedControl
    {
        control.Padding = padding;
        return control;
    }

    /// <summary>Sets the inner padding of a bordered box and returns it (builder code outside the metrics owner does not assign layout).</summary>
    public static Border WithPadding(this Border border, Thickness padding)
    {
        border.Padding = padding;
        return border;
    }

    /// <summary>Sets the outer margin of the control and returns it (builder code outside the metrics owner does not assign layout).</summary>
    public static T WithMargin<T>(this T control, Thickness margin) where T : Layoutable
    {
        control.Margin = margin;
        return control;
    }

    /// <summary>The bend and tremolo-bar editor's side panel: its width, the height range of the list of the person's presets and the space between its buttons.</summary>
    public const double CurveSideWidth = 240, CurvePresetListMinHeight = 90, CurvePresetListMaxHeight = 150, CurveSideSpacing = 6;

    /// <summary>The shape icon before a curve type in the bend and tremolo-bar editors' type list: its side and the gap to the name.</summary>
    public const double CurveIconSize = 16, CurveIconSpacing = 8;

    /// <summary>The bend and tremolo-bar editor's side panel: the gap left of it, under the first heading, above and under the second heading, and above the buttons.</summary>
    public static readonly Thickness CurveSideGap = new(16, 0, 0, 0), CurveHeadingGap = new(0, 0, 0, 4), CurveSecondHeadingGap = new(0, 12, 0, 4), CurveButtonsGap = new(0, 8, 0, 0);

    /// <summary>The "Insert several bars" dialog: its width and the bar-count box width.</summary>
    public const double InsertBarsWidth = 340, InsertBarsCountWidth = 72;

    /// <summary>The "Audio crosses this section" prompt: its width, the card corner, the gaps below the question and between cards, the card inset and outline, the hint indent, the gap above the Remember row.</summary>
    public const double PluginApprovalWidth = 520, PluginApprovalListMaxHeight = 160;

    public const double SectionAudioWidth = 480, SectionAudioCardCorner = 6;
    public static readonly Thickness SectionAudioQuestionGap = new(0, 0, 0, 10), SectionAudioCardGap = new(0, 0, 0, 6), SectionAudioCardInset = new(10, 6),
        SectionAudioCardOutline = new(1), SectionAudioHintIndent = new(22, 1, 0, 0), SectionAudioRememberGap = new(0, 6, 0, 0);

    /// <summary>The shared prompt chrome (PromptChrome): heading size, muted line size, action button height and minimum width, the gap between buttons.</summary>
    public const double PromptHeadingSize = 16, PromptMutedSize = 12, PromptButtonHeight = 26, PromptActionMinWidth = 68, PromptButtonSpacing = 8;

    /// <summary>The shared prompt chrome: the content inset, the gaps under the heading and the muted line, above the footer, before the Remember hint, and the action button padding.</summary>
    public static readonly Thickness PromptInset = new(16, 14), PromptHeadingGap = new(0, 0, 0, 4), PromptMutedGap = new(0, 0, 0, 10), PromptFooterGap = new(0, 8, 0, 0),
        PromptHintGap = new(6, 0, 0, 0), PromptActionPadding = new(12, 0);

    /// <summary>The Transpose popup (T with notes selected): its width, the round - and + buttons, the big number's width and text size, the octave pills' height and
    /// width, and the gap between rows.</summary>
    public const double TransposePopupWidth = 340, TransposeStepSize = 40, TransposeNumberWidth = 150, TransposeNumberSize = 26, TransposePillHeight = 26,
        TransposePillWidth = 132, TransposeRowSpacing = 8;

    /// <summary>The Transpose popup's round button corner (half its size) and its pill corner (half the pill height).</summary>
    public static readonly CornerRadius TransposeStepCorner = new(TransposeStepSize / 2), TransposePillCorner = new(TransposePillHeight / 2);

    /// <summary>The Move notes popup: the two segments' height, the note-name chips' height and least width, the Before / After label width and the caption text size.</summary>
    public const double MoveSegmentHeight = 48, MoveChipHeight = 22, MoveChipMinWidth = 40, MoveRowLabelWidth = 52, MoveSmallSize = 11, MoveSegmentTitleSize = 13, MoveChipInsetX = 8;

    /// <summary>The Move notes popup's chip corner (half its height), the gap above each section label, the chip inset, the gap under a small caption and the segment inset.</summary>
    public static readonly CornerRadius MoveChipCorner = new(MoveChipHeight / 2);
    public static readonly Thickness MoveSectionGap = new(0, 12, 0, 6), MoveCaptionGap = new(0, 2, 0, 0), MoveSegmentInset = new(8, 4), MoveChipRowGap = new(0, 4, 0, 0);

    /// <summary>The Transpose popup's frame (the prompt inset and a 1 DIP edge) around <paramref name="child"/>.</summary>
    public static Border TransposeFrame(Control child) =>
        new() { Child = child, BorderThickness = new Thickness(1), Padding = PromptInset };

    /// <summary>A light-dismiss popup centred over <paramref name="target"/>.</summary>
    public static Popup CenteredPopup(Control target, Control child) =>
        new() { PlacementTarget = target, Placement = PlacementMode.Center, IsLightDismissEnabled = true, Child = child };

    /// <summary>The Articulations tab of the MIDI processing window: column widths, the row height and the gaps between its parts.</summary>
    public const double ArticulationActionWidth = 140, ArticulationValueWidth = 90, ArticulationValue2Width = 64, ArticulationModeWidth = 100,
        ArticulationPresetWidth = 240, ArticulationLeadWidth = 56, ArticulationRowMinHeight = 34;
    public static readonly Thickness ArticulationCellGap = new(4, 0), ArticulationLabelGap = new(0, 0, 8, 0), ArticulationButtonPadding = new(10, 3),
        ArticulationButtonGap = new(6, 0, 0, 0), ArticulationPaneGap = new(0, 6, 0, 0), ArticulationTextGap = new(0, 6, 0, 6), ArticulationTableGap = new(0, 0, 8, 0),
        ArticulationLabelEnd = new(0, 0, 6, 0), ArticulationHeadFirst = new(0, 0, 0, 4), ArticulationHead = new(4, 0, 0, 4);

    /// <summary>Preset rows (the drop-downs and the preset lists): the icon and grip sizes, the stroke of a drawn icon, the least row height, the header text size,
    /// the share of the strongest ink a pressed icon keeps, and the corner and width of the Undo message.</summary>
    public const double PresetIconSize = 14, PresetIconStroke = 1.4, PresetGripWidth = 14, PresetGripDot = 1.3, PresetRowMinHeight = 22, PresetHeaderSize = 11,
        PresetPressedInk = 0.7, PresetEditorHeight = 22, UndoToastCorner = 6, UndoToastMaxWidth = 460, UndoToastBottomGap = 24;

    /// <summary>Preset rows: the row's inset, the gap before the icons, the room above a group header, the text box padding, the gap above an error line,
    /// the gap before a row's label, and the Undo message's inset and the gap before its button.</summary>
    public static readonly Thickness PresetRowInset = new(2, 1), PresetToolsGap = new(6, 0, 0, 0), PresetHeaderGap = new(0, 4, 0, 1), PresetEditorPadding = new(2, 0),
        PresetErrorGap = new(0, 2), PresetNoOutline = new(0),
        UndoToastOutline = new(1), UndoToastInset = new(14, 8), UndoToastButtonGap = new(14, 0, 0, 0), PresetLabelGap = new(4, 0, 0, 0);

    /// <summary>Gives a preset row its inset and returns it.</summary>
    public static Border WithPresetInset(this Border row) { row.Padding = PresetRowInset; return row; }

    /// <summary>Gives an in-place rename box its height and padding and returns it.</summary>
    public static TextBox AsPresetEditor(this TextBox box) { box.Height = PresetEditorHeight; box.Padding = PresetEditorPadding; return box; }

    /// <summary>Gives the "Deleted ... Undo" message its inset, outline, corner, width limit and gap above the window edge.</summary>
    public static Border AsUndoToast(this Border toast)
    {
        toast.Padding = UndoToastInset;
        toast.MaxWidth = UndoToastMaxWidth;
        toast.BorderThickness = UndoToastOutline;
        toast.CornerRadius = new CornerRadius(UndoToastCorner);
        return toast;
    }

    /// <summary>Gives a radio card its inset, outline and corner radius.</summary>
    public static void StyleChoiceCard(global::Avalonia.Controls.Border card)
    {
        card.Padding = SectionAudioCardInset;
        card.BorderThickness = SectionAudioCardOutline;
        card.CornerRadius = new CornerRadius(SectionAudioCardCorner);
        card.Margin = SectionAudioCardGap;
    }

    /// <summary>The IR Loader window (a built-in effect's editor): its size, the file label column, the slider and value widths, the picture height and its strokes.</summary>
    public const double IrLoaderWidth = 660, IrLoaderHeight = 600, IrLoaderMinWidth = 520, IrLoaderMinHeight = 460, IrLabelWidth = 120, IrSliderWidth = 320,
        IrValueWidth = 70, IrGraphMinHeight = 120, IrCurveStroke = 1.5, IrGridStroke = 1;

    /// <summary>The IR Loader window: the gap under a row, left of a button, around the picture, and a button's padding.</summary>
    public static readonly Thickness IrRowGap = new(0, 0, 0, 6), IrButtonGap = new(8, 0, 0, 0), IrSectionGap = new(0, 8, 0, 8), IrButtonPadding = new(10, 2);

    /// <summary>The built-in effect windows (EQ, Compressor, Limiter, Delay, Noise Gate): window sizes, the label and value columns of a slider row, the graph and meter sizes and strokes.</summary>
    public const double EqWidth = 960, EqHeight = 700, EqMinWidth = 780, EqMinHeight = 600, CompressorWidth = 780, CompressorHeight = 440, CompressorMinWidth = 660, CompressorMinHeight = 400,
        LimiterWidth = 560, LimiterHeight = 340, LimiterMinWidth = 460, LimiterMinHeight = 300, DelayWidth = 580, DelayHeight = 330, DelayMinWidth = 480, DelayMinHeight = 290,
        GateWidth = 560, GateHeight = 340, GateMinWidth = 460, GateMinHeight = 300,
        ReverbWidth = 580, ReverbHeight = 330, ReverbMinWidth = 480, ReverbMinHeight = 290,
        FxLabelWidth = 112, FxValueWidth = 90, FxBandLabelWidth = 40, FxBandValueWidth = 66, FxGraphMinHeight = 120, FxTransferMinSize = 200, FxBandColumnMinWidth = 220, FxCutColumnMinWidth = 300, FxCompressorColumnMinWidth = 380, FxMeterHeight = 14, FxMeterLabelWidth = 128,
        FxLightSize = 16, FxDotRadius = 6, FxDotSelectedRadius = 8.5, FxDotHit = 12, FxCurveStroke = 2, FxGridStroke = 1, FxMarkerStroke = 1.5, FxMeterRadius = 3,
        FxListSplitterWidth = 16,
        FxPlotLeft = 38, FxPlotTop = 10, FxPlotRight = 12, FxPlotBottom = 22, FxLabelInset = 4, FxQStep = 1.12;

    /// <summary>The built-in editors' on/off button: its padding, outline thickness and smallest height.</summary>
    public static readonly Thickness FxTogglePadding = new(10, 2, 10, 2), FxToggleOutline = new(1);
    public const double FxToggleMinHeight = 22;

    /// <summary>The built-in effect windows: the gap under a row, between columns and sections, under a band heading and before a button.</summary>
    public static readonly Thickness FxRowGap = new(0, 0, 0, 6), FxColumnGap = new(0, 0, 14, 0), FxSectionGap = new(0, 10, 0, 6), FxBandHeadGap = new(0, 0, 0, 4), FxButtonGap = new(10, 0, 0, 0);

    /// <summary>The small action button beside a status line (Add plug-in: Pause, Resume, Stop): the notice button gap and padding.</summary>
    public static Button StatusAction(Button button)
    {
        button.Margin = NoticeButtonGap;
        button.Padding = NoticeActionPadding;
        return button;
    }

    /// <summary>The FX chain rows: kind column, small text, row height, chevron, tick gap, folder glyph, new-button glyph and the Active on badge.</summary>
    public const double FxRowKindWidth = 32, FxRowSmallFont = 11, FxRowMinHeight = 24, FxRowChevronSize = 20, FxRowChevronGlyph = 10,
        FxRowFolderWidth = 16, FxRowFolderHeight = 14, FxRowFolderStroke = 1.3, FxRowChevronStroke = 1.6,
        FxRowNewStroke = 1.3, FxRowNewIconWidth = 17, FxRowNewIconHeight = 16, FxRowNewSize = 24,
        FxRowBadgeWidth = 11, FxRowBadgeHeight = 9, FxRowBadgeStroke = 1.2, FxRowBadgeGap = 6, FxRowHintMaxWidth = 130, FxRowIndentStep = 16;

    /// <summary>The FX chain rows: badge, hint, tick, folder, count and chevron gaps, and the no-pad / no-outline used by the icon buttons.</summary>
    public static readonly Thickness FxRowBadgeMargin = new(6, 0, 0, 0), FxRowHintMargin = new(0, 2, 0, 0), FxRowNoPad = new(0),
        FxRowChevronGap = new(0, 0, 4, 0), FxRowTickMargin = new(0, 0, 6, 0), FxRowFolderGap = new(0, 0, 8, 0), FxRowCountMargin = new(8, 0, 2, 0);

    /// <summary>The indent of an FX chain row <paramref name="depth"/> levels in (mirrors FxChainDropMath.Indent).</summary>
    public static Thickness FxRowIndent(int depth) => new(depth * FxRowIndentStep, 0, 0, 0);

    /// <summary>The Active on popup: width, inset, corner, outline, gaps, and the icon button (glyph, dot, padding, corner of the dot).</summary>
    public const double ActiveOnPopupWidth = 300, ActiveOnPopupPadding = 14, ActiveOnPopupCorner = 8, ActiveOnPopupBorder = 1, ActiveOnGroupGap = 8,
        ActiveOnTitleSize = 14, ActiveOnSubtitleSize = 12, ActiveOnButtonGap = 8, ActiveOnIconSize = 16, ActiveOnIconStroke = 2, ActiveOnButtonSize = 28, ActiveOnButtonRadius = 6, ActiveOnDotSize = 6, ActiveOnDotStroke = 1;

    /// <summary>The Active on popup and button: gap above a label, the subtitle gap, the button padding and gap, the dot's offset.</summary>
    public static readonly Thickness ActiveOnSectionMargin = new(0, 6, 0, 2), ActiveOnSubtitleMargin = new(0, 0, 0, 4), ActiveOnStatusMargin = new(0, 6, 0, 0),
        ActiveOnButtonRowMargin = new(0, 10, 0, 0), ActiveOnButtonPadding = new(10, 3, 10, 3), ActiveOnButtonMargin = new(0, 0, 4, 0), ActiveOnDotMargin = new(0, 3, 3, 0);

    /// <summary>The MIDI export window: field widths, size and minimum size.</summary>
    public const double MidiExportBarWidth = 60, MidiExportSecWidth = 70, MidiExportWidth = 560, MidiExportHeight = 560,
        MidiExportMinWidth = 480, MidiExportMinHeight = 420, MidiExportFieldMinWidth = 48;

    /// <summary>The MIDI export window: primary and secondary button padding, small button padding and the gap before the buttons.</summary>
    public static readonly Thickness MidiExportPrimaryPadding = new(18, 4, 18, 4), MidiExportSecondaryPadding = new(14, 4, 14, 4),
        MidiExportSmallPadding = new(10, 1, 10, 1), MidiExportButtonGap = new(0, 0, 8, 0);

    /// <summary>The MIDI export Techniques rows: the track name column, the status column (its minimum and the widest it grows before it wraps),
    /// the preset selector, and the width kept free beside a row's controls (the window's insets and frames) so they never pass the edge.</summary>
    public const double MidiExportTechniqueNameWidth = 128, MidiExportTechniqueCountWidth = 112, MidiExportTechniqueStatusMaxWidth = 260,
        MidiExportTechniqueSelectorWidth = 216, MidiExportTechniqueReserve = 56;

    /// <summary>The Export PDF window: its width, the track list's tallest height before it scrolls, the page 1 thumbnail's width (A4 tall),
    /// the thumbnail's raster pixels per screen pixel, the size glyphs' small and large text, and the wait after a change before page 1 redraws (ms).</summary>
    public const double PdfExportWidth = 900, PdfExportListMaxHeight = 260, PdfPreviewWidth = 190, PdfPreviewHeight = PdfPreviewWidth * 842 / 595,
        PdfPreviewDensity = 2, PdfSizeGlyphSmall = 10, PdfSizeGlyphLarge = 17, PdfPreviewDelayMs = 150;

    /// <summary>The Export PDF window: the gap between its two columns, after each track link, around an output option and above the Show box.</summary>
    public static readonly Thickness PdfExportColumnGap = new(0, 0, 8, 0), PdfExportLinkGap = new(0, 6, 12, 0), PdfExportOptionGap = new(0, 3, 0, 3),
        PdfExportShowGap = new(0, 8, 0, 0);

    /// <summary>The gap around each part of a MIDI export row that flows onto a second line when the window is narrow.</summary>
    public static readonly Thickness MidiExportPartGap = new(0, 3, 8, 3);

    /// <summary>The piano roll toolbar: least widths, chip dot and gaps.</summary>
    public const double PianoRollToolMinWidth = 30, PianoRollComboMinWidth = 76, PianoRollChipDot = 9,
        PianoRollInnerGap = 2, PianoRollGroupGap = 6, PianoRollRowGap = 4;

    /// <summary>The piano roll toolbar's group captions (tiny upper-case, muted) and the Step input group's dropdown least width.</summary>
    public const double PianoRollCaptionSize = 10, PianoRollWideComboMinWidth = 120;

    /// <summary>The gap under a group caption and the inset either side of a group divider.</summary>
    public static readonly Thickness PianoRollCaptionGap = new(2, 0, 0, 1), PianoRollDivider = new(1, 0, 0, 0);

    /// <summary>The inset either side of a toolbar group's divider line.</summary>
    public const double PianoRollDividerInset = 6;

    /// <summary>The thin outline drawn inside each plain piano roll note, so touching notes on one row read as separate blocks.</summary>
    public const double PianoRollNoteEdge = 1;

    /// <summary>The piano roll toolbar group frame: outline and inset.</summary>
    public static readonly Thickness PianoRollFrameOutline = new(1), PianoRollFramePadding = new(2, 0);

    /// <summary>Gives a piano roll group frame its outline and inset.</summary>
    public static Border StylePianoRollFrame(Border frame)
    {
        frame.BorderThickness = PianoRollFrameOutline;
        frame.Padding = PianoRollFramePadding;
        return frame;
    }

    /// <summary>The "Reset entire app" dialog: its size, both step lists, the space between rows and the typed-word box.</summary>
    public const double ResetAppWidth = 640, ResetAppHeight = 560, ResetAppMinHeight = 420, ResetAppListMaxHeight = 230,
        ResetAppSpacing = 8, ResetAppConfirmWidth = 150;

    /// <summary>The "Reset entire app" dialog: the gap before the keep/wiped lists and above the footer.</summary>
    public static readonly Thickness ResetAppConfirmGap = new(0, 10, 0, 0);

    /// <summary>The MIDI processing window and its sibling editors (MidiParamEditors, MidiNoteMapRows, MidiPresetBars, Articulations pane/row):
    /// adaptive widths so narrow windows wrap instead of clipping. The two list columns shrink first to their minimums while the editor
    /// keeps its minimum; the window cannot be dragged smaller than the three minimums plus insets, gaps and chrome, and each column
    /// clips to its own bounds with ellipsized rows (full name in the tooltip) while the editor scrolls sideways only as a last resort.</summary>
    public const double MidiWindowWidth = 1020, MidiWindowHeight = 620,
        MidiCatalogWidth = 250, MidiCatalogMinWidth = 140, MidiListWidth = 250, MidiListMinWidth = 140, MidiEditorMinWidth = 280,
        MidiLabelWidth = 140, MidiLabelMinWidth = 64, MidiChoiceWidth = 150, MidiChoiceMinWidth = 196, MidiTextBoxWidth = 300, MidiTextMinWidth = 200,
        MidiKnobSize = 28, MidiValueWidth = 90, MidiValueMinWidth = 64, MidiNoteInputMinWidth = 140, MidiNoteFrameMinWidth = 200,
        MidiLabelReserve = 218, MidiColumnGap = 10, MidiWindowChromeWidth = 20, MidiWindowChromeHeight = 100, MidiEditorMinHeight = 320,
        MidiTipMaxWidth = 320, MidiChipCorner = 9, MidiFrameCorner = 3, MidiFrameOutline = 1, MidiSmallText = 11;

    /// <summary>The smallest window that still fits the three columns at their minimums: both lists plus the editor plus the content
    /// insets, the two inter-column gaps and the frame allowance, so the window cannot be dragged smaller than its columns.</summary>
    public static double MidiWindowMinWidth => MidiCatalogMinWidth + MidiListMinWidth + MidiEditorMinWidth
        + MidiContentInset.Left + MidiContentInset.Right + MidiColumnGap * 2 + MidiWindowChromeWidth;

    /// <summary>The smallest window height that still fits the editor column at its minimum plus the title, preset and status chrome.</summary>
    public static double MidiWindowMinHeight => MidiEditorMinHeight + MidiWindowChromeHeight;

    /// <summary>The MIDI editors' gaps and insets: content inset, pane gap, param row gap, chip gap, frame inset, learn gap, button gaps.</summary>
    public static readonly Thickness MidiContentInset = new(10), MidiPaneGap = new(0, 0, 10, 0), MidiRowGap = new(0, 3, 12, 3),
        MidiFrameInset = new(6), MidiNoteGap = new(0, 0, 0, 6), MidiInputGap = new(0, 0, 6, 0), MidiLearnGap = new(6, 0, 0, 0),
        MidiCheckGap = new(6, 0, 0, 0), MidiValueGap = new(8, 0, 0, 0), MidiChipGap = new(0, 0, 4, 4), MidiChipInset = new(6, 1),
        MidiSectionGap = new(0, 10, 0, 2), MidiHeadGap = new(0, 0, 0, 4), MidiFrameGap = new(2), MidiDetailPad = new(0, 0, 8, 0),
        MidiButtonPad = new(10, 2), MidiButtonGap = new(6, 0, 0, 0), MidiSearchGap = new(0, 0, 0, 6), MidiBarGap = new(0, 6, 0, 0),
        MidiItemPad = new(10, 3), MidiMapButtonsGap = new(140, 6, 0, 0), MidiMapSummaryGap = new(140, 8, 0, 0),
        MidiFrameBorder = new(1), MidiHighlightBorder = new(2);

    /// <summary>The redesigned MIDI processing window: icon sizes, the framed parameter cards, the chain rows (drag handle, icon, power toggle),
    /// the drop line of a drag, the dashed add slot, the icon buttons of the preset rows, and the gaps of the adaptive card rows
    /// (MidiCardPanel puts two knobs side by side when both fit with the card's shared label column, one per line otherwise).</summary>
    public const double MidiIconSize = 14, MidiHeaderIconSize = 18, MidiCardCorner = 6, MidiDragThreshold = 4, MidiDropLineHeight = 2,
        MidiDashOn = 3, MidiDashOff = 2, MidiDashStroke = 1, MidiAddSlotMinHeight = 30, MidiCardColumnGap = 14, MidiFieldGap = 8, MidiStackGap = 2,
        MidiPresetBoxMinWidth = 120, MidiPresetBoxWidth = 200, MidiHeaderGap = 8, MidiRowIconGap = 6, MidiPowerSize = 22;

    /// <summary>The redesigned MIDI processing window's insets and gaps: card padding and spacing, the card heading, group headings, icon buttons, footer.</summary>
    public static readonly Thickness MidiCardPad = new(10, 8), MidiCardGap = new(0, 0, 0, 8), MidiCardHeadGap = new(0, 0, 0, 6), MidiIconGap = new(0, 0, 6, 0),
        MidiChainRowPad = new(2, 3), MidiFieldPad = new(0, 3), MidiGroupHeadPad = new(0, 4, 0, 2), MidiAddSlotGap = new(0, 6, 0, 0), MidiFooterGap = new(0, 8, 0, 0),
        MidiIconButtonPad = new(5), MidiHeaderPad = new(0, 0, 0, 6), MidiPowerPad = new(3);

    /// <summary>The dropdown caption (COMPACT MODE / piano roll lane picker): shared font size, gap, chevron size and stroke.</summary>
    public const double DropdownCaptionFontSize = 12.65, DropdownCaptionGap = 4,
        DropdownCaptionChevronWidth = 10, DropdownCaptionChevronHeight = 6, DropdownCaptionChevronStroke = 1.4;

    /// <summary>The track properties window (tuning card, capo card, string rows, MIDI card, left column): exact widths, heights, font sizes and board geometry.</summary>
    public const double TrackTuningControlsWidth = 150, TrackTuningCountBoxWidth = 116, TrackTuningPresetMenuWidth = 300, TrackTuningPresetListHeight = 260,
        TrackTuningHeaderGap = 6, TrackTuningGroupHeaderFontSize = 11, TrackLeftColumnWidth = 220, TrackMidiBoxHeight = 22, TrackMidiFontSize = 11,
        TrackCapoBoardHeight = 115, TrackCapoCardBoardHeight = 95, TrackCapoBoardRadius = 6,
        TrackCapoBarShare = 96.0 / 443.0, TrackCapoBarRadius = 5, TrackCapoSelectionThickness = 2,
        TrackCapoNumberFontSize = 10, TrackCapoNumberTop = 2, TrackCapoLabelGap = 6, TrackCapoOffOpacity = 0.35, TrackCapoFieldHeight = 24, TrackCapoFretBoxWidth = 44, TrackCapoStringBoxWidth = 58,
        TrackCapoImageHeight = 1774.0, TrackCapoImageVisible = 1603.0, TrackCapoImageTop = 93.0, TrackCapoImageCentreX = 489.5, TrackCapoImageWidth = 887.0,
        TrackStringRowHeight = 24, TrackStringNumberWidth = 26, TrackStringSpeakerWidth = 26, TrackStringNoteBoxWidth = 64,
        TrackStringStepWidth = 24, TrackStringStepHeight = 20, TrackStringSpeakerIconSize = 14, TrackStringSpeakerStroke = 1;

    /// <summary>The arrow on the All -1 and All +1 buttons, and the Fretboard settings sliders.</summary>
    public const double TrackTuningArrowSize = 12, TrackTuningArrowStroke = 1.6, FretboardSliderWidth = 280, FretboardSliderHeight = 22;

    /// <summary>The track properties window insets: tuning card, capo card, MIDI card and string rows.</summary>
    public static readonly Thickness TrackTuningButtonPadding = new(6, 1), TrackTuningHeaderPartGap = new(0, 0, TrackTuningHeaderGap, 0),
        TrackTuningControlGap = new(0, 0, 0, 4), TrackTuningColumnGap = new(0, 0, 8, 0), TrackTuningPresetAllCountsGap = new(0, 6, 0, 6),
        TrackTuningPresetNoneInset = new(4, 6), TrackTuningGroupHeaderGap = new(4, 8, 0, 2), TrackMidiBoxPadding = new(4, 1),
        TrackMidiCellGap = new(0, 0, 6, 4), TrackCapoChipPadding = new(8, 2), TrackCapoChipGap = new(0, 0, 4, 0), TrackCapoFieldLabelGap = new(12, 0, 4, 0), TrackCapoTitleGap = new(0, 0, 10, 0), TrackCapoHintGap = new(0), TrackCapoStripGap = new(0, 6, 0, 0),
        TrackCapoStripPadding = new(8, 4), TrackCapoStripItemGap = new(0, 0, 12, 0), TrackCapoTickGap = new(0, 0, 4, 0),
        TrackStringRowsGap = new(0, 4, 0, 0), TrackStringNoteBoxMargin = new(6, 0, 0, 0), TrackStringNoteBoxPadding = new(4, 0),
        TrackStringStepButtonPadding = new(0), TrackCapoBorderThickness = new(1), TrackCapoTickPadding = new(0),
        TrackErrorGap = new(0, 0, 12, 0), TrackLeftColumnGap = new(0, 0, 10, 0), TrackColumnsInset = new(12, 8, 12, 0), TrackInstrumentCardGap = new(0, 0, 8, 6),
        TrackStringStepButtonGap = new(2, 0), TrackMidiLabelGap = new(0, 0, 0, 1);
    /// <summary>Sets the margin of a control from named metrics (the same on every side) and returns it, so a window builds its layout without a literal margin.</summary>
    public static T Spaced<T>(T control, double all) where T : Layoutable { control.Margin = new Thickness(all); return control; }

    /// <summary>Sets the margin of a control: horizontal and vertical.</summary>
    public static T Spaced<T>(T control, double horizontal, double vertical) where T : Layoutable { control.Margin = new Thickness(horizontal, vertical); return control; }

    /// <summary>Sets the margin of a control: left, top, right, bottom.</summary>
    public static T Spaced<T>(T control, double left, double top, double right, double bottom) where T : Layoutable { control.Margin = new Thickness(left, top, right, bottom); return control; }

    /// <summary>Sets the padding of a border: the same on every side.</summary>
    public static Border Padded(Border border, double all) { border.Padding = new Thickness(all); return border; }

    /// <summary>Sets the padding of a border: horizontal and vertical.</summary>
    public static Border Padded(Border border, double horizontal, double vertical) { border.Padding = new Thickness(horizontal, vertical); return border; }

    /// <summary>Gives a border an edge line of this width.</summary>
    public static Border Outlined(Border border, double width) { border.BorderThickness = new Thickness(width); return border; }

    /// <summary>Gives a footer action button the standard padding and minimum width.</summary>
    public static Button ActionButton(Button button) { button.Padding = ActionButtonPadding; button.MinWidth = DialogButtonMinWidth; return button; }

    /// <summary>File > Import > Audio to drum tab: the window width (both steps), the drop zone's height and corner, the waveform's height and
    /// width in the file row, the fact cards' corner, the preview's font size and its playhead width.</summary>
    public const double DrumsToTabWidth = 820, DrumsToTabImportWidth = 600, DrumsToTabDropHeight = 200, DrumsToTabCorner = 8, DrumsToTabWaveHeight = 34,
        DrumsToTabWaveWidth = 520, DrumsToTabFactValueSize = 18, DrumsToTabPreviewFontSize = 12, DrumsToTabPlayheadWidth = 2, DrumsToTabSelectWidth = 260,
        DrumsToTabBarSelectWidth = 70, DrumsToTabKindWidth = 96;

    /// <summary>Audio to drum tab: the gap under the file row and the facts, between fact cards, inside a fact card and the preview, between option
    /// cards, inside an option card, and above a choice row.</summary>
    public static readonly Thickness DrumsToTabRowGap = new(0, 0, 0, 10), DrumsToTabFactGap = new(0, 0, 8, 0), DrumsToTabFactInset = new(10, 6),
        DrumsToTabPreviewInset = new(10, 8), DrumsToTabOptionGap = new(0, 0, 0, 8), DrumsToTabOptionInset = new(12, 10), DrumsToTabChoiceGap = new(0, 12, 0, 4),
        DrumsToTabKindsGap = new(0, 2, 0, 14), DrumsToTabProgressGap = new(0, 6, 0, 2), DrumsToTabNameGap = new(0, 0, 12, 0), DrumsToTabHeadingGap = new(0, 0, 0, 4),
        DrumsToTabNoteGap = new(0, 6, 0, 0), DrumsToTabEdge = new(1);

    /// <summary>Where the playhead of the drum preview stands: that far from the left edge.</summary>
    public static Thickness DrumsToTabPlayheadAt(double x) => new(x, 0, 0, 0);

    /// <summary>The Import PDF prompt: its width, the file list's tallest height before it scrolls, the check box column, the Instrument and Lands on
    /// columns, the file icon, the chip and card corners, and the divider line.</summary>
    public const double PdfImportWidth = 880, PdfImportListMaxHeight = 440, PdfImportCheckWidth = 30, PdfImportInstrumentWidth = 220, PdfImportLandsWidth = 200,
        PdfImportIconSize = 16, PdfImportIconStroke = 1, PdfImportChipCornerSize = 9, PdfImportCardCornerSize = 6, PdfImportDividerHeight = 1;

    /// <summary>The Import PDF prompt: the gap under the Import into row, the column captions, inside and between the file cards, under a card's header,
    /// between track rows, beside a column, around a chip, the detail line under a name, and the icon's gap.</summary>
    public static readonly Thickness PdfImportIntoGap = new(0, 0, 0, 10), PdfImportRadioGap = new(14, 0, 0, 0), PdfImportCaptionGap = new(0, 10, 0, 4),
        PdfImportCardInset = new(10, 8), PdfImportCardGap = new(0, 0, 0, 8), PdfImportHeaderGap = new(0, 0, 0, 6), PdfImportRowGap = new(0, 6, 0, 0),
        PdfImportCellGap = new(0, 0, 10, 0), PdfImportChipPadding = new(8, 1), PdfImportChipGap = new(6, 0, 0, 0), PdfImportDetailGap = new(0, 2, 0, 0),
        PdfImportIconGap = new(0, 0, 8, 0), PdfImportDividerGap = new(0, 4, 0, 4), PdfImportCardOutline = new(1);

    public static readonly CornerRadius PdfImportChipCorner = new(PdfImportChipCornerSize), PdfImportCardCorner = new(PdfImportCardCornerSize);

    /// <summary>The Import MIDI question's tab options box: its corner, the caption column, how faded it is while MIDI tracks are chosen.</summary>
    public const double MidiImportOptionsCornerSize = 6, MidiImportCaptionWidth = 110, MidiImportOptionsOffOpacity = 0.45;

    /// <summary>The Import MIDI question's tab options box: the gap above it, its inset and outline, the gap between its two rows, between two choices
    /// of a row, and the hint indent under a choice.</summary>
    public static readonly Thickness MidiImportOptionsGap = new(0, 8, 0, 2), MidiImportOptionsInset = new(10, 8), MidiImportOptionsOutline = new(1),
        MidiImportRowGap = new(0, 8, 0, 0), MidiImportChoiceGap = new(0, 4, 0, 0), MidiImportHintIndent = new(22, 0, 0, 0);

    public static readonly CornerRadius MidiImportOptionsCorner = new(MidiImportOptionsCornerSize);
}
