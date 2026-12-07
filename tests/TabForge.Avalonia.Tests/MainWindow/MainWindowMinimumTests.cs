using Avalonia.Headless.XUnit;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the main window's scaled minimum clamped to the working area (re-applied on Opened, on a move to another screen and when the
//   screens change, since screens may be unknown while the window is built).
// Does not own: the scale itself (ThemeSettingsBinding) or the window placement (MainWindowPlacement).
// Tests: MainWindow.ClampedMinimum.
public sealed class MainWindowMinimumTests
{
    [Fact]
    public void AtScaleOneAndAHalfTheMinimumFitsA1366By768WorkingArea()
    {
        Assert.Equal(1366, MainWindow.ClampedMinimum(MainWindow.MinimumWidth * 1.5, 1366, 1.0));
        Assert.Equal(768, MainWindow.ClampedMinimum(MainWindow.MinimumHeight * 1.5, 768, 1.0));
        Assert.Equal(1366, MainWindow.ClampedMinimum(MainWindow.MinimumWidth * 1.5, 1366 * 1.25, 1.25));   // a 125 % display: pixels to DIPs
        Assert.Equal(MainWindow.MinimumWidth, MainWindow.ClampedMinimum(MainWindow.MinimumWidth, 1920, 1.0));
        Assert.Equal(MainWindow.MinimumWidth, MainWindow.ClampedMinimum(MainWindow.MinimumWidth, 0, 1.0));   // no working area known: unclamped
    }

    // A minimum applied while the screens were not known (here: one far past any screen) is clamped again once the window opens.
    [AvaloniaFact]
    public void OpeningClampsAMinimumTakenBeforeTheScreensWereKnown()
    {
        var main = new MainWindow();
        main.MinWidth = 100_000;
        main.Show();
        Assert.Equal(MainWindow.EffectiveMinimumWidth(main), main.MinWidth);
        main.Close();
    }
}
