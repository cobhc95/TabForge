using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using System.Collections.Generic;
using TabForge.Avalonia.Views.Docking;
using TabForge.Avalonia.Platform;
using TabForge.Presenters;
using TabForge.Services.Hotkeys;
using TabForge.Avalonia.Commands;
using TabForge.Avalonia.Metrics;

namespace TabForge.Avalonia;

// Owns: the menu row (the menu bar plus MenuRowToggles docked right): the top-level menus in the app's order, filled from MainMenuTable.Groups, each item tagged with its
//   command id, enabled when MainWindowCommands has a handler for it, showing its hotkey as gesture text (re-read from the live hotkeys when a menu
//   opens); the View menu's Layouts and Panels items (DockViewMenus) above
//   its Reset all panels row; submenus (a row with Children) built from the same table, any depth.
// Does not own: the rows (MainMenuTable in Core), the handlers (MainWindowCommands), the dialogs, or the Layouts and Panels rows (DockViewMenus).
// Tests: TabForge.Avalonia.Tests.MainWindowMenuTests.
/// <summary>Builds the Avalonia main menu from the Core menu table.</summary>
public static class MainWindowMenu
{
    /// <summary>The menu bar height.</summary>
    public const double BarHeight = 30;

    /// <summary>The narrowest menu row (DIP) that still shows the Piano / Tab pills beside the menus and the layout icons.</summary>
    public const double PillsMinRow = 1180;

    /// <summary>The command of the View menu row that the Layouts and Panels items sit above.</summary>
    private const string ResetPanelsCommandId = "View.ResetPanels";

    /// <summary>The top-level menus in the order the app shows them (the order of the menu skeleton).</summary>
    public static readonly IReadOnlyList<string> TopLevelOrder = new[] { "_File", "_Edit", "_Insert", "_Bar", "_Track", "_Note", "_Effects", "_View", "_Tools", "_Options", "_Help" };

