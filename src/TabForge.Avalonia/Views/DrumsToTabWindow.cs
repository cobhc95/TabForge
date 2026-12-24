using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Features.DrumsToTab;
using TabForge.Models;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace TabForge.Avalonia.Views;

/// <summary>What File > Import > Audio to drum tab closed with: the transcription and how it lands.</summary>
public sealed record DrumsToTabResult(DrumTranscription Found, DrumImportOptions Options);

/// <summary>
/// File > Import > Audio to drum tab, two steps in one window. First: a drop zone ("Drop an audio file here", Browse…); a dropped or chosen
/// recording shows as a file row (name, length, loudness outline) over the analysis stage and a bar; then the facts (tempo, time signature,
/// grid, hits in bars), the first two bars as text tab with Listen, and the legend. Import… goes to the second step: how the notes land
/// (match the song to the recording's tempo, or notes only), which track (a new drum track or a drum track of the song, its bars replaced)
/// and the start bar; Back returns, Import closes with a <see cref="DrumsToTabResult"/>. Cancel, Esc and close give null and stop a running
/// analysis.
/// Owns: the window's controls and reading them back.
/// Does not own: the analysis (DrumTranscriber) or the song edit (DrumImport).
/// Tests: none of its own.
/// </summary>
public sealed class DrumsToTabWindow : Window
{
    public const string TitleText = "Audio to drum tab", ImportTitle = "Import the drum tab";
    private const string Lead = "Works with full songs and drum-only recordings. Drop one here or browse for it; TabForge finds the drum hits, the tempo and the time signature.";
    private const string FullSongNote = "Detected: guitars, bass or vocals are present. The drums are separated out first.", DrumsNote = "Detected: drums only.";
    private const string NeuralTip = "Trained networks read the hits in context and place the bar lines, time-signature changes included. Recommended.",
        ClassicTip = "The earlier engine: each hit read on its own, bars placed by fixed rules. Try it when Neural gets a song wrong.";
    private const string LowMemoryNote = "Separating a full song needs about 2.3 GB of free memory; less is free now, so it may be slow.";
    private const string ResultsLead = "Check what was found, then import.";
    private const int PreviewBars = 2;

    private readonly Func<Task<string?>> _browse;
    private readonly Func<string, CancellationToken, Task<DrumTranscriber.Recording>> _read;
    private readonly Func<DrumTranscriber.Recording, bool, DrumMethod, IProgress<(string Stage, double Fraction)>, CancellationToken, Task<DrumTranscriber.Result>> _analyse;
    private readonly SongProject _song;
    private readonly TextBlock _lead;
    private readonly ContentControl _body = new();
    private readonly Button _importNext;
    private readonly StackPanel _stepOne, _stepTwo;
    private readonly TextBlock _detected;
    private readonly RadioButton _match, _notesOnly;
    private readonly ComboBox _track, _startBar;
    private readonly DrumPreviewPlayer _player = new();
    private DispatcherTimer? _playhead;
    private Rectangle? _playheadMark;
    private TextBlock? _previewText;
    private Button? _listen;
    private CancellationTokenSource? _analysing;
    private Task _lastRun = Task.CompletedTask;   // a cancelled run finishes its current step before the next starts, so two never hold memory at once
    private string? _file;
    private DrumTranscriber.Recording? _recording;
    private bool _fullSong;
    private DrumMethod _method = DrumMethod.Neural;
    private DrumTranscriber.Result? _found;

    public DrumsToTabResult? Result { get; private set; }

