using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Platform.Theme;
using TabForge.Presenters;

namespace TabForge.Avalonia.Views;

/// <summary>
/// File > Import > PDF or picture: one prompt for every file read. The heading and the "n PDFs read · m tracks found" line; "Import into" (a new
/// song, or the open song when one with content is open); the column captions; one bordered card per file (icon, name, chips for pages, how it was
/// read and the bars to check; for a PDF whose TabForge song was used, a line saying so and "Read the printed pages instead") with a row per
/// track found: the import check box, the editable name over its strings · tuning · bars line, the sound and where it lands. The footer has
/// "+ Add PDFs…" on the left, Cancel and "Import k tracks" on the right. Import closes with the <see cref="PdfImportPlan"/>; Cancel, Esc and
/// close give null. While Add PDFs… or the printed pages read, Import is off and Cancel or Esc stop that read (the window stays); closing the
/// window stops it too.
/// Owns: the window's controls and reading them back. Does not own: the texts and rules (<see cref="PdfImportPromptPresenter"/>), reading the
/// files (the caller's add function) or building the song (PdfImportMerge).
/// Tests: TabForge.Avalonia.Tests.PdfImportPromptTests.
/// </summary>
public sealed class PdfImportPromptWindow : Window
{
    private const string Columns = "Auto,*,Auto,Auto";

    private readonly PdfImportPromptPresenter _presenter;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PdfImportSource>>>? _addFiles;
    private readonly Func<string, CancellationToken, Task<PdfImportSource?>>? _readPages;
    private CancellationTokenSource? _adding;
    private readonly TextBlock _subtitle;
    private readonly StackPanel _cards = new() { Name = "PdfImportCards" };
    private readonly Button _import;
    private readonly Button _add;
    private readonly RadioButton _newSong;
    private readonly RadioButton _openSong;
    private readonly List<(PdfImportRow Row, CheckBox Box, ComboBox Instrument, ComboBox Lands)> _rows = new();
    private bool _syncing;

    /// <summary>The plan the window closed with; null on Cancel / Esc / close.</summary>
    public PdfImportPlan? Plan { get; private set; }

    /// <param name="addFiles">Asks for more files and reads them (Add PDFs…), stopping when the token is cancelled; null hides the button.</param>
    /// <param name="readPages">Reads a file again from its printed pages, ignoring the TabForge song it carries (null when it could not be read);
    /// null hides "Read the printed pages instead".</param>
    public PdfImportPromptWindow(PdfImportPromptPresenter presenter, Func<CancellationToken, Task<IReadOnlyList<PdfImportSource>>>? addFiles = null,
        Func<string, CancellationToken, Task<PdfImportSource?>>? readPages = null)
    {
        _presenter = presenter;
        _addFiles = addFiles;
        _readPages = readPages;
        PromptChrome.Setup(this, PdfImportPromptPresenter.Title, DialogMetrics.PdfImportWidth);

        _subtitle = PromptChrome.Muted("PdfImportSubtitle", presenter.Subtitle);
        var body = PromptChrome.Column(PdfImportPromptPresenter.Title, _subtitle);

        _newSong = new RadioButton { Name = "PdfImportNewSong", GroupName = "PdfImportInto", Content = PdfImportPromptPresenter.NewSongText, IsChecked = true };
        _openSong = new RadioButton
        {
            Name = "PdfImportOpenSong", GroupName = "PdfImportInto", IsEnabled = presenter.CanImportIntoOpenSong,
            Content = presenter.CanImportIntoOpenSong ? presenter.OpenSongText : "The open song",
        }.WithMargin(DialogMetrics.PdfImportRadioGap);
        _openSong.IsCheckedChanged += (_, _) => { if (!_syncing) Change(() => presenter.SetInto(_openSong.IsChecked == true)); };
        var intoLabel = new TextBlock { Text = PdfImportPromptPresenter.IntoCaption, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
            .WithMargin(DialogMetrics.PdfImportCellGap);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { intoLabel, _newSong, _openSong } }.WithMargin(DialogMetrics.PdfImportIntoGap));
        body.Children.Add(Divider());
        body.Children.Add(Captions());
        body.Children.Add(new ScrollViewer { MaxHeight = DialogMetrics.PdfImportListMaxHeight, Content = _cards });

