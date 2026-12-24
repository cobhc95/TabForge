using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Models;
using TabForge.Platform.Theme;
using TabForge.Presenters;

namespace TabForge.Avalonia.Views;

/// <summary>
/// File > Export PDF: the tracks to print (left, with All, None and Only selected track), the output kind, what each staff shows and the page
/// size (middle), page 1 as it will print (right), and a footer with the summary, Cancel and Export…. Export closes with the
/// <see cref="ScorePdfExportChoice"/>, or shows "Choose at least one track" when nothing is checked; Cancel and Esc close with null.
/// Page 1, the page count and the layout line are worked out a moment after the last change (debounced), so a slider drag stays smooth.
/// Owns: the window's controls, layout and the redraw delay. Does not own: the texts, defaults and rules (<see cref="ScorePdfExportPresenter"/>),
/// the page layout and drawing (<see cref="ScorePdfExport.Preview"/>) or the export.
/// Tests: TabForge.Avalonia.Tests.ScorePdfExportWindowTests.
/// </summary>
public sealed class ScorePdfExportWindow : Window
{
    private readonly ScorePdfExportPresenter _presenter;
    private readonly Func<ScorePdfExportChoice, ScorePdfPreview>? _preview;
    private readonly List<CheckBox> _boxes = new();
    private readonly List<(ScorePdfOutput Output, RadioButton Radio, TextBlock Detail)> _outputs = new();
    private readonly Slider _size = new()
    {
        Name = "PdfExportSize", Minimum = ScorePdfExportPresenter.MinSize, Maximum = ScorePdfExportPresenter.MaxSize,
        SmallChange = ScorePdfExportPresenter.SizeStep, LargeChange = ScorePdfExportPresenter.SizeStep * 4,
        TickFrequency = ScorePdfExportPresenter.SizeStep, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _sizeValue = new() { Name = "PdfExportSizeValue", VerticalAlignment = VerticalAlignment.Center };
    // The text wraps: the window has a fixed width and the line is longer than the options column.
    private readonly CheckBox _attachSong = new() { Name = "PdfExportAttachSong", Content = new TextBlock { Text = ScorePdfExportPresenter.AttachSongText, TextWrapping = TextWrapping.Wrap } };
    private readonly TextBlock _layoutLine = new TextBlock { Name = "PdfExportLayout", TextWrapping = TextWrapping.Wrap, FontSize = ChromeMetrics.TextSmall }.UseMutedText();
    private readonly Image _page = new() { Name = "PdfExportPreview", Width = DialogMetrics.PdfPreviewWidth, Height = DialogMetrics.PdfPreviewHeight, Stretch = Stretch.Uniform };
    private readonly TextBlock _summary = new() { Name = "PdfExportSummary", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _message = new TextBlock { Name = "PdfExportMessage", IsVisible = false, TextWrapping = TextWrapping.Wrap }.Themed(TextBlock.ForegroundProperty, "Danger");
    private readonly DispatcherTimer _redraw = new() { Interval = TimeSpan.FromMilliseconds(DialogMetrics.PdfPreviewDelayMs) };
    private Bitmap? _shown;
    private int? _pages;
    private bool _syncing;

    /// <param name="preview">Lays the choice out and draws page 1 (null: no preview, the summary has no page count).</param>
    public ScorePdfExportWindow(ScorePdfExportPresenter presenter, Func<ScorePdfExportChoice, ScorePdfPreview>? preview = null)
    {
        _presenter = presenter;
        _preview = preview;
        Title = ScorePdfExportPresenter.Title;
        Width = DialogMetrics.PdfExportWidth; SizeToContent = SizeToContent.Height; CanResize = false; ShowInTaskbar = false;
        DialogMetrics.CentreOnOwner(this);
        this.UseWindowColours();
        FontSize = DialogMetrics.FontSize;

        var tracks = ToolWindowParts.Group(ScorePdfExportPresenter.TracksCaption, BuildTracks()).WithMargin(DialogMetrics.PdfExportColumnGap);
        var options = new StackPanel { Children = { ToolWindowParts.Group(ScorePdfExportPresenter.OutputCaption, BuildOutputs()), BuildShow(), BuildSize(), BuildAttachSong() } }
            .WithMargin(DialogMetrics.PdfExportColumnGap);
        var page = ToolWindowParts.Group(ScorePdfExportPresenter.PreviewCaption, new Border { Child = _page, HorizontalAlignment = HorizontalAlignment.Center });
        Grid.SetColumn(options, 1);
        Grid.SetColumn(page, 2);
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto"), Children = { tracks, options, page } };

        var cancel = DialogButtons.Cancel(ScorePdfExportPresenter.CancelButton);
        cancel.Click += (_, _) => Close(null);
        var export = DialogButtons.Action(ScorePdfExportPresenter.ExportButton, primary: true, name: "PdfExportButton");
        export.Click += (_, _) => Export();
        var buttons = DialogButtons.Row(cancel, export);
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Children = { buttons, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _summary, _message } } } }
            .WithMargin(DialogMetrics.FooterGap);
        Content = DialogMetrics.Inset(new StackPanel { Children = { columns, footer } });

