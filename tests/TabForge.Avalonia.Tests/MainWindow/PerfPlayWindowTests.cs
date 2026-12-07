using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TabForge.Avalonia.Shell.Win32;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the internal benchmark's window set-up (off screen, not activated, out of the taskbar, the never-activated window style) touches only a window
/// it is given, and only a benchmark run gives it one: the normal main window keeps its activation, taskbar entry and place.
/// Does not own: the benchmark run, or the Win32 styles on a real window (headless windows have none).
/// Tests: this class.
/// </summary>
public sealed class PerfPlayWindowTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tf-perfplay-" + Guid.NewGuid().ToString("N"));

    private MainWindowSettings? _settings;

    public void Dispose()
    {
        _settings?.Dispose();
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private MainWindow NewMainWindow()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "settings.json");
        if (!File.Exists(path)) File.WriteAllText(path, "{}");
        _settings?.Dispose();
        _settings = MainWindowSettings.Open(path);
        return new MainWindow(_settings) { Width = 1200, Height = 800 };
    }

    [AvaloniaFact]
    public void TheNormalMainWindowKeepsItsActivationTaskbarEntryAndPlace()
    {
        Assert.Null(PerfPlay.Seconds(new[] { "song.tforge" }));   // no benchmark argument: the app never prepares its window
        var main = NewMainWindow();
        Assert.True(main.ShowActivated);
        Assert.True(main.ShowInTaskbar);
        main.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(main.ShowActivated);
        Assert.True(main.ShowInTaskbar);
        Assert.NotEqual(new PixelPoint(-32000, -32000), main.Position);
        main.Close();
    }

    [AvaloniaFact]
    public void TheBenchmarkWindowIsOffScreenNotActivatedAndOutOfTheTaskbar()
    {
        var main = NewMainWindow();
        PerfPlay.Prepare(main);
        Assert.False(main.ShowActivated);
        Assert.False(main.ShowInTaskbar);
        Assert.Equal(WindowStartupLocation.Manual, main.WindowStartupLocation);
        Assert.Equal(new PixelPoint(-32000, -32000), main.Position);
        main.Show();   // the style is asked for again here; a headless window has no handle and nothing happens
        Dispatcher.UIThread.RunJobs();
        Assert.False(main.ShowInTaskbar);
        main.Close();
    }

    [Theory]
    [InlineData(0x00000000L)]
    [InlineData(0x00040100L)]   // an ordinary app window: WS_EX_APPWINDOW | WS_EX_WINDOWEDGE
    [InlineData(0x08000080L)]   // already styled
    public void TheNeverActivatedStyleIsNoActivateAndToolWindowWithoutAppWindow(long exStyle)
    {
        var styled = WindowsNoActivate.Styled(exStyle);
        Assert.Equal(WindowsNoActivate.NoActivate, styled & WindowsNoActivate.NoActivate);
        Assert.Equal(WindowsNoActivate.ToolWindow, styled & WindowsNoActivate.ToolWindow);
        Assert.Equal(0, styled & WindowsNoActivate.AppWindow);
        Assert.Equal(exStyle & ~(WindowsNoActivate.NoActivate | WindowsNoActivate.ToolWindow | WindowsNoActivate.AppWindow),
            styled & ~(WindowsNoActivate.NoActivate | WindowsNoActivate.ToolWindow | WindowsNoActivate.AppWindow));   // every other bit is kept
        Assert.Equal(styled, WindowsNoActivate.Styled(styled));
    }
}