        _add = DialogButtons.Action(PdfImportPromptPresenter.AddText, name: "PdfImportAddButton");
        _add.IsVisible = addFiles is not null;
        _add.Click += async (_, _) => await AddFiles();
        var cancel = DialogButtons.Cancel(PdfImportPromptPresenter.CancelText);
        cancel.Click += (_, _) => { if (!StopAdding()) Close(); };
        _import = DialogButtons.Action(presenter.ImportText, primary: true, name: "PdfImportButton");
        _import.Click += (_, _) => Import();
        var right = DialogButtons.Row(cancel, _import);
        Grid.SetColumn(right, 1);
        body.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _add, right } }.WithMargin(DialogMetrics.FooterGap));
        Content = body;

        BuildCards();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (!StopAdding()) Close();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Closing += (_, _) => StopAdding();
    }

    /// <summary>Shows the prompt over <paramref name="owner"/>; null when the person cancelled.</summary>
    public static Task<PdfImportPlan?> AskAsync(Window? owner, PdfImportPromptPresenter presenter, Func<CancellationToken, Task<IReadOnlyList<PdfImportSource>>>? addFiles,
        Func<string, CancellationToken, Task<PdfImportSource?>>? readPages = null) =>
        DialogLauncher.AskFrom<PdfImportPromptWindow, PdfImportPlan?>(owner, () => new PdfImportPromptWindow(presenter, addFiles, readPages), window => window.Plan);

    /// <summary>The track rows' controls in row order (tests read them).</summary>
    internal IReadOnlyList<(PdfImportRow Row, CheckBox Box, ComboBox Instrument, ComboBox Lands)> RowControls => _rows;

    internal Button ImportButton => _import;

    internal RadioButton OpenSongRadio => _openSong;

    /// <summary>Import: closes with the plan (nothing to import keeps the window open; the button is off then).</summary>
    internal void Import()
    {
        if (_adding is not null || _presenter.ImportCount == 0) return;   // files still being read would be left out of the plan
        Plan = _presenter.Plan();
        Close();
    }

    /// <summary>Add PDFs…: reads more files into the prompt. Import is off meanwhile, so no file being read is left out of the plan.</summary>
    internal Task AddFiles() => _addFiles is not { } addFiles ? Task.CompletedTask : Reading(async token =>
    {
        var added = await addFiles(token);
        if (added.Count == 0 || token.IsCancellationRequested) return;
        _presenter.Add(added);
        BuildCards();
    });

    /// <summary>"Read the printed pages instead": reads file <paramref name="file"/> again from its pages and shows it in place of the song it carried
    /// (a file that cannot be read so keeps that song).</summary>
    internal Task ReadPages(int file) => _readPages is not { } readPages ? Task.CompletedTask : Reading(async token =>
    {
        var read = await readPages(_presenter.Sources[file].Path, token);
        if (read is null || token.IsCancellationRequested) return;
        _presenter.Replace(file, read);
        BuildCards();
    });

    /// <summary>Runs one read into the prompt (Add PDFs…, the printed pages) with Import and the read buttons off, so no file being read is left out
    /// of the plan; Cancel and Esc stop it.</summary>
    private async Task Reading(Func<CancellationToken, Task> read)
    {
        if (_adding is not null) return;
        using var adding = _adding = new CancellationTokenSource();
        _add.IsEnabled = false;
        _import.IsEnabled = false;
        foreach (var button in _cards.GetLogicalDescendants().OfType<Button>()) button.IsEnabled = false;
        try { await read(adding.Token); }
        finally
        {
            _adding = null;
            _add.IsEnabled = true;
            _import.IsEnabled = _presenter.ImportCount > 0;
            foreach (var button in _cards.GetLogicalDescendants().OfType<Button>()) button.IsEnabled = true;
        }
    }

    /// <summary>Stops a running Add PDFs… read; false when none was running.</summary>
    private bool StopAdding()
    {
        if (_adding is not { } adding) return false;
        adding.Cancel();
        return true;
    }

    private static Border Divider() =>
        new Border { Height = DialogMetrics.PdfImportDividerHeight }.Themed(Border.BackgroundProperty, "BorderSoftBrush").WithMargin(DialogMetrics.PdfImportDividerGap);

    /// <summary>The column captions over the cards: none over the check boxes, then Track found, Instrument (sound) and Lands on.</summary>
    private static Grid Captions()
    {
        var grid = RowGrid();
        AddCell(grid, Caption(PdfImportPromptPresenter.TrackCaption), 1);
        AddCell(grid, Caption(PdfImportPromptPresenter.InstrumentCaption), 2);
        AddCell(grid, Caption(PdfImportPromptPresenter.LandsOnCaption), 3);
        // The cards are inset by their padding and outline: the captions are too, so each one sits over its column.
        var inset = new Border { BorderThickness = DialogMetrics.PdfImportCardOutline, Child = grid }.WithPadding(DialogMetrics.PdfImportCardInset);
        return new Grid { Children = { inset } }.WithMargin(DialogMetrics.PdfImportCaptionGap);
    }

    private static TextBlock Caption(string text) =>
        new TextBlock { Text = text, FontSize = ChromeMetrics.TextSmall, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }.UseMutedText();

    private static Grid RowGrid() => new()
    {
        ColumnDefinitions = new ColumnDefinitions(Columns)
        {
            [0] = { Width = new GridLength(DialogMetrics.PdfImportCheckWidth) },
            [2] = { Width = new GridLength(DialogMetrics.PdfImportInstrumentWidth) },
            [3] = { Width = new GridLength(DialogMetrics.PdfImportLandsWidth) },
        },
    };

    private static void AddCell(Grid grid, Control cell, int column)
    {
        Grid.SetColumn(cell, column);
        if (column is 1 or 2) cell.WithMargin(DialogMetrics.PdfImportCellGap);
        grid.Children.Add(cell);
    }

    /// <summary>(Re)builds every file card and its rows from the presenter, then shows the counts and choices.</summary>
    private void BuildCards()
    {
        _cards.Children.Clear();
        _rows.Clear();
        for (var f = 0; f < _presenter.Sources.Count; f++)
        {
            var card = new StackPanel { Children = { CardHeader(_presenter.Sources[f]) } };
            if (PdfImportPromptPresenter.UsedAttachedSong(_presenter.Sources[f])) card.Children.Add(AttachedNotice(f));
            card.Children.Add(Divider());
            foreach (var row in _presenter.Rows.Where(r => r.File == f)) card.Children.Add(TrackRow(row));
            var border = new Border
            {
                Name = "PdfImportCard" + f, Child = card, BorderThickness = DialogMetrics.PdfImportCardOutline, CornerRadius = DialogMetrics.PdfImportCardCorner,
            }.WithPadding(DialogMetrics.PdfImportCardInset).Themed(Border.BorderBrushProperty, "BorderSoftBrush").WithMargin(DialogMetrics.PdfImportCardGap);
            _cards.Children.Add(border);
        }
        Refresh();
    }

    /// <summary>The card's header line: the file icon, the file name (medium weight) and its chips.</summary>
    private static StackPanel CardHeader(PdfImportSource source)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(IconGeometry.FilePage), Stretch = Stretch.Uniform, Width = DialogMetrics.PdfImportIconSize, Height = DialogMetrics.PdfImportIconSize,
            StrokeThickness = DialogMetrics.PdfImportIconStroke, VerticalAlignment = VerticalAlignment.Center,
        }.Themed(Shape.StrokeProperty, "TextMuted").WithMargin(DialogMetrics.PdfImportIconGap);
        var name = new TextBlock
        {
            Text = System.IO.Path.GetFileName(source.Path), FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(name, source.Path);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, name } }.WithMargin(DialogMetrics.PdfImportHeaderGap);
        foreach (var (text, warning) in PdfImportPromptPresenter.Chips(source)) header.Children.Add(Chip(text, warning));
        return header;
    }

    /// <summary>The line under the header of a PDF whose TabForge song was used: it says so, with "Read the printed pages instead" beside it.</summary>
    private Grid AttachedNotice(int file)
    {
        var text = PromptChrome.Muted("PdfImportAttachedNotice" + file, PdfImportPromptPresenter.AttachedNotice).WithMargin(DialogMetrics.PdfImportCellGap);
        text.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { text } }.WithMargin(DialogMetrics.PdfImportHeaderGap);
        if (_readPages is null) return grid;
        var read = DialogButtons.Action(PdfImportPromptPresenter.ReadPagesText, name: "PdfImportReadPages" + file);
        read.Click += async (_, _) => await ReadPages(file);
        Grid.SetColumn(read, 1);
        grid.Children.Add(read);
        return grid;
    }

    private static Border Chip(string text, bool warning)
    {
        var label = new TextBlock { Text = text, FontSize = ChromeMetrics.TextSmall, VerticalAlignment = VerticalAlignment.Center };
        if (warning) label.Themed(TextBlock.ForegroundProperty, "Warning"); else label.UseMutedText();
        return new Border
        {
            Child = label, CornerRadius = DialogMetrics.PdfImportChipCorner, BorderThickness = DialogMetrics.PdfImportCardOutline,
            VerticalAlignment = VerticalAlignment.Center,
        }.WithPadding(DialogMetrics.PdfImportChipPadding).Themed(Border.BorderBrushProperty, warning ? "Warning" : "BorderSoftBrush").WithMargin(DialogMetrics.PdfImportChipGap);
    }

    /// <summary>One track row: the check box, the name box over its detail line, the sound and where it lands.</summary>
    private Grid TrackRow(PdfImportRow row)
    {
        var grid = RowGrid().WithMargin(DialogMetrics.PdfImportRowGap);
        var box = new CheckBox { IsChecked = row.Checked, IsEnabled = !row.NotationOnly, VerticalAlignment = VerticalAlignment.Top };
        AutomationName(box, row.Name);
        box.IsCheckedChanged += (_, _) => { if (!_syncing) Change(() => _presenter.SetChecked(row, box.IsChecked == true)); };
        AddCell(grid, box, 0);

        var name = new TextBox { Text = row.Name, IsEnabled = !row.NotationOnly, HorizontalAlignment = HorizontalAlignment.Stretch };
        name.TextChanged += (_, _) => row.Name = name.Text ?? "";
        var detail = new TextBlock { Text = row.Detail, FontSize = ChromeMetrics.TextSmall, TextTrimming = TextTrimming.CharacterEllipsis }
            .UseMutedText().WithMargin(DialogMetrics.PdfImportDetailGap);
        ToolTip.SetTip(detail, row.Detail);
        AddCell(grid, new StackPanel { Children = { name, detail } }, 1);

        var instrument = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top, MaxDropDownHeight = DialogMetrics.PdfImportListMaxHeight };
        if (row.NotationOnly) { instrument.ItemsSource = new[] { PdfImportPromptPresenter.NoneText }; instrument.SelectedIndex = 0; instrument.IsEnabled = false; }
        else
        {
            instrument.ItemsSource = InstrumentItems(row);
            instrument.SelectedIndex = row.Instrument;
            instrument.SelectionChanged += (_, _) =>
            {
                if (_syncing || instrument.SelectedIndex < 0) return;
                _presenter.SetInstrument(row, instrument.SelectedIndex);
                if (instrument.SelectedIndex != row.Instrument) { _syncing = true; instrument.SelectedIndex = row.Instrument; _syncing = false; }
            };
        }
        AddCell(grid, instrument, 2);

        var lands = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top };
        lands.SelectionChanged += (_, _) =>
        {
            if (_syncing || lands.SelectedItem is not ComboBoxItem { Tag: PdfImportLandingOption option }) return;
            Change(() => _presenter.SetLanding(row, option.Landing));
        };
        AddCell(grid, lands, 3);
        _rows.Add((row, box, instrument, lands));
        return grid;
    }

    /// <summary>The instrument list for a row: family headings muted and not choosable; sounds the track cannot take (the kit for a fretted track,
    /// a program for a drum track) shown but off.</summary>
    private List<ComboBoxItem> InstrumentItems(PdfImportRow row) =>
        PdfImportPromptPresenter.Instruments.Select((entry, i) =>
        {
            var item = new ComboBoxItem { Content = entry.Label, IsEnabled = _presenter.IsAllowed(row, i) };
            if (entry.Heading) { item.FontWeight = FontWeight.SemiBold; item.Themed(ComboBoxItem.ForegroundProperty, "TextMuted"); }
            return item;
        }).ToList();

    private static void AutomationName(Control control, string name) => global::Avalonia.Automation.AutomationProperties.SetName(control, name);

    private void Change(Action change)
    {
        change();
        Refresh();
    }

    /// <summary>Shows the presenter's state: the Import into choice, each row's check and landing options, and the Import button.</summary>
    private void Refresh()
    {
        _syncing = true;
        _subtitle.Text = _presenter.Subtitle;
        _newSong.IsChecked = !_presenter.IntoOpenSong;
        _openSong.IsChecked = _presenter.IntoOpenSong;
        foreach (var (row, box, _, lands) in _rows)
        {
            box.IsChecked = row.Checked;
            var options = _presenter.LandingOptions(row);
            if (options.Count == 0)
            {
                lands.ItemsSource = new[] { new ComboBoxItem { Content = PdfImportPromptPresenter.SkippedText } };
                lands.SelectedIndex = 0;
                lands.IsEnabled = false;
                continue;
            }
            var landing = _presenter.Landing(row);
            lands.ItemsSource = options.Select(o => new ComboBoxItem { Content = o.Text, Tag = o }).ToList();
            lands.SelectedIndex = options.ToList().FindIndex(o => o.Landing == landing);
            lands.IsEnabled = true;
        }
        _import.Content = _presenter.ImportText;
        _import.IsEnabled = _presenter.ImportCount > 0;
        _syncing = false;
    }
}
