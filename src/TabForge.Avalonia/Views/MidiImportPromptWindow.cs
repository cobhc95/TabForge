using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Presenters;
using TabForge.Services.Midi;

namespace TabForge.Avalonia.Views;

/// <summary>
/// The "Import MIDI" question: the file name, its track count, two radio cards (tab and notation tracks / MIDI tracks, the one that suits the file picked first),
/// under the tab card an inset box with the "Strings and frets" and "Tuning" rows (disabled while MIDI tracks are chosen), "Remember my choice", Cancel
/// and Import. Enter imports, Esc cancels. <see cref="Answer"/> stays null on cancel.
/// Owns: the window's controls and reading them back. Does not own: the words (MidiImportPromptPresenter), the conversion or the stored settings.
/// Tests: TabForge.Avalonia.Tests.MidiImportChoiceTests, TabForge.Avalonia.Tests.MidiImportOptionsTests.
/// </summary>
public sealed class MidiImportPromptWindow : Window
{
    private readonly RadioCard _tab;
    private readonly RadioCard _midi;
    private readonly CheckBox _remember;
    private readonly RadioButton _playable;
    private readonly RadioButton _detect;

    /// <summary>The answer the window closed with; null on Cancel / Esc / close.</summary>
    public MidiImportAnswer? Answer { get; private set; }

    /// <param name="fingering">The "Strings and frets" choice picked at first (the stored one; the playable fingering by default).</param>
    /// <param name="tuning">The "Tuning" choice picked at first (the stored one; detected from the notes by default).</param>
    public MidiImportPromptWindow(string path, MidiImportPreview preview, MidiFingering fingering = MidiImportPromptPresenter.DefaultFingering,
        MidiTuning tuning = MidiImportPromptPresenter.DefaultTuning)
    {
        PromptChrome.Setup(this, MidiImportPromptPresenter.Title, DialogMetrics.SectionAudioWidth);

        var body = PromptChrome.Column(MidiImportPromptPresenter.Title, PromptChrome.Muted("FileText", MidiImportPromptPresenter.FileLine(path)));
        body.Children.Add(PromptChrome.Muted("TracksText", MidiImportPromptPresenter.TracksLine(preview.TrackCount)));
        var group = new RadioCardGroup("MidiImportChoice");
        var tabFirst = MidiImportPromptPresenter.DefaultMode(preview) == MidiImportMode.Tab;
        _playable = Choice("Playable", "MidiFingering", MidiImportPromptPresenter.PlayableText, fingering == MidiFingering.Engine);
        var lowest = Choice("Lowest", "MidiFingering", MidiImportPromptPresenter.LowestText, fingering != MidiFingering.Engine);
        _detect = Choice("Detect", "MidiTuning", MidiImportPromptPresenter.DetectText, tuning == MidiTuning.Detect);
        var standard = Choice("Standard", "MidiTuning", MidiImportPromptPresenter.StandardText, tuning != MidiTuning.Detect);
        var options = new Grid { ColumnDefinitions = new ColumnDefinitions($"{DialogMetrics.MidiImportCaptionWidth},*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        AddRow(options, 0, "StringsCaption", MidiImportPromptPresenter.StringsCaption,
            _playable, Hint("PlayableHint", MidiImportPromptPresenter.PlayableHint), lowest, Hint("LowestHint", MidiImportPromptPresenter.LowestHint));
        AddRow(options, 1, "TuningCaption", MidiImportPromptPresenter.TuningCaption,
            _detect, Hint("DetectHint", MidiImportPromptPresenter.DetectHint), standard);
        var box = new Border
        {
            Name = "MidiOptionsBox", Child = options, BorderThickness = DialogMetrics.MidiImportOptionsOutline, CornerRadius = DialogMetrics.MidiImportOptionsCorner,
        }.WithPadding(DialogMetrics.MidiImportOptionsInset).Themed(Border.BorderBrushProperty, "BorderSoftBrush").Themed(Border.BackgroundProperty, "PanelBackground");
        var inset = new Panel { Children = { box.WithMargin(DialogMetrics.MidiImportOptionsGap) } };   // the card indents the panel; the box keeps its own gap
        box.AddHandler(KeyDownEvent, (_, e) => StepWithin(e, _playable, lowest, _detect, standard), RoutingStrategies.Bubble);

        _tab = new RadioCard(group, "Tab", MidiImportPromptPresenter.TabTitle, MidiImportPromptPresenter.TabHint, selected: tabFirst, preview: inset);
        _midi = new RadioCard(group, "Midi", MidiImportPromptPresenter.MidiTitle, MidiImportPromptPresenter.MidiHint, selected: !tabFirst);
        void Follow()
        {
            box.IsEnabled = MidiImportPromptPresenter.OptionsEnabled(_tab.IsSelected ? MidiImportMode.Tab : MidiImportMode.Midi);
            box.Opacity = box.IsEnabled ? 1 : DialogMetrics.MidiImportOptionsOffOpacity;
        }
        _tab.Radio.IsCheckedChanged += (_, _) => Follow();
        _midi.Radio.IsCheckedChanged += (_, _) => Follow();
        Follow();
        body.Children.Add(_tab);
        body.Children.Add(_midi);

        _remember = new CheckBox { Name = "RememberBox", Content = MidiImportPromptPresenter.RememberText };
        var hint = PromptChrome.Muted("RememberHint", MidiImportPromptPresenter.RememberHint);
        var cancel = PromptChrome.Action("CancelButton", MidiImportPromptPresenter.CancelText, primary: false, isCancel: true);
        cancel.Click += (_, _) => Close();
        var import = PromptChrome.Action("ImportButton", MidiImportPromptPresenter.ImportText, primary: true);
        import.Click += (_, _) => Import();
        body.Children.Add(PromptChrome.Footer(_remember, hint, cancel, import));
        Content = body;

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.Source is Button focused && !ReferenceEquals(focused, import)) return;   // Enter on Cancel is Cancel: the button takes it
            if (e.Key == Key.Enter) Import();
            else if (e.Key == Key.Escape) Close();
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => (tabFirst ? _tab : _midi).Focus();
    }