    /// <param name="browse">Asks for one audio file (null when none was chosen).</param>
    /// <param name="read">Reads a file off the UI thread.</param>
    /// <param name="analyse">Analyses a recording off the UI thread (true: a full song, its drums separated first) by the chosen method.</param>
    /// <param name="song">The open song: its tempo and time signature for the comparison line, its drum tracks and bars for the choices.</param>
    public DrumsToTabWindow(Func<Task<string?>> browse, Func<string, CancellationToken, Task<DrumTranscriber.Recording>> read,
        Func<DrumTranscriber.Recording, bool, DrumMethod, IProgress<(string Stage, double Fraction)>, CancellationToken, Task<DrumTranscriber.Result>> analyse, SongProject song)
    {
        _browse = browse;
        _read = read;
        _analyse = analyse;
        _song = song;
        PromptChrome.Setup(this, TitleText, DialogMetrics.DrumsToTabWidth);

        _lead = PromptChrome.Muted("DrumsLead", Lead);
        _stepOne = PromptChrome.Column(TitleText, _lead);
        _stepOne.Children.Add(_body);
        var cancel = PromptChrome.Action("DrumsCancel", "Cancel", primary: false, isCancel: true);
        cancel.Click += (_, _) => Close();
        _importNext = PromptChrome.Action("DrumsImportNext", "Import…", primary: true);
        _importNext.IsEnabled = false;
        _importNext.Click += (_, _) => ShowStep(two: true);
        _stepOne.Children.Add(PromptChrome.Footer(null, null, cancel, _importNext));

        _detected = PromptChrome.Muted("DrumsDetected", "");
        _stepTwo = PromptChrome.Column(ImportTitle, _detected);
        _match = new RadioButton { Name = "DrumsMatchTempo", GroupName = "DrumsLand", IsChecked = true };
        _notesOnly = new RadioButton { Name = "DrumsNotesOnly", GroupName = "DrumsLand" };
        _stepTwo.Children.Add(OptionCard(_match, "Match the song to the recording", "MatchDetail"));
        _stepTwo.Children.Add(OptionCard(_notesOnly, "Import the notes only", "NotesDetail"));
        _track = new ComboBox { Name = "DrumsTrack", Width = DialogMetrics.DrumsToTabSelectWidth };
        _track.Items.Add("New track: " + DrumImport.NewTrackName);
        foreach (var (index, name) in DrumImport.DrumTracks(song)) _track.Items.Add($"Track {index + 1}: {name} (replace bars)");
        _track.SelectedIndex = 0;
        _startBar = new ComboBox { Name = "DrumsStartBar", Width = DialogMetrics.DrumsToTabBarSelectWidth };
        var bars = Math.Max(1, song.Tracks.Count == 0 ? 1 : song.Tracks.Max(t => t.Measures.Count));
        for (var b = 1; b <= bars + 1; b++) _startBar.Items.Add(b.ToString(CultureInfo.InvariantCulture));
        _startBar.SelectedIndex = 0;
        _stepTwo.Children.Add(ChoiceRow("Put the notes on", _track));
        _stepTwo.Children.Add(ChoiceRow("Start at bar", _startBar));
        var back = PromptChrome.Action("DrumsBack", "Back", primary: false);
        back.Click += (_, _) => ShowStep(two: false);
        var import = PromptChrome.Action("DrumsImport", "Import", primary: true);
        import.Click += (_, _) => Import();
        _stepTwo.Children.Add(PromptChrome.Footer(null, null, back, import));

        ShowDropZone();
        Content = _stepOne;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => OnDragOver(e));
        AddHandler(DragDrop.DragEnterEvent, (_, e) => OnDragOver(e));
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => Hover(false));
        AddHandler(DragDrop.DropEvent, (_, e) => { Hover(false); if (AudioFile(e) is { } f) _ = Analyse(f); });
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } }, RoutingStrategies.Tunnel);
        Closing += (_, _) => { _analysing?.Cancel(); StopListening(); };
    }

    /// <summary>Shows the window over <paramref name="owner"/>; null when the person cancelled.</summary>
    public static Task<DrumsToTabResult?> AskAsync(Window? owner, Func<Task<string?>> browse, Func<string, CancellationToken, Task<DrumTranscriber.Recording>> read,
        Func<DrumTranscriber.Recording, bool, DrumMethod, IProgress<(string Stage, double Fraction)>, CancellationToken, Task<DrumTranscriber.Result>> analyse, SongProject song) =>
        DialogLauncher.AskFrom<DrumsToTabWindow, DrumsToTabResult?>(owner, () => new DrumsToTabWindow(browse, read, analyse, song), w => w.Result);

    // ---------------------------------------------------------------- step one

    private Border? _drop;

    private void ShowDropZone()
    {
        var browse = PromptChrome.Action("DrumsBrowse", "Browse…", primary: false);
        browse.HorizontalAlignment = HorizontalAlignment.Center;
        browse.Click += async (_, _) => { if (await _browse() is { } f) await Analyse(f); };
        var heading = new TextBlock { Text = "Drop an audio file here", FontWeight = FontWeight.SemiBold, FontSize = DialogMetrics.PromptHeadingSize - 2, HorizontalAlignment = HorizontalAlignment.Center };
        var kinds = new TextBlock { Text = "WAV, MP3, FLAC, OGG, AIFF, M4A or WMA", HorizontalAlignment = HorizontalAlignment.Center }.UseMutedText().WithMargin(DialogMetrics.DrumsToTabKindsGap);
        var dashed = new Rectangle
        {
            StrokeThickness = 2, StrokeDashArray = new AvaloniaList<double> { 4, 3 }, RadiusX = DialogMetrics.DrumsToTabCorner, RadiusY = DialogMetrics.DrumsToTabCorner,
        }.Themed(Shape.StrokeProperty, "BorderBrush");
        _drop = new Border
        {
            Name = "DrumsDropZone", Height = DialogMetrics.DrumsToTabDropHeight, CornerRadius = new CornerRadius(DialogMetrics.DrumsToTabCorner),
            Child = new Grid { Children = { dashed, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, kinds, browse } } } },
        };
        _body.Content = _drop;
        _lead.Text = Lead;
    }

    private void Hover(bool over)
    {
        if (_drop is null) return;
        if (over) _drop.Themed(Border.BackgroundProperty, "AccentSoftBrush"); else _drop.Background = null;
    }

    private void OnDragOver(DragEventArgs e)
    {
        var ok = AudioFile(e) is not null && _analysing is null;
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        Hover(ok);
        e.Handled = true;
    }

    private static string? AudioFile(DragEventArgs e) =>
        TabForge.Avalonia.Platform.DragDrop.DroppedFileUris.LocalFiles(e).FirstOrDefault(f => DrumTranscriber.Extensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()));

    /// <summary>Reads <paramref name="file"/>, shows it with whether it is a full song, then analyses it; a failure shows its message and the
    /// drop zone again.</summary>
    internal async Task Analyse(string file)
    {
        if (_analysing is not null) return;
        StopListening();
        _file = file;
        _recording = null;
        _found = null;
        _importNext.IsEnabled = false;
        _body.Content = new StackPanel { Children = { FileRow(file, null, null), new TextBlock { Name = "DrumsStage", Text = DrumTranscriber.Reading } } };
        using var cancel = _analysing = new CancellationTokenSource();
        try
        {
            var recording = await _read(file, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            _recording = recording;
            _fullSong = recording.LooksLikeFullSong && DrumTranscriber.CanSeparate;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { Failed(file, ex); return; }
        finally { _analysing = null; }
        await AnalyseRecording();
    }

    /// <summary>Analyses the read recording as drums only or as a full song (<see cref="_fullSong"/>), showing the stage and a bar, then the results.</summary>
    private async Task AnalyseRecording()
    {
        if (_recording is not { } recording || _file is not { } file) return;
        _analysing?.Cancel();
        StopListening();
        _found = null;
        _importNext.IsEnabled = false;
        var stage = new TextBlock { Name = "DrumsStage", Text = _fullSong ? DrumTranscriber.Separating : DrumTranscriber.FindingHits };
        var bar = new ProgressBar { Name = "DrumsProgress", Minimum = 0, Maximum = 1, Height = 6 }.WithMargin(DialogMetrics.DrumsToTabProgressGap);
        var panel = new StackPanel { Children = { FileRow(file, recording.Seconds, recording.Peaks) } };
        AddKindRow(panel, recording);
        panel.Children.Add(stage);
        panel.Children.Add(bar);
        _body.Content = panel;
        var cancel = new CancellationTokenSource();
        _analysing = cancel;
        var previous = _lastRun;
        var done = new TaskCompletionSource();
        _lastRun = done.Task;
        try
        {
            await previous;
            if (cancel.IsCancellationRequested) return;
            var progress = new Progress<(string Stage, double Fraction)>(p => { if (!cancel.IsCancellationRequested) { stage.Text = p.Stage; bar.Value = p.Fraction; } });
            var found = await _analyse(recording, _fullSong, _method, progress, cancel.Token);
            if (cancel.IsCancellationRequested) return;
            ShowResults(file, found);
        }
        catch (OperationCanceledException) { /* the user stopped it */ }
        catch (Exception ex) { if (!cancel.IsCancellationRequested) Failed(file, ex); }
        finally
        {
            if (_analysing == cancel) _analysing = null;
            cancel.Dispose();
            done.SetResult();
        }
    }

    private void Failed(string file, Exception ex)
    {
        ShowDropZone();
        TabForge.Services.Log.Trace.Error(TabForge.Services.Log.Trace.Ui, $"audio to drum tab: {ex.GetType().Name}: {ex.Message}");
        _lead.Text = $"Could not read {System.IO.Path.GetFileName(file)}: {ex.Message}";
    }

    // "This recording is  [Drums only | Full song]  Detected: …", and the low-memory note for a full song. Switching re-runs the analysis.
    private void AddKindRow(StackPanel panel, DrumTranscriber.Recording recording)
    {
        AddMethodRow(panel);
        if (!DrumTranscriber.CanSeparate) return;
        ToggleButton Segment(string name, string text, bool full)
        {
            var b = new ToggleButton { Classes = { AvaloniaStateStyles.ChoiceClass }, Name = name, Content = text, IsChecked = _fullSong == full, MinWidth = DialogMetrics.DrumsToTabKindWidth };
            b.Click += (_, _) =>
            {
                b.IsChecked = true;
                if (_fullSong == full) return;
                _fullSong = full;
                _ = AnalyseRecording();
            };
            return b;
        }
        var row = new StackPanel { Name = "DrumsKind", Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new TextBlock { Text = "This recording is", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Segment("DrumsKindDrums", "Drums only", false), Segment("DrumsKindSong", "Full song", true) } });
        row.Children.Add(new TextBlock { Text = recording.LooksLikeFullSong ? FullSongNote : DrumsNote, VerticalAlignment = VerticalAlignment.Center, FontSize = DialogMetrics.PromptMutedSize, TextWrapping = TextWrapping.Wrap }.UseMutedText());
        panel.Children.Add(row.WithMargin(DialogMetrics.DrumsToTabRowGap));
        if (_fullSong && DrumTranscriber.SeparationLowMemory)
            panel.Children.Add(new TextBlock { Name = "DrumsLowMemory", Text = LowMemoryNote, TextWrapping = TextWrapping.Wrap, FontSize = DialogMetrics.PromptMutedSize }
                .Themed(TextBlock.ForegroundProperty, "Warning").WithMargin(DialogMetrics.DrumsToTabRowGap));
    }

    // "Detection  [Neural | Classic]": the trained networks, or the earlier rules to compare against. Switching re-runs the analysis.
    private void AddMethodRow(StackPanel panel)
    {
        ToggleButton Segment(string name, string text, DrumMethod method, string tip)
        {
            var b = new ToggleButton { Classes = { AvaloniaStateStyles.ChoiceClass }, Name = name, Content = text, IsChecked = _method == method, MinWidth = DialogMetrics.DrumsToTabKindWidth };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) =>
            {
                b.IsChecked = true;
                if (_method == method) return;
                _method = method;
                _ = AnalyseRecording();
            };
            return b;
        }
        var row = new StackPanel { Name = "DrumsMethod", Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new TextBlock { Text = "Detection", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Segment("DrumsMethodNeural", "Neural", DrumMethod.Neural, NeuralTip),
                Segment("DrumsMethodClassic", "Classic", DrumMethod.Classic, ClassicTip),
            },
        });
        panel.Children.Add(row.WithMargin(DialogMetrics.DrumsToTabRowGap));
    }

    private Control FileRow(string file, double? seconds, float[]? peaks)
    {
        var length = seconds is { } s ? $" · {(int)(s / 60)}:{(int)(s % 60):00}" : "";
        var icon = _recording is { LooksLikeFullSong: true } ? "🎵 " : "🥁 ";
        var name = new TextBlock { Text = icon + System.IO.Path.GetFileName(file) + length, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        row.Children.Add(name.WithMargin(DialogMetrics.DrumsToTabNameGap));
        if (peaks is not null)
        {
            var wave = Waveform(peaks);
            Grid.SetColumn(wave, 1);
            row.Children.Add(wave);
        }
        return new Border { Name = "DrumsFileRow", BorderThickness = DialogMetrics.DrumsToTabEdge, CornerRadius = new CornerRadius(DialogMetrics.DrumsToTabCorner), Child = row, MinHeight = DialogMetrics.DrumsToTabWaveHeight + 16 }
            .Themed(Border.BorderBrushProperty, "BorderSoftBrush").WithPadding(DialogMetrics.DrumsToTabPreviewInset).WithMargin(DialogMetrics.DrumsToTabRowGap);
    }

    private static Control Waveform(float[] peaks)
    {
        var geometry = new StreamGeometry();
        double w = DialogMetrics.DrumsToTabWaveWidth, h = DialogMetrics.DrumsToTabWaveHeight;
        using (var g = geometry.Open())
        {
            for (var i = 0; i < peaks.Length; i++)
            {
                var x = i * w / peaks.Length;
                var a = Math.Max(0.5, peaks[i] * h / 2);
                g.BeginFigure(new Point(x, h / 2 - a), false);
                g.LineTo(new Point(x, h / 2 + a));
                g.EndFigure(false);
            }
        }
        var path = new AvPath { Data = geometry, StrokeThickness = 1.2, Stretch = Stretch.Fill, Height = h }.Themed(Shape.StrokeProperty, "AccentBrush");
        return path;
    }

    private void ShowResults(string file, DrumTranscriber.Result result)
    {
        _found = result;
        var found = result.Found;
        _lead.Text = found.Notes.Count == 0 ? "No drum hits were found in this recording. Try another file." : ResultsLead;
        var panel = new StackPanel();
        panel.Children.Add(FileRow(file, result.Seconds, result.Peaks));
        if (_recording is { } recording) AddKindRow(panel, recording);
        if (found.Notes.Count > 0)
        {
            var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") }.WithMargin(DialogMetrics.DrumsToTabRowGap);
            AddFact(facts, 0, "Tempo", Bpm(found.Bpm), " BPM", found.Steady ? "steady" : "varies");
            AddFact(facts, 1, "Time signature", $"{found.BeatsPerBar}/4", "", null);
            AddFact(facts, 2, "Grid", DrumTranscriber.GridName(found), "", null);
            AddFact(facts, 3, "Hits found", found.Notes.Count.ToString("N0", CultureInfo.CurrentCulture), $" in {found.Bars} bars", null);
            panel.Children.Add(facts);

            _listen = PromptChrome.Action("DrumsListen", "▶ Listen", primary: false);
            _listen.Click += async (_, _) => await Listen();
            var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { new TextBlock { Text = $"Preview, bars 1–{Math.Min(PreviewBars, found.Bars)}", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } }
                .WithMargin(DialogMetrics.DrumsToTabHeadingGap);
            Grid.SetColumn(_listen, 1);
            caption.Children.Add(_listen);
            panel.Children.Add(caption);

            _previewText = new TextBlock
            {
                Name = "DrumsPreview", Text = DrumTranscriber.Preview(found, PreviewBars), FontFamily = AvaloniaFonts.Family("Consolas, Menlo, monospace"),
                FontSize = DialogMetrics.DrumsToTabPreviewFontSize,
            };
            _playheadMark = new Rectangle { Width = DialogMetrics.DrumsToTabPlayheadWidth, IsVisible = false, VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Left }
                .Themed(Shape.FillProperty, "AccentBrush");
            panel.Children.Add(new Border
            {
                BorderThickness = DialogMetrics.DrumsToTabEdge, CornerRadius = new CornerRadius(DialogMetrics.DrumsToTabCorner), ClipToBounds = true,
                Child = new ScrollViewer { HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = new Grid { Children = { _previewText, _playheadMark } } },
            }.Themed(Border.BorderBrushProperty, "BorderSoftBrush").WithPadding(DialogMetrics.DrumsToTabPreviewInset));
            panel.Children.Add(new TextBlock
            {
                Text = "X accent · x/o normal · g ghost note · O open hi-hat · CC crash · RD ride · HH hi-hat · SD snare · T1–T3, FT toms · BD kick",
                FontSize = DialogMetrics.PromptMutedSize, TextWrapping = TextWrapping.Wrap,
            }.UseMutedText().WithMargin(DialogMetrics.DrumsToTabNoteGap));
        }
        _body.Content = panel;
        _importNext.IsEnabled = found.Notes.Count > 0;
    }

    private static string Bpm(double bpm) => Math.Abs(bpm - Math.Round(bpm)) < 0.05 ? Math.Round(bpm).ToString(CultureInfo.CurrentCulture) : bpm.ToString("0.#", CultureInfo.CurrentCulture);

    private static void AddFact(Grid grid, int column, string caption, string value, string unit, string? note)
    {
        var line = new TextBlock();
        line.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(value) { FontSize = DialogMetrics.DrumsToTabFactValueSize, FontWeight = FontWeight.SemiBold });
        if (unit.Length > 0) line.Inlines.Add(new global::Avalonia.Controls.Documents.Run(unit));
        if (note is not null) line.Inlines.Add(new global::Avalonia.Controls.Documents.Run("  " + note) { FontSize = DialogMetrics.PromptMutedSize }.Themed(global::Avalonia.Controls.Documents.TextElement.ForegroundProperty, "AccentBrush"));
        var card = new Border
        {
            BorderThickness = DialogMetrics.DrumsToTabEdge, CornerRadius = new CornerRadius(DialogMetrics.DrumsToTabCorner),
            Child = new StackPanel { Children = { new TextBlock { Text = caption, FontSize = DialogMetrics.PromptMutedSize }.UseMutedText(), line } },
        }.Themed(Border.BorderBrushProperty, "BorderSoftBrush").WithPadding(DialogMetrics.DrumsToTabFactInset);
        if (column < 3) card.WithMargin(DialogMetrics.DrumsToTabFactGap);
        Grid.SetColumn(card, column);
        grid.Children.Add(card);
    }

    // Listen: the recording from the first bar for the previewed bars, with a playhead moving over the text tab.
    private async Task Listen()
    {
        if (_player.Playing) { StopListening(); return; }
        if (_found is not { } r || _file is null || _previewText is null || _playheadMark is null || _listen is null) return;
        var found = r.Found;
        var bars = Math.Min(PreviewBars, Math.Max(1, found.Bars));
        var seconds = bars * found.BeatsPerBar * 60 / found.Bpm;
        var file = _file;
        _listen.IsEnabled = false;
        try { await Task.Run(() => _player.Play(file, found.FirstBarSeconds, seconds)); }   // opening an MP3 scans the file: kept off the UI thread
        catch (Exception ex) { _lead.Text = "Could not play the recording: " + ex.Message; return; }
        finally { _listen.IsEnabled = true; }
        if (_found != r) { _player.Stop(); return; }   // a new run replaced these results while the file opened
        _listen.Content = "■ Stop";
        _playheadMark.IsVisible = true;
        // The tab text is "SD |....|....|": the label and its bar takes 4 characters; each bar adds its cells and one bar line.
        var line = _previewText.Text?.Split('\n').FirstOrDefault() ?? "";
        var cellsPerBar = line.Length > 4 ? (line.Length - 4 - bars) / bars : 16;
        var charWidth = _previewText.Bounds.Width / Math.Max(1, line.Length);
        _playhead = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) =>
        {
            var t = _player.Seconds / seconds;
            if (!_player.Playing || t >= 1) { StopListening(); return; }
            var cell = t * bars * cellsPerBar;
            var col = 4 + cell + Math.Floor(cell / cellsPerBar);
            _playheadMark.WithMargin(DialogMetrics.DrumsToTabPlayheadAt(col * charWidth));
        });
        _playhead.Start();
    }

    private void StopListening()
    {
        _playhead?.Stop();
        _playhead = null;
        _player.Stop();
        if (_playheadMark is not null) _playheadMark.IsVisible = false;
        if (_listen is not null) _listen.Content = "▶ Listen";
    }

    // ---------------------------------------------------------------- step two

    private static Border OptionCard(RadioButton radio, string title, string detailName)
    {
        radio.Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title },
                new TextBlock { Name = detailName, FontSize = DialogMetrics.PromptMutedSize, TextWrapping = TextWrapping.Wrap }.UseMutedText(),
            },
        };
        return new Border { BorderThickness = DialogMetrics.DrumsToTabEdge, CornerRadius = new CornerRadius(DialogMetrics.DrumsToTabCorner), Child = radio }
            .Themed(Border.BorderBrushProperty, "BorderSoftBrush").WithPadding(DialogMetrics.DrumsToTabOptionInset).WithMargin(DialogMetrics.DrumsToTabOptionGap);
    }

    private static Control ChoiceRow(string caption, ComboBox box) =>
        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center }, box } }
            .WithMargin(DialogMetrics.DrumsToTabChoiceGap);

    private void ShowStep(bool two)
    {
        if (two && _found is not { } r) return;
        StopListening();
        if (two)
        {
            var found = _found!.Found;
            var bpm = Bpm(found.Bpm);
            _detected.Text = $"Detected: {bpm} BPM, {found.BeatsPerBar}/4. Your song is {_song.Tempo} BPM, {_song.TimeSignatureNumerator}/{_song.TimeSignatureDenominator}.";
            Detail(_match, $"Sets the song's tempo to {Math.Round(found.Bpm)} BPM and its time signature to {found.BeatsPerBar}/4 from the start bar.");
            Detail(_notesOnly, $"Keeps {_song.Tempo} BPM; the hits are placed bar by bar on the song's grid.");
            Width = DialogMetrics.DrumsToTabImportWidth;
            Content = _stepTwo;
        }
        else { Width = DialogMetrics.DrumsToTabWidth; Content = _stepOne; }
    }

    private static void Detail(RadioButton radio, string text)
    {
        if (radio.Content is StackPanel { Children: [_, TextBlock detail] }) detail.Text = text;
    }

    /// <summary>Import: closes with the transcription and the chosen landing.</summary>
    internal void Import()
    {
        if (_found is not { } r) return;
        var drums = DrumImport.DrumTracks(_song);
        var track = _track.SelectedIndex <= 0 ? -1 : drums[_track.SelectedIndex - 1].Index;
        Result = new DrumsToTabResult(r.Found, new DrumImportOptions(_match.IsChecked == true, track, Math.Max(0, _startBar.SelectedIndex)));
        Close();
    }
}
