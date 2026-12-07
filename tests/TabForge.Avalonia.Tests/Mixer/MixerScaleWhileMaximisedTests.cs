using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Presets;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the Mixer's restore size across a UI scale change made while it is maximised: left as it is (only a normal window keeps its proportions).
// Does not own: the remembered size itself (MixerColumnLayoutTests, UiScaleWindowPlacementTests).
// Tests: MixerWindow.ApplyUiScale.
public sealed class MixerScaleWhileMaximisedTests
{
    [AvaloniaFact]
    public void AScaleChangeWhileMaximisedLeavesTheRestoreSize()
    {
        var window = new MixerWindow(new SongDocument(() => null) { Project = DemoSongFactory.Create() }) { Width = 1000, Height = 600 };
        window.Show();
        var apply = typeof(MixerWindow).GetMethod("ApplyUiScale", BindingFlags.Instance | BindingFlags.NonPublic)!;
        apply.Invoke(window, new object[] { 1.0 });
        window.WindowState = WindowState.Maximized;
        var restore = (window.Width, window.Height);
        apply.Invoke(window, new object[] { 1.5 });
        Assert.Equal(restore, (window.Width, window.Height));
        window.Close();
    }
}
