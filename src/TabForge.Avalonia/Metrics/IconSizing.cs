using System;
using Avalonia;
using TabForge.Platform.Theme;
using TabForge.Services.Log;
using TabForge.Services.Settings;

namespace TabForge.Avalonia.Metrics;

// Owns: the toolbar icon size the Appearance setting gives, kept on the application's resources (written once per Apply, read by every icon site).
// Does not own: the clamp rule (UiFonts.ClampedIconSize) or the icons themselves.
// Tests: none dedicated.
internal static class IconSizing
{
    private const string Key = "TabForge.IconSize";

    /// <summary>Takes the appearance's icon size once per Apply.</summary>
    public static void Apply(AppearanceSettings appearance)
    {
        if (Application.Current is not { } app) return;
        var size = UiFonts.ClampedIconSize(appearance);
        var ui = app.Dispatcher;   // the application's own UI dispatcher: reading Dispatcher.UIThread off the UI thread could make this thread the UI one
        if (ui.CheckAccess()) { app.Resources[Key] = size; return; }
        try { ui.Post(() => app.Resources[Key] = size); }   // off the UI thread: the write happens there
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException)
        {
            Trace.Write("IconSizing", "no UI dispatcher, icon size not applied");
        }
    }

    /// <summary>The toolbar icon size in DIP (14 until an Apply).</summary>
    public static double Current =>
        Application.Current is { } app && app.Dispatcher.CheckAccess() && app.Resources.TryGetValue(Key, out var stored) && stored is double size ? size : UiFonts.DefaultIconSize;

    /// <summary>The icon size against the 14 DIP default, for icons drawn at another base size.</summary>
    public static double Scale => Current / UiFonts.DefaultIconSize;
}