    /// <param name="owner">The window the menus belong to (the development-only prompt and preview menus, not added to the release menu, open over it).</param>
    /// <param name="viewMenus">The Layouts and Panels items the View menu holds, before its Reset all panels row.</param>
    /// <param name="hotkeys">The hotkeys whose gesture text the rows show.</param>
    /// <returns>The menu row: the menu on the left, the layout toggles (MenuRowToggles) docked right.</returns>
    public static Control Build(MainWindowCommands commands, Window owner, DockViewMenus viewMenus, HotkeySettings hotkeys, Control? modePills = null, MainWindowFile? files = null)
    {
        var groups = MainMenuTable.Groups;
        var unknown = groups.Select(g => g.Menu).Distinct().Except(TopLevelOrder).ToList();
        if (unknown.Count > 0) throw new InvalidOperationException($"MainMenuTable names menus the window does not list: {string.Join(", ", unknown)}.");
        // The bar: 30 px on the panel colour with a soft 1 px bottom line; top-level headers 16 px in, and the same inset after the label (AvaloniaMenuTemplates centres it).
        var menu = MenuStability.CreateMenu();
        menu.Name = "MainMenu"; menu[!Layoutable.HeightProperty] = new DynamicResourceExtension(UiDensityResources.MenuInnerHeight); menu.Margin = new global::Avalonia.Thickness(8, 0, 0, 0);
        menu[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("PanelBackground");
        var toggles = Views.MenuRowToggles.Build(commands);
        DockPanel.SetDock(toggles, Dock.Right);
        if (modePills is not null) DockPanel.SetDock(modePills, Dock.Right);   // added after the layout icons, so it sits just left of them
        var menuRow = new Border
        {
            Name = "MainMenuRow", BorderThickness = new global::Avalonia.Thickness(0, 0, 0, 1),
            Child = new DockPanel { LastChildFill = true, Children = { toggles } },
        };
        var dock = (DockPanel)menuRow.Child!;
        if (modePills is not null) dock.Children.Add(modePills);
        dock.Children.Add(menu);
        // The menus keep priority: a row narrower than PillsMinRow hides the pills.
        if (modePills is not null) menuRow.SizeChanged += (_, e) => modePills.IsVisible = e.NewSize.Width >= PillsMinRow;
        menuRow[!Layoutable.HeightProperty] = new DynamicResourceExtension(UiDensityResources.MenuBarHeight);
        menuRow[!Border.BackgroundProperty] = new DynamicResourceExtension("PanelBackground");
        menuRow[!Border.BorderBrushProperty] = new DynamicResourceExtension("SoftBorder");
        foreach (var name in TopLevelOrder)
        {
            // Vertical padding 0 keeps the bar height; the side insets are the shared top-level inset (AvaloniaMenuTemplates). The menu itself starts
            //   8 DIP in so File's text stays 16 DIP from the window edge.
            var top = new MenuItem { Header = name, Padding = new global::Avalonia.Thickness(0), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Stretch };
            TabForge.Avalonia.Platform.HoverShade.Attach(top, hovered => top.Background = hovered ? TabForge.Avalonia.Platform.HoverShade.Brush(top) : global::Avalonia.Media.Brushes.Transparent);
            foreach (var row in groups.Where(g => g.Menu == name).SelectMany(g => g.Rows))
            {
                if (row.CommandId == ResetPanelsCommandId) foreach (var item in viewMenus.Items) top.Items.Add(item);
                top.Items.Add(ToElement(row, commands, hotkeys));
                if (row.CommandId == "File.OpenInNewTab" && files is not null)
                {
                    var recent = new MenuItem { Header = "Open Recent" };
                    top.Items.Add(recent);
                    top.SubmenuOpened += (_, e) =>
                    {
                        if (e.Source == top) RefreshRecent(recent, files);
                    };
                }
            }
            // Gesture text is re-read from the live hotkeys (the window's HotkeyTip source) each time the menu opens, so a changed shortcut shows at once.
            top.SubmenuOpened += (_, _) => { RefreshGestures(top, Platform.Controls.HotkeyTip.GetSource(top)?.Invoke() ?? hotkeys); RefreshChecks(top, commands); };
            menu.Items.Add(top);
        }
        return menuRow;
    }

    internal static void RefreshRecent(MenuItem menu, MainWindowFile files)
    {
        menu.Items.Clear();
        var paths = files.Recent.Paths;
        menu.IsEnabled = paths.Count > 0;
        foreach (var path in paths)
        {
            var name = System.IO.Path.GetFileName(path);
            var duplicate = paths.Any(other => other != path && System.IO.Path.GetFileName(other) == name);
            var item = new MenuItem { Header = (duplicate ? path : name).Replace("_", "__") };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => _ = files.OpenRecent(path);
            menu.Items.Add(item);
        }
        if (!menu.IsEnabled) return;
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Clear Recent Files" };
        clear.Click += (_, _) => files.Recent.Clear();
        menu.Items.Add(clear);
    }

    /// <summary>The gesture a menu item shows beside its caption: the hotkey's display text as a key gesture (display only; the window's keyboard runs the key).</summary>
    public static KeyGesture? GestureOf(string commandId, HotkeySettings hotkeys) => GestureOfText(HotkeyCatalog.DisplayAll(hotkeys, commandId));

    /// <summary>The gesture for display text such as "Ctrl+Shift+V", or null when the text is empty or is not a key gesture.</summary>
    public static KeyGesture? GestureOfText(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        // Several gestures joined ("T, Ctrl") or a punctuation key the parser has no name for ("[", "/") show no gesture text;
        // they are skipped here so the start-up menu build does not throw and catch for them.
        var last = text[(text.LastIndexOf('+') + 1)..];
        if (text.Contains(", ", StringComparison.Ordinal) || (last.Length == 1 && char.IsPunctuation(last[0]))) return null;
        // macOS display text ("⇧⌘S") is not parser text either; the menu shows it through its gesture text.
        if (text.AsSpan().IndexOfAny("⌃⌥⇧⌘") >= 0) return null;
        // A digit key reads as a number, and the key parser maps "1" to the enum value 1 (Cancel): the parser's name for it is "D1".
        var key = text[(text.LastIndexOf('+') + 1)..];
        if (key.Length == 1 && char.IsDigit(key[0])) text = text[..^1] + "D" + key;
        try { return KeyGesture.Parse(text); }
        catch (Exception error) when (error is FormatException or ArgumentException)
        {
            // Display text the key parser does not read (several gestures joined, or a key name it lacks such as "[") shows no gesture text.
            return null;
        }
    }

    /// <summary>Sets every command item under <paramref name="parent"/> to show its current hotkey from <paramref name="hotkeys"/>.</summary>
    public static void RefreshGestures(MenuItem parent, HotkeySettings hotkeys)
    {
        foreach (var item in parent.Items.OfType<MenuItem>())
        {
            if (item.Tag is string id)
            {
                var shortcut = HotkeyCatalog.DisplayAll(hotkeys, id);
                item.InputGesture = GestureOfText(shortcut);
                AvaloniaMenuTemplates.SetGestureText(item, shortcut);
            }
            RefreshGestures(item, hotkeys);
        }
    }

    /// <summary>Sets the check of every row under <paramref name="parent"/> that follows a live value (notation, score page, zoom), so a change made anywhere shows.</summary>
    public static void RefreshChecks(MenuItem parent, IWindowCommandState commands)
    {
        foreach (var item in parent.Items.OfType<MenuItem>())
        {
            if (item.Tag is string id && commands.CheckStateOf(id) is { } on) item.IsChecked = on;
            RefreshChecks(item, commands);
        }
    }

    private static Control ToElement(MainMenuRow row, IWindowCommandDispatch commands, HotkeySettings hotkeys)
    {
        if (row.IsSeparator) return new Separator();
        if (row.IsSubmenu)
        {
            var submenu = new MenuItem { Header = row.Header };
            foreach (var child in row.Children!) submenu.Items.Add(ToElement(child, commands, hotkeys));
            return submenu;
        }
        var id = row.CommandId ?? throw new InvalidOperationException($"Main menu row '{row.Header}' has no command id.");
        var toggle = row.IsCheckable ? MenuItemToggleType.CheckBox : MenuItemToggleType.None;
        var shortcut = HotkeyCatalog.DisplayAll(hotkeys, id);
        var item = new MenuItem { Header = row.Header, Tag = id, ToggleType = toggle, IsEnabled = commands.Handles(id), InputGesture = GestureOfText(shortcut) };
        if (!item.IsEnabled) { ToolTip.SetTip(item, Views.ToolWindowParts.NotAvailableTip); ToolTip.SetShowOnDisabled(item, true); }
        AvaloniaMenuTemplates.SetGestureText(item, shortcut);
        item.Click += (_, _) => commands.Run(id);
        return item;
    }

}
