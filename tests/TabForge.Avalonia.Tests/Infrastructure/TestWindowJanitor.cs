using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using TabForge.Avalonia.Metrics;
using Xunit.v3;

[assembly: TabForge.Avalonia.Tests.TestWindowJanitor]

namespace TabForge.Avalonia.Tests;

/// <summary>
/// After every test: closes the windows it left open and puts the shared app state back, so one headless app can serve the whole run
/// without later tests slowing down or seeing an earlier test's scale, density or theme. Owns: between-test clean-up. Does not own: any test's own asserts.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class TestWindowJanitorAttribute : BeforeAfterTestAttribute
{
    private static readonly List<Window> Open = new();
    private static bool _watching;
    private static int _tests;
    // Avalonia 12 gives a thread a dispatcher the first time it makes an Avalonia object (a brush, pen, geometry or control) or reads one; with no headless
    // app alive (between two headless tests) that dispatcher becomes the UI one, and the next app set-up fails on an innocent test ("a different thread
    // owns it"). A plain test that does so fails here instead: it belongs on the UI thread ([AvaloniaFact]). Read by reflection: no public query exists.
    private static readonly FieldInfo? ThreadDispatcherField = typeof(Dispatcher).GetField("s_currentThreadDispatcher", BindingFlags.NonPublic | BindingFlags.Static);
    [ThreadStatic] private static IXunitTest? _plainTest;
    [ThreadStatic] private static bool _plainThreadHadDispatcher;

    // AlphaTab fills its engraving defaults lazily and not thread-safely; parallel plain [Fact]s then fail with "Collection was modified". Fill them before any test runs.
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void WarmAlphaTab() => _ = new AlphaTab.RenderingResources();

    /// <summary>Called once the headless app exists.</summary>
    public static void Watch()
    {
        if (_watching) return;
        _watching = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Open.Add(window), RoutingStrategies.Direct);
        Window.WindowClosedEvent.AddClassHandler<Window>((window, _) => Open.Remove(window), RoutingStrategies.Direct);
    }

    private static bool IsHeadless(MethodInfo method) => method.GetCustomAttributes(true).Any(a => a.GetType().Name.StartsWith("Avalonia", StringComparison.Ordinal));

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (IsHeadless(methodUnderTest)) return;
        _plainTest = test;
        _plainThreadHadDispatcher = ThreadDispatcherField?.GetValue(null) is not null;
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        // A plain [Fact] runs on a pool thread and opened no window: touching Dispatcher.UIThread from there would create the dispatcher on the wrong thread.
        if (!IsHeadless(methodUnderTest))
        {
            var sameThread = ReferenceEquals(_plainTest, test);   // an async test may end on another thread: only its own thread's state is compared
            _plainTest = null;
            if (sameThread && !_plainThreadHadDispatcher && ThreadDispatcherField?.GetValue(null) is not null)
            {
                ThreadDispatcherField.SetValue(null, null);   // the pool thread goes back clean, so the next plain test on it is judged on its own
                throw new InvalidOperationException("This plain test made an Avalonia object (or read the dispatcher) on its pool thread; between two headless tests that "
                    + "makes the pool thread Avalonia's UI thread and the next headless app set-up fails. Make it an [AvaloniaFact].");
            }
            return;
        }
        if (!Dispatcher.UIThread.CheckAccess()) return;
        foreach (var window in Open.AsEnumerable().Reverse().ToList())
        {
            try
            {
                window.Close();
                if (window.IsVisible) window.Hide(); // its closing handler said no (a save prompt): at least stop it laying out and painting
            }
            catch (Exception)
            {
                // a window that throws on close belongs to a test that already ended; the next test must still get a clean app
            }
            Open.Remove(window);
        }
        WindowUiScale.CurrentAppearance = new TabForge.Services.Settings.AppearanceSettings();
        if (global::Avalonia.Application.Current is { } app)
        {
            UiDensityResources.Publish(app.Resources, new TabForge.Services.Settings.AppearanceSettings { Density = "Comfortable" });
            app.RequestedThemeVariant = ThemeVariant.Default;
        }
        if (++_tests % 100 == 0)
        {
            // Native Skia surfaces are only freed by finalizers, which the GC does not hurry: without this each test process grows by gigabytes.
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
