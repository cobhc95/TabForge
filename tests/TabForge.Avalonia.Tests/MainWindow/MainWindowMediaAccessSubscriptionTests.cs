using System;
using System.Reflection;
using Avalonia.Headless.XUnit;
using TabForge.Services.Media;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the main window's hold on the static MediaAccess.Changed event: a closed window lets go of it. A handler left behind kept every closed
/// window alive and, raised from another thread (a song path set on a worker or by a plain test), read Dispatcher.UIThread there; between two
/// headless test apps that made the raising thread Avalonia's UI thread, and the next app's set-up failed ("a different thread owns it").
/// Does not own: the media scan itself (MainWindowMediaCollect) or the approvals (MediaAccess).
/// Tests: MainWindowMediaCollect.
/// </summary>
public sealed class MainWindowMediaAccessSubscriptionTests
{
    private static int Subscribers() =>
        (typeof(MediaAccess).GetField(nameof(MediaAccess.Changed), BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as Delegate)?.GetInvocationList().Length ?? 0;

    [AvaloniaFact]
    public void AClosedMainWindowNoLongerListensToMediaApprovals()
    {
        // The app-wide waveform reader listens for the whole process from its first use (by the first window): made before counting, so a
        // run where this test opens the first window counts only what the window itself adds.
        _ = TabForge.Audio.WaveformCache.Default;
        var before = Subscribers();
        var main = new MainWindow();
        main.Show();
        Assert.True(Subscribers() > before, "the open window watches media approvals");
        main.Close();
        Assert.Equal(before, Subscribers());
    }
}
