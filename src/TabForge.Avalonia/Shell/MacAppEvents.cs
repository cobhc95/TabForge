using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using TabForge.Menus;

namespace TabForge.Avalonia.Shell;

// Owns: the macOS application events: the app menu's own rows (About TabForge, Preferences… ⌘,) in place of Avalonia's "About Avalonia",
//       and songs opened from Finder or dropped on the Dock icon (an Apple event there, never the command line): a new tab, or a new window when
//       "Open songs from Finder in" says so.
// Does not own: the commands the rows run (MainWindowCommands), opening a song or choosing the window (App), the standard Hide and Quit rows (Avalonia).
// Tests: MacPortTests (the rows, the Finder window choice); the Apple events themselves need a Mac.
internal static class MacAppEvents
{
    /// <summary>The app-menu rows above Avalonia's own Services, Hide and Quit rows: caption, command id, and the key held with Cmd (Key.None: none).</summary>
    internal static readonly IReadOnlyList<(string Header, string CommandId, Key Key)> AppMenuRows = new[]
    {
        ("About TabForge", "Help.About", Key.None),
        ("Preferences…", CommandIds.App.Preferences, Key.OemComma),
    };

    /// <summary>On macOS: sets the app menu and opens the songs Finder sends; does nothing elsewhere.</summary>
    public static void Install(Application app, IClassicDesktopStyleApplicationLifetime desktop, MainWindow first)
    {
        if (!OperatingSystem.IsMacOS()) return;
        NativeMenu.SetMenu(app, BuildAppMenu(id => App.HandOverTarget(desktop, first)?.CommandTable.Run(id)));
        if (app.TryGetFeature<IActivatableLifetime>() is { } lifetime) OpenFinderSongs(lifetime, desktop, first);
    }

    internal static NativeMenu BuildAppMenu(Action<string> run)
    {
        var menu = new NativeMenu();
        foreach (var (header, id, key) in AppMenuRows)
        {
            var item = new NativeMenuItem(header);
            if (key != Key.None) item.Gesture = new KeyGesture(key, KeyModifiers.Meta);
            item.Click += (_, _) => run(id);
            menu.Items.Add(item);
            menu.Items.Add(new NativeMenuItemSeparator());
        }
        return menu;
    }

    // A song that starts the app arrives before the first window is on screen: it waits, then takes the empty start-up song's place.
    private static void OpenFinderSongs(IActivatableLifetime lifetime, IClassicDesktopStyleApplicationLifetime desktop, MainWindow first)
    {
        var waiting = new List<string>();
        var shown = false;
        first.Opened += (_, _) =>
        {
            shown = true;
            for (var i = 0; i < waiting.Count; i++)
                if (i == 0) _ = App.OpenStartupFileAndTrace(first, waiting[i]); else OpenFinderSong(desktop, first, waiting[i]);
            waiting.Clear();
        };
        lifetime.Activated += (_, e) =>
        {
            if (e is not FileActivatedEventArgs files) return;
            foreach (var item in files.Files)
            {
                if (item.TryGetLocalPath() is not { Length: > 0 } path) continue;
                Services.Log.Trace.Write(Services.Log.Trace.Ui, "finder open: " + path);
                if (shown) OpenFinderSong(desktop, first, path); else waiting.Add(path);
            }
        };
    }

    /// <summary>True when "Open songs from Finder in" (stored as OpenFromExplorer, the same setting as on Windows) says a new window.</summary>
    internal static bool OpensInNewWindow(string? openFromExplorer) => string.Equals(openFromExplorer, "A new window", StringComparison.OrdinalIgnoreCase);

    // A song from Finder follows that setting as an Explorer double-click does on Windows: a new tab of the active window, or a window of its own.
    private static void OpenFinderSong(IClassicDesktopStyleApplicationLifetime desktop, MainWindow first, string path)
    {
        if (OpensInNewWindow(first.Settings?.Settings.General.OpenFromExplorer)) OpenInOwnWindow(App.HandOverTarget(desktop, first) ?? first, path);
        else App.OpenHandOver(desktop, first, path);
    }

    /// <summary>A new main window beside <paramref name="source"/> (same settings, window list and playback) whose start-up song becomes <paramref name="path"/>.</summary>
    internal static MainWindow OpenInOwnWindow(MainWindow source, string path)
    {
        var window = new MainWindow(source.Settings, source.Windows, playback: source.Playback) { RequestedThemeVariant = source.RequestedThemeVariant };
        window.Opened += (_, _) => _ = App.OpenStartupFileAndTrace(window, path);
        Services.Log.Trace.Write(Services.Log.Trace.Ui, "finder open in a new window: " + path);
        window.Show();
        return window;
    }
}
