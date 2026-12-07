using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Text;

namespace TabForge.Avalonia.Views;

// Owns: the import progress display, the elapsed-time tick while shown, and asking the read to stop.
// Does not own: reading the files or what Cancel reports (MainWindowFile).
// Tests: TabForge.Avalonia.Tests.ImportProgressWindowTests.
/// <summary>
/// File > Import > PDF or picture while the chosen files are read: "Reading name.pdf", "File n of m", a moving bar, "Reading for 12 s" and Cancel.
/// It opens as soon as the files are chosen, so a long read is never silent. Cancel, Esc and the close box stop the read (the window then closes
/// itself when the reader has stopped); the reader's own end closes it. The import worker tells nothing until a file is read, so the bar is
/// indeterminate and the elapsed time shows it is still working.
/// </summary>
public sealed class ImportProgressWindow : Window
{
    public const string TitleText = "Import PDF or picture";
    public const string StoppingText = "Stopping…";

    private readonly Action _cancel;
    private readonly TextBlock _count = PromptChrome.Muted("ImportFileCountText", "");
    private readonly ProgressBar _bar = new() { Name = "ImportProgressBar", Height = DialogMetrics.MediaBarHeight, IsIndeterminate = true };
    private readonly TextBlock _elapsed = PromptChrome.Muted("ImportElapsedText", "");
    private readonly TextBlock _heading;
    private readonly Button _cancelButton = PromptChrome.Action("ImportCancelButton", CommonText.Cancel, primary: false);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private long _fileStarted = Stopwatch.GetTimestamp();
    private Task _shown = Task.CompletedTask;
    private bool _finished;
    private bool _stopping;

    /// <param name="cancel">Stops the read (the caller's cancel token source); called at most once.</param>
    public ImportProgressWindow(Action cancel)
    {
        _cancel = cancel;
        PromptChrome.Setup(this, TitleText, DialogMetrics.MediaProgressWidth);
        var body = PromptChrome.Column("Reading…", _count);
        _heading = (TextBlock)body.Children[0];
        body.Children.Add(_bar.WithMargin(DialogMetrics.MediaBarGap));
        body.Children.Add(_elapsed);
        _cancelButton.Click += (_, _) => RequestCancel();
        body.Children.Add(PromptChrome.Footer(null, null, _cancelButton));
        Content = body;
        _tick.Tick += (_, _) => ShowElapsed();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            RequestCancel();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Closing += OnClosing;
        Closed += (_, _) => _tick.Stop();
    }

    /// <summary>The heading ("Reading name.pdf"), the "File n of m" line and the elapsed line (tests read them).</summary>
    internal string Heading => _heading.Text ?? "";

    internal string Count => _count.Text ?? "";

    internal string Elapsed => _elapsed.Text ?? "";

    /// <summary>Shows the window over <paramref name="owner"/> (modal), or on its own when there is none; starts the elapsed tick.</summary>
    public void ShowOver(Window? owner)
    {
        if (owner is null) Show();
        else _shown = ShowDialog(owner);
        _tick.Start();
    }

    /// <summary>The file now being read: its name, its place in the list, and the elapsed time from 0.</summary>
    public void Reading(string name, int number, int count)
    {
        if (!_stopping) _heading.Text = $"Reading {name}";
        _count.Text = $"File {number} of {count}";
        _fileStarted = Stopwatch.GetTimestamp();
        ShowElapsed();
    }

    /// <summary>The read has ended (read, failed or stopped): closes the window; the task ends when it has closed.</summary>
    public Task Finish()
    {
        _finished = true;
        _tick.Stop();
        Close();
        return _shown;
    }

    /// <summary>Cancel, Esc or the close box: asks the read to stop once and says so.</summary>
    internal void RequestCancel()
    {
        if (_finished || _stopping) return;
        _stopping = true;
        _heading.Text = StoppingText;
        _cancelButton.IsEnabled = false;
        _cancel();
    }

    /// <summary>"Reading for 12 s", or "Reading for 2 min 5 s" from a minute on.</summary>
    internal static string ElapsedText(TimeSpan elapsed)
    {
        var seconds = (int)elapsed.TotalSeconds;
        return seconds < 60 ? $"Reading for {seconds} s" : $"Reading for {seconds / 60} min {seconds % 60} s";
    }

    private void ShowElapsed() => _elapsed.Text = ElapsedText(Stopwatch.GetElapsedTime(_fileStarted));

    // The close box stops the read and the window stays until the reader has stopped; an app or owner shutdown closes it at once.
    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_finished) return;
        RequestCancel();
        e.Cancel = e.CloseReason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OwnerWindowClosing);
    }
}