        _redraw.Tick += (_, _) => RedrawPreview();
        Closed += (_, _) => { _redraw.Stop(); _page.Source = null; _shown?.Dispose(); };
        Refresh();
        if (_preview is not null) _redraw.Start();   // page 1 is drawn just after the window opens, not before it shows
    }

    /// <summary>The track rows' check boxes in song order (tests read them).</summary>
    internal IReadOnlyList<CheckBox> TrackBoxes => _boxes;

    internal TextBlock Summary => _summary;

    internal TextBlock Message => _message;

    internal Slider SizeSlider => _size;

    /// <summary>Page 1 as last drawn (null before the first draw or without a preview).</summary>
    internal Bitmap? PreviewImage => _shown;

    /// <summary>Export…: closes with the choice, or shows why it cannot.</summary>
    internal void Export()
    {
        if (_presenter.Problem is { } problem)
        {
            ShowMessage(problem);
            return;
        }
        Close(_presenter.Choice());
    }

    /// <summary>Lays the choice out and draws page 1 now (the redraw delay's end; tests call it to skip the wait).</summary>
    internal void RedrawPreview()
    {
        _redraw.Stop();
        if (_preview is null) return;
        var preview = _preview(_presenter.Choice());
        _page.Source = preview.FirstPage;
        _shown?.Dispose();
        _shown = preview.FirstPage;
        _pages = preview.Pages;
        _layoutLine.Text = preview.Pages > 0 ? ScorePdfExportPresenter.LayoutLine(preview.SystemsOnFirstPage, preview.BarsPerLine) : "";
        _summary.Text = _presenter.Summary(_pages);
        if (preview.Problem is { } problem) ShowMessage(problem);
    }

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
    }

    private StackPanel BuildTracks()
    {
        var list = new StackPanel();
        foreach (var row in _presenter.Rows)
        {
            var label = new TextBlock { Text = row.Enabled ? row.Name : $"{row.Name} ({ScorePdfExportPresenter.NoNotation})", TextTrimming = TextTrimming.CharacterEllipsis };
            var box = new CheckBox { Content = label, IsEnabled = row.Enabled }.WithMargin(DialogMetrics.MixRowGap);
            var index = row.TrackIndex;
            box.IsCheckedChanged += (_, _) => { if (!_syncing) Change(() => _presenter.SetChecked(index, box.IsChecked == true)); };
            _boxes.Add(box);
            list.Children.Add(box);
        }
        var links = new WrapPanel { Children =
        {
            Link(ScorePdfExportPresenter.AllLink, _presenter.CheckAll),
            Link(ScorePdfExportPresenter.NoneLink, _presenter.CheckNone),
            Link(ScorePdfExportPresenter.OnlySelectedLink, _presenter.CheckOnlySelected),
        } };
        return new StackPanel { Children = { new ScrollViewer { MaxHeight = DialogMetrics.PdfExportListMaxHeight, Content = list }, links } };
    }

    private StackPanel BuildOutputs()
    {
        var panel = new StackPanel();
        foreach (var output in ScorePdfExportPresenter.Outputs)
        {
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = ChromeMetrics.TextSmall }.UseMutedText();
            var radio = new RadioButton
            {
                GroupName = "PdfExportOutput",
                Content = new StackPanel { Children = { new TextBlock { Text = ScorePdfExportPresenter.OutputTitle(output), TextWrapping = TextWrapping.Wrap }, detail } },
            }.WithMargin(DialogMetrics.PdfExportOptionGap);
            radio.IsCheckedChanged += (_, _) => { if (!_syncing && radio.IsChecked == true) Change(() => _presenter.ChooseOutput(output)); };
            _outputs.Add((output, radio, detail));
            panel.Children.Add(radio);
        }
        return panel;
    }

    private Border BuildShow()
    {
        var show = new ComboBox { ItemsSource = ScorePdfExportPresenter.ShowNames, SelectedIndex = (int)_presenter.Show, HorizontalAlignment = HorizontalAlignment.Stretch };
        show.SelectionChanged += (_, _) => { if (show.SelectedIndex >= 0) Change(() => _presenter.Show = (NotationMode)show.SelectedIndex); };
        return ToolWindowParts.Group(ScorePdfExportPresenter.ShowCaption, show).WithMargin(DialogMetrics.PdfExportShowGap);
    }

    /// <summary>The Size row: a small A, the slider, a large A and the value; the presets under it; the systems and bars line under those.</summary>
    private Border BuildSize()
    {
        _size.Value = _presenter.Size;
        _size.ValueChanged += (_, _) => { if (!_syncing) Change(() => _presenter.Size = (int)Math.Round(_size.Value)); };
        AvaloniaSliderReset.OnDoubleTap(_size, ScorePdfExportPresenter.DefaultSize);
        SliderNumberEntry.Attach(_sizeValue, _size, v => ScorePdfExportPresenter.SizeText((int)Math.Round(v)));
        var small = new TextBlock { Text = "A", FontSize = DialogMetrics.PdfSizeGlyphSmall, VerticalAlignment = VerticalAlignment.Center }.WithMargin(DialogMetrics.PdfExportColumnGap);
        var large = new TextBlock { Text = "A", FontSize = DialogMetrics.PdfSizeGlyphLarge, VerticalAlignment = VerticalAlignment.Center }.WithMargin(DialogMetrics.PdfExportColumnGap);
        DockPanel.SetDock(small, Dock.Left);
        DockPanel.SetDock(_sizeValue, Dock.Right);
        DockPanel.SetDock(large, Dock.Right);
        var row = new DockPanel { Children = { small, _sizeValue, large, _size } };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = DialogMetrics.FooterButtonSpacing };
        foreach (var (name, size) in ScorePdfExportPresenter.SizePresets)
        {
            var preset = DialogButtons.Action(name, name: "PdfSize" + name);
            preset.Click += (_, _) => Change(() => _presenter.Size = size);
            presets.Children.Add(preset);
        }
        var content = new StackPanel { Children = { row, presets, _layoutLine.WithMargin(DialogMetrics.PdfExportOptionGap) } };
        return ToolWindowParts.Group(ScorePdfExportPresenter.SizeCaption, content).WithMargin(DialogMetrics.PdfExportShowGap);
    }

    /// <summary>The "Include the song" check box under Size (no preview change: the attachment is not drawn).</summary>
    private CheckBox BuildAttachSong()
    {
        _attachSong.IsChecked = _presenter.AttachSong;
        ToolTip.SetTip(_attachSong, ScorePdfExportPresenter.AttachSongHint);
        _attachSong.IsCheckedChanged += (_, _) => { if (!_syncing) _presenter.AttachSong = _attachSong.IsChecked == true; };
        return _attachSong.WithMargin(DialogMetrics.PdfExportShowGap);
    }

    /// <summary>Text that acts as a link: accent coloured, and <paramref name="click"/> on a left press.</summary>
    private TextBlock Link(string text, Action click)
    {
        var link = new TextBlock { Text = text }.Themed(TextBlock.ForegroundProperty, "Accent").WithMargin(DialogMetrics.PdfExportLinkGap);
        link.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(link).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            Change(click);
        };
        return link;
    }

    /// <summary>Applies a change, shows it, and restarts the redraw delay: page 1 is drawn once the changes stop.</summary>
    private void Change(Action change)
    {
        change();
        Refresh();
        _redraw.Stop();
        if (_preview is not null) _redraw.Start();
    }

    /// <summary>Shows the presenter's state: the checks, the output, the per-track example, the size, the summary; a checked track clears the message.</summary>
    private void Refresh()
    {
        _syncing = true;
        for (var i = 0; i < _boxes.Count; i++) _boxes[i].IsChecked = _presenter.IsChecked(i);
        foreach (var (output, radio, detail) in _outputs)
        {
            radio.IsChecked = _presenter.Output == output;
            detail.Text = _presenter.OutputDetail(output);
        }
        _size.Value = _presenter.Size;
        _syncing = false;
        _sizeValue.Text = ScorePdfExportPresenter.SizeText(_presenter.Size);
        _summary.Text = _presenter.Summary(_pages);
        if (_presenter.Problem is null) _message.IsVisible = false;
    }
}
