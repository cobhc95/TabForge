using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TabForge.Avalonia.Views.Docking;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using TabForge.Avalonia;
using TabForge.Avalonia.Platform;
using TabForge.Models;
using TabForge.Services.Settings;
using TabForge.Avalonia.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the check that each Appearance setting ThemeSettingsBinding applies changes what the preview shows: theme variant, UI scale, font, density padding,
/// track row tint and muted track dimming. Each row is applied from the defaults and from the changed value; only the changed value shows the effect.
/// Does not own: the settings storage (the catalogue tests) or the arrangement drawing (TimelineViewTests).
/// Tests: this class.
/// </summary>
public class ThemeSettingsBindingTests
{
    private sealed record Row(string Setting, Action<AppearanceSettings> Change, Func<AppearanceSettings, bool> Shows);

    private static readonly Row[] Rows =
    {
        new("ThemeMode", a => a.ThemeMode = "Light", a => ShownWindow(a).RequestedThemeVariant == ThemeVariant.Light),
        new("ThemeMode", a => a.ThemeMode = "System", a => ShownWindow(a).RequestedThemeVariant == ThemeVariant.Default),
        new("UiScale", a => a.UiScale = 1.5, a => ShownRoot(a).LayoutTransform is ScaleTransform { ScaleX: 1.5 }),
        new("FontSize", a => a.FontSize = 15, a => ShownWindow(a).FontSize == 15),
        new("FontFamily", a => a.FontFamily = "Arial", a => ShownWindow(a).FontFamily.Name == "Arial"),
        new("Density", a => a.Density = "Comfortable", a => Math.Abs((double)ShownWindow(a).Resources["TextControlThemeMinHeight"]! - 24) < 1e-6),
        new("TrackTintPercent", a => a.TrackTintPercent = 0, a => TrackRowTint.Of(Track(), false, a.TrackTintPercent) is null),
        new("MutedTrackDimPercent", a => a.MutedTrackDimPercent = 0, a => TrackRowTint.MutedAlpha(a.MutedTrackDimPercent) == 255),
    };

    [AvaloniaFact]
    public void EachAppearanceSettingChangesItsEffect()
    {
        foreach (var row in Rows)
        {
            var defaults = new AppearanceSettings();
            var changed = new AppearanceSettings();
            row.Change(changed);
            Assert.True(row.Shows(changed), $"{row.Setting} changed: the preview does not show it");
            Assert.False(row.Shows(defaults), $"{row.Setting} default: the preview already shows the changed value");
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0, false)]
    [InlineData(1.2, true)]
    [InlineData(150, true)]
    public void ScaleIsClampedAndTheDefaultSetsNoTransform(double uiScale, bool transformed)
    {
        var root = ShownRoot(new AppearanceSettings { UiScale = uiScale });
        Assert.Equal(transformed, root.LayoutTransform is not null);
        if (root.LayoutTransform is ScaleTransform t) Assert.InRange(t.ScaleX, 0.8, 1.5);
    }

    [AvaloniaTheory]
    [InlineData("{}")]
    [InlineData("{\"Appearance\":{\"UiScale\":1.2,\"FontSize\":12,\"Density\":\"Comfortable\"}}")]
    [InlineData("{\"Appearance\":{\"UiScale\":1.5,\"FontSize\":16,\"Density\":\"Compact\"}}")]
    public void MainWindowFitsItsWindowAtAnyScale(string settingsJson)
    {
        var folder = Path.Combine(Path.GetTempPath(), "tf-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "settings.json");
        File.WriteAllText(path, settingsJson);
        try
        {
            using var settings = MainWindowSettings.Open(path);
            var main = new MainWindow(settings) { Width = 1200, Height = 800 };
            main.Show();
            Dispatcher.UIThread.RunJobs();
            foreach (var surface in main.GetVisualDescendants().OfType<DockTabSurface>())
            {
                var box = new Rect(surface.Bounds.Size).TransformToAABB(surface.TransformToVisual(main)!.Value);
                Assert.True(box.Right <= main.Width + 1, $"{surface.Selected} right edge {box.Right} beyond window {main.Width}");
                Assert.True(box.Bottom <= main.Height + 1, $"{surface.Selected} bottom {box.Bottom} beyond window {main.Height}");
            }
            main.Close();
        }
        finally { Directory.Delete(folder, true); }
    }

    // Each resource assignment makes Avalonia notify the whole element tree, so an appearance that changed nothing must assign nothing,
    // and one that changed must leave exactly what a full rewrite leaves, in the window's own resources and the application's.
    [AvaloniaFact]
    public void AnEqualAppearanceAssignsNoResourceAndAChangedOneEqualsAFullRewrite()
    {
        var window = new Window();
        var root = new LayoutTransformControl();
        var app = Application.Current!;
        AppearanceSettings Owner() => new() { Density = "Compact", UiScale = 0.7, FontSize = 13 };
        ThemeSettingsBinding.ApplyWindow(window, root, Owner());
        AssertFullRewrite(window, app, Owner());   // the first publish
        var notices = 0;
        EventHandler<ResourcesChangedEventArgs> count = (_, _) => notices++;
        window.ResourcesChanged += count;
        app.ResourcesChanged += count;
        try
        {
            ThemeSettingsBinding.ApplyWindow(window, root, Owner());
            Assert.Equal(0, notices);
            AssertFullRewrite(window, app, Owner());
            Action<AppearanceSettings>[] changes =
            {
                a => a.Density = "Spacious", a => a.FontSize = 15, a => a.UiScale = 1.2, a => a.ThemeMode = "Light",
                a => { a.Density = "ExtraCompact"; a.FontSize = 11; }, a => { },
            };
            foreach (var change in changes)
            {
                var changed = Owner();
                change(changed);
                notices = 0;
                ThemeSettingsBinding.ApplyWindow(window, root, changed);
                AssertFullRewrite(window, app, changed);
            }
            Assert.True(notices > 0, "going back from another density assigned nothing");
        }
        finally
        {
            window.ResourcesChanged -= count;
            app.ResourcesChanged -= count;
        }
    }

    private static void AssertFullRewrite(Window window, Application app, AppearanceSettings appearance)
    {
        var full = new ResourceDictionary();   // an empty dictionary takes every key
        TabForge.Avalonia.Metrics.UiDensityResources.Publish(full, appearance);
        Assert.Equal(18, full.Count);
        foreach (var (key, value) in full)
        {
            Assert.Equal(value, window.Resources[key]);
            Assert.Equal(value, app.Resources[key]);
        }
        Assert.Equal(appearance.FontSize, window.Resources["ControlContentThemeFontSize"]);
    }

    private static Window ShownWindow(AppearanceSettings appearance)
    {
        var window = new Window();
        ThemeSettingsBinding.ApplyWindow(window, new LayoutTransformControl(), appearance);
        return window;
    }

    private static LayoutTransformControl ShownRoot(AppearanceSettings appearance)
    {
        var root = new LayoutTransformControl();
        ThemeSettingsBinding.ApplyWindow(new Window(), root, appearance);
        return root;
    }

    // An unknown OS theme is no theme: the fretboard follow is skipped rather than switched to the dark defaults.
    [AvaloniaFact]
    public void AnUnknownOsThemeIsNotTakenForDark()
    {
        Assert.Null(ThemeSettingsBinding.OsLight(null));
        Assert.NotNull(ThemeSettingsBinding.OsLight(Application.Current!.PlatformSettings));
    }

    private static TrackModel Track() => new() { Name = "Lead", ColorHex = "#C04040" };
}
