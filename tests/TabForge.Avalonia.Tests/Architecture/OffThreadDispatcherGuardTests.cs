using System.IO;
using Xunit;

namespace TabForge.Avalonia.Tests;

// Owns: the guard that code which can run off the UI thread posts through a dispatcher taken on the UI thread, never by reading Dispatcher.UIThread:
//   when no UI dispatcher exists (between two headless test apps), that read makes the calling thread Avalonia's UI thread.
// Does not own: the dispatcher itself, or the MediaAccess subscription (MainWindowMediaAccessSubscriptionTests).
// Tests: PictureTileCache (RetiredTextures.Touch, render thread), IconSizing, AvaloniaPalette.InvalidateOpenWindows, MainWindowTrackStructure.
public sealed class OffThreadDispatcherGuardTests
{
    [Theory]
    [InlineData("Platform/PictureTileCache.cs")]
    [InlineData("Metrics/IconSizing.cs")]
    [InlineData("Platform/AvaloniaPalette.cs")]
    [InlineData("MainWindow/Tracks/MainWindowTrackStructure.cs")]
    public void CodeThatRunsOffTheUiThreadNeverReadsDispatcherUiThreadThere(string file)
    {
        var path = Path.Combine(ArchitectureScan.RepoRoot(), "Source", "src", "TabForge.Avalonia", file.Replace('/', Path.DirectorySeparatorChar));
        var code = ArchitectureScan.Strip(ArchitectureScan.ReadText(path), stripStrings: true);
        foreach (var method in new[] { "void Touch(", "void Apply(", "void InvalidateOpenWindows(", "void RaiseStructureChanged(", "double Current =>" })
        {
            var at = code.IndexOf(method, System.StringComparison.Ordinal);
            if (at < 0) continue;
            var end = code.IndexOf("\n    }", at, System.StringComparison.Ordinal);
            var body = code.Substring(at, (end < 0 ? code.Length : end) - at);
            Assert.DoesNotContain("Dispatcher.UIThread", body);
        }
    }
}
