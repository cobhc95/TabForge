using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Platform.Controls;
using TabForge.Presenters;
using TabForge.Text;

namespace TabForge.Avalonia.Views;

/// <summary>
/// The status bar under the workspace: the transport state text, the position, bar duration and master readouts, the import
/// Cancel button, the timeline slot, and the audio device button or the MIDI output name, laid out as the app's footer.
/// Owns: the row, its columns and dividers, its sizes and readout colours, and showing the values it is given. Does not own: what the texts
/// say (StatusTextPresenter, AudioDeviceStatusPresenter, MidiOutputStatusPresenter, ImportStatusPresenter), the values (MainWindowStatusBar
/// reads them), or the notice row under it (StatusNoticeBarView).
/// Tests: TabForge.Avalonia.Tests.StatusBarViewTests.
/// </summary>
public sealed class StatusBarView : UserControl
{
    /// <summary>The status text before any action has set it.</summary>
    public const string ReadyText = "Ready";

    // The timeline slot in the middle: the arrangement's footer scroll bar sits here while its pane is open.
    private StatusTextReadout _shownReadout;
    private bool _readoutShown;
    private string? _shownOutput;
    private readonly ContentControl _timelineSlot = new() { Name = "TimelineScrollSlot", VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private const double BarHeight = 28;
    private const double StatusFontSize = global::TabForge.Platform.Theme.ChromeMetrics.TextBody;
    private const double ReadoutFontSize = 13.8;
    private const double AudioDeviceFontSize = global::TabForge.Platform.Theme.ChromeMetrics.TextSmall;
    private const double PositionMaxWidth = 365;
    private const double BarStateMaxWidth = 110;
    private const double MasterMaxWidth = 240;
    private const double OutputMaxWidth = 185;
    private const double AudioDeviceMaxWidth = 300;
    // The audio interface button: the status link button padding (6, 2), its 3 DIP corner and the gap from the MIDI readout on its left.
    private const double AudioDevicePaddingX = 6, AudioDevicePaddingY = 2, AudioDeviceCornerRadius = 3, AudioDeviceLeftGap = 4;
    private const string PositionTooltip = "Playhead position while playing (otherwise the edit cursor): bar.beat · time · track · cell";
    private const string MasterTooltip = "Tempo at the playhead (otherwise at the edit cursor)";
    private const string ScaleTooltip = "Scale of this section. Click to see the alternatives, choose your own, or change what it listens to.";
    private const string OutputTooltip = "MIDI output device for the selected track";
    private const string AudioInterfaceTooltip = "Audio interface settings";

    private readonly TextBlock _status = Text(StatusFontSize, "TextPrimary");
    private readonly TextBlock _position = Text(StatusFontSize, "TextPrimary", PositionMaxWidth);
    private readonly TextBlock _barState = Text(ReadoutFontSize, "LegibleBrush", BarStateMaxWidth);
    private readonly TextBlock _master = Text(ReadoutFontSize, "LegibleBrush");
    private readonly TextBlock _scaleText = Text(ReadoutFontSize, "LegibleBrush", MasterMaxWidth);
    private readonly TextBlock _output = Text(StatusFontSize, "TextPrimary", OutputMaxWidth);
    private readonly TextBlock _audioDeviceText = Text(AudioDeviceFontSize, "TextPrimary", AudioDeviceMaxWidth);
    private readonly Button _cancelImport;
    private readonly Button _audioDevice;
    private readonly Button _scale;
    private readonly ToolTip _scaleTip = new() { IsHitTestVisible = false };
    private AudioDeviceTip? _audioTip;   // the facts the audio button's tooltip shows now
    private string _stateText = ReadyText;   // the transport state text; the status shows it except while an import runs
    private bool _outputWanted;  // the song sends MIDI; the output name then shows unless the audio interface button takes its place

    public StatusBarView()
    {
        Name = "StatusBar";
        Height = BarHeight;
        DockPanel.SetDock(this, Dock.Bottom);
        AutomationProperties.SetName(this, "Status bar");
        _status.Name = "StatusText";
        _position.Name = "StatusPosition";
        _barState.Name = "StatusBarState";
        _master.Name = "StatusMaster";
        _output.Name = "StatusOutput";
        _audioDeviceText.Name = "AudioDeviceText";
        _cancelImport = new Button
        {
            Name = "CancelImport", Content = CommonText.Cancel, IsVisible = false, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(8, 1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_cancelImport, "Cancel import");
        _cancelImport.Click += (_, _) => CancelImportRequested?.Invoke();
        _audioDevice = LinkButton("AudioDevice", _audioDeviceText, "TextMuted", AudioInterfaceTooltip, "Audio device settings", () => AudioDeviceRequested?.Invoke());
        _audioDevice.IsVisible = false;
        _scale = LinkButton("StatusScale", _scaleText, "LegibleBrush", ScaleTooltip, "Scale of this section", () => ScaleRequested?.Invoke());
        // This footer tip belongs above its button, not at the pointer (where screen-edge adjustment can cover the button).
        ToolTip.SetPlacement(_scale, PlacementMode.Top);
        ToolTip.SetShowDelay(_scale, UiTiming.StatusScaleTooltipDelayMs);
        _scale.Click += (_, _) => ToolTip.SetIsOpen(_scale, false);
        ShowScale("", ScaleTooltip);
        _scaleText.Name = "StatusScaleText";
        var status = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _status, _cancelImport } };
        ToolTip.SetTip(_position, PositionTooltip);
        ToolTip.SetTip(_master, MasterTooltip);
        ToolTip.SetTip(_output, OutputTooltip);
        _output.Margin = new Thickness(8, 0, 5, 0);
        _output.Text = MidiOutputStatusPresenter.UnknownOutputText;
        var output = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _audioDevice, _output } };

        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center, ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,Auto,Auto,*,Auto") };
        grid.Children.Add(Cell(status, new Thickness(5, 0, 9, 0), divider: true, column: 0));
        grid.Children.Add(Cell(_position, new Thickness(8, 0), divider: true, column: 1));
        grid.Children.Add(Cell(_barState, new Thickness(8, 0), divider: true, column: 2));
        grid.Children.Add(Cell(new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _master, _scale } }, new Thickness(8, 0), divider: true, column: 3));
        grid.Children.Add(Cell(_timelineSlot, default, divider: false, column: 4, margin: new Thickness(8, 0)));
        grid.Children.Add(Cell(output, new Thickness(0), divider: false, column: 5));

        var bar = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(5, 0), Child = grid };
        bar[!Border.BackgroundProperty] = new DynamicResourceExtension("PanelBackground");
        bar[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderSoftBrush");
        Content = bar;
        ShowStatus(ReadyText, ImportStatusPresenter.IdleTooltip);
    }

    /// <summary>Puts the timeline's footer scroll bar in the middle slot, or clears it (null) when its pane closes.</summary>
    public void SetTimelineScrollBar(Control? bar) => _timelineSlot.Content = bar;

    /// <summary>The device button was clicked: the caller opens the audio settings.</summary>
    public event Action? AudioDeviceRequested;

    /// <summary>The scale readout was clicked: the caller opens the scale popup over <see cref="ScaleAnchor"/>.</summary>
    public event Action? ScaleRequested;

    /// <summary>The scale readout button, the control the scale popup opens above.</summary>
    public Control ScaleAnchor => _scale;

    /// <summary>Shows the scale readout text ("A minor ▾ auto") and its tooltip.</summary>
    public void ShowScale(string text, string tooltip)
    {
        _scaleText.Text = text;
        _scaleTip.Content = new TextBlock { Text = tooltip, MaxWidth = 420, TextWrapping = TextWrapping.Wrap };
        ToolTip.SetTip(_scale, _scaleTip);
        AutomationProperties.SetHelpText(_scale, tooltip); // The same context stays available to assistive technology.
    }

    /// <summary>The Cancel button of a running import was clicked.</summary>
    public event Action? CancelImportRequested;

    /// <summary>Shows the status text and its tooltip, in the system's words (Cmd and Finder on macOS).</summary>
    public void ShowStatus(string text, string tooltip) => ShowStatus(text, tooltip, global::TabForge.Audio.Contracts.Platform.HostSystem.Current);

    internal void ShowStatus(string text, string tooltip, global::TabForge.Audio.Contracts.Platform.HostOs os)
    {
        _status.Text = global::TabForge.Audio.Contracts.Platform.PlatformWords.For(text, os);
        ToolTip.SetTip(_status, global::TabForge.Audio.Contracts.Platform.PlatformWords.For(tooltip, os));
    }

    /// <summary>Shows the transport state ("Playing", "Recording"…); the recording state takes the danger colour. An import's status text keeps the place while it runs.</summary>
    public void ShowState(string text, bool danger)
    {
        _stateText = text;
        _status[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(danger ? "Danger" : "TextPrimary");
        if (!_cancelImport.IsVisible && _status.Text != text) ShowStatus(text, ImportStatusPresenter.IdleTooltip);
    }

    /// <summary>Shows the position, bar duration and master readouts, and the MIDI output name when <paramref name="showOutput"/> (the song sends MIDI).</summary>
    public void ShowReadout(StatusTextReadout readout, string outputText, bool showOutput)
    {
        if (readout == _shownReadout && outputText == _shownOutput && showOutput == _outputWanted) return;   // nothing changed: no text, brush or tooltip is touched
        // Each control is set only when its own value changed: a moving time leaves the brush binding and the tooltips alone.
        var first = !_readoutShown;
        var was = _shownReadout;
        _readoutShown = true;
        _shownReadout = readout;
        _shownOutput = outputText;
        if (first || readout.PositionText != was.PositionText) _position.Text = readout.PositionText;
        if (first || readout.BarStateText != was.BarStateText) _barState.Text = readout.BarStateText;
        if (first || readout.BarStateMarked != was.BarStateMarked)
            _barState[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(readout.BarStateMarked ? "BarStateMarked" : "LegibleBrush");
        if (first || readout.BarStateTooltip != was.BarStateTooltip) ToolTip.SetTip(_barState, readout.BarStateTooltip);
        if (first || readout.Tempo != was.Tempo) _master.Text = StatusTextPresenter.TempoText(readout.Tempo);
        _output.Text = outputText;
        _outputWanted = showOutput;
        _output.IsVisible = showOutput && !_audioDevice.IsVisible;
    }

    /// <summary>Shows the audio interface button with the running or idle device text, hidden when no device applies. While it shows, the MIDI output name is hidden.</summary>
    public void ShowAudioDevice(AudioDeviceStatus status)
    {
        _audioDevice.IsVisible = status.DeviceButtonVisible;
        _output.IsVisible = _outputWanted && !status.DeviceButtonVisible;
        if (status.Text is null) return;
        _audioDeviceText.Text = status.Text;
    }

    /// <summary>Shows the audio button's tooltip: title, driver · device, rate · buffer · latency and the muted channels line when known. Rebuilt only when the facts change.</summary>
    public void ShowAudioTip(AudioDeviceTip tip)
    {
        if (tip == _audioTip) return;
        _audioTip = tip;
        var panel = new StackPanel
        {
            Children =
            {
                new TextBlock { Name = "AudioTipTitle", Text = AudioInterfaceTooltip, FontWeight = FontWeight.Bold },
                new TextBlock { Name = "AudioTipDevice", Text = $"{tip.Driver} · {tip.Device}" },
                new TextBlock { Name = "AudioTipFormat", Text = tip.Format },
            },
        };
        if (tip.Channels is not null)
        {
            var channels = new TextBlock { Name = "AudioTipChannels", Text = tip.Channels, FontSize = AudioDeviceFontSize };
            channels.UseMutedText();
            panel.Children.Add(channels);
        }
        ToolTip.SetTip(_audioDevice, panel);
    }

    /// <summary>Shows the import status: the Cancel button while imports run, and their status text.</summary>
    public void ShowImports(ImportStatus status)
    {
        _cancelImport.IsVisible = status.CancelVisible;
        if (status.StatusText is not null) ShowStatus(status.StatusText, status.StatusTooltip);
        else if (!status.CancelVisible && _status.Text != _stateText) ShowStatus(_stateText, status.StatusTooltip);   // the import ended: the transport state returns
        if (status.CancelText is not null) ToolTip.SetTip(_cancelImport, status.CancelText);
    }

    // A link button: no border at rest and text in the rest brush; under the pointer it takes the status link button hover (fill, accent-soft border) and its text brightens.
    private static Button LinkButton(string name, TextBlock label, string restBrush, string tooltip, string automationName, Action click)
    {
        var button = new Button
        {
            Name = name, Focusable = false, Padding = new Thickness(AudioDevicePaddingX, AudioDevicePaddingY),
            Margin = new Thickness(AudioDeviceLeftGap, 0, 0, 0), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(AudioDeviceCornerRadius),
            VerticalAlignment = VerticalAlignment.Center, Content = label,
        };
        SetLinkHover(button, label, restBrush, hovered: false);
        button.PointerEntered += (_, _) => SetLinkHover(button, label, restBrush, hovered: true);
        button.PointerExited += (_, _) => SetLinkHover(button, label, restBrush, hovered: false);
        ToolTip.SetTip(button, tooltip);
        AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => click();
        return button;
    }

    // The fill and border come from the theme hover keys while hovered, and are transparent at rest.
    private static void SetLinkHover(Button button, TextBlock label, string restBrush, bool hovered)
    {
        if (hovered)
        {
            button[!Button.BackgroundProperty] = new DynamicResourceExtension("HoverBrush");
            button[!Button.BorderBrushProperty] = new DynamicResourceExtension("AccentSoftBrush");
            label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("TextPrimary");
            return;
        }
        button.Background = AvaloniaPalette.TransparentBrush;
        button.BorderBrush = AvaloniaPalette.TransparentBrush;
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(restBrush);
    }

    /// <summary>A text readout in a palette colour; <paramref name="maxWidth"/> trims it with an ellipsis.</summary>
    private static TextBlock Text(double fontSize, string paletteBrush, double maxWidth = double.PositiveInfinity, Thickness? margin = null, string text = "")
    {
        var block = new TextBlock
        {
            Text = text, FontSize = fontSize, MaxWidth = maxWidth, Margin = margin ?? new Thickness(0),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        block[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(paletteBrush);
        return block;
    }

    /// <summary>One column of the row: its content, its padding and, when <paramref name="divider"/>, the soft divider on its right.</summary>
    private static Border Cell(Control? content, Thickness padding, bool divider, int column, Thickness? margin = null)
    {
        var cell = new Border
        {
            Padding = padding, Margin = margin ?? new Thickness(0), Child = content,
            BorderThickness = divider ? new Thickness(0, 0, 1, 0) : new Thickness(0),
        };
        if (divider) cell[!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderSoftBrush");
        Grid.SetColumn(cell, column);
        return cell;
    }
}