    /// <summary>Shows the question over <paramref name="owner"/>; null when the person cancelled the import.</summary>
    public static async Task<MidiImportAnswer?> AskAsync(Window? owner, string path, MidiImportPreview preview,
        MidiFingering fingering = MidiImportPromptPresenter.DefaultFingering, MidiTuning tuning = MidiImportPromptPresenter.DefaultTuning) =>
        await DialogLauncher.AskFrom<MidiImportPromptWindow, MidiImportAnswer?>(owner, () => new MidiImportPromptWindow(path, preview, fingering, tuning), window => window.Answer);

    private void Import()
    {
        Answer = new MidiImportAnswer(_tab.IsSelected ? MidiImportMode.Tab : MidiImportMode.Midi, _remember.IsChecked == true,
            _playable.IsChecked == true ? MidiFingering.Engine : MidiFingering.LowestFret, _detect.IsChecked == true ? MidiTuning.Detect : MidiTuning.Standard);
        Close();
    }

    private static RadioButton Choice(string name, string group, string text, bool selected) =>
        new() { Name = name + "Radio", Content = text, GroupName = group, IsChecked = selected };

    private static TextBlock Hint(string name, string text) =>
        new TextBlock { Name = name, Text = text, TextWrapping = TextWrapping.Wrap, FontSize = DialogMetrics.MediaSmallText }.UseMutedText().WithMargin(DialogMetrics.MidiImportHintIndent);

    // One row of the options box: its caption on the left, its choices (each with its hint under it) on the right.
    private static void AddRow(Grid grid, int row, string name, string caption, params Control[] choices)
    {
        var label = new TextBlock { Name = name, Text = caption, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }
            .WithMargin(row == 0 ? DialogMetrics.MidiImportChoiceGap : DialogMetrics.MidiImportRowGap);
        var stack = new StackPanel().WithMargin(row == 0 ? default : DialogMetrics.MidiImportRowGap);
        foreach (var choice in choices) stack.Children.Add(choice is RadioButton && stack.Children.Count > 0 ? choice.WithMargin(DialogMetrics.MidiImportChoiceGap) : choice);
        Grid.SetRow(label, row);
        Grid.SetRow(stack, row);
        Grid.SetColumn(stack, 1);
        grid.Children.Add(label);
        grid.Children.Add(stack);
    }

    // The arrow keys inside the box move between the choices of one row (not to the other card); the rows are pairs.
    private static void StepWithin(KeyEventArgs e, params RadioButton[] radios)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right) || e.Source is not RadioButton from) return;
        var index = System.Array.IndexOf(radios, from);
        if (index < 0) return;
        var next = radios[index ^ 1];
        next.IsChecked = true;
        next.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }
}
