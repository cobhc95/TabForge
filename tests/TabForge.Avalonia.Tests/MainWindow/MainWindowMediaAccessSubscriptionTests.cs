using System;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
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
    // Counts only the handlers that hold this window (through their closure, two fields deep): the event is process-wide, so other tests'
    // windows and services come and go on it while this test runs.
    private static int HandlersOf(Window window) =>
        ((typeof(MediaAccess).GetField(nameof(MediaAccess.Changed), BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as Delegate)?.GetInvocationList() ?? [])
            .Count(handler => Holds(handler.Target, window, 3));

    private static bool Holds(object? value, Window window, int depth)
    {
        if (ReferenceEquals(value, window)) return true;
        if (value is null || depth == 0 || value is string || value.GetType().IsPrimitive) return false;
        return value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(field => !field.FieldType.IsValueType && Holds(field.GetValue(value), window, depth - 1));
    }

    [AvaloniaFact]
    public void AClosedMainWindowNoLongerListensToMediaApprovals()
    {
        var main = new MainWindow();
        main.Show();
        Assert.True(HandlersOf(main) > 0, "the open window watches media approvals");
        main.Close();
        Assert.Equal(0, HandlersOf(main));
    }
}
