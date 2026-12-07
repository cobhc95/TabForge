using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TabForge.Avalonia.Metrics;
using TabForge.Avalonia.Platform;
using Xunit;
using static TabForge.Avalonia.Tests.DialogTestKit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the UI scale of the surfaces that open in their own top-level (context menus, menu-bar submenus, flyouts, tooltips, combo
/// dropdowns, plain popups): opened from a window at a UI scale, the popup's content is drawn at that scale too.
/// Does not own: the window scale (UiScaleMatrixTests) or the menu timing (ContextMenuTests).
/// Tests: this class. With TABFORGE_SCALE_MATRIX_OUT set, every row is also appended to that file.
/// </summary>
public class UiScalePopupTests
{
    public static TheoryData<string, double> Surfaces()
    {
        var data = new TheoryData<string, double>();
        foreach (var surface in new[] { "AppContextMenu", "PlainContextMenu", "MenuBarSubmenu", "Flyout", "MenuFlyout", "ToolTip", "ComboDropdown", "Popup" })
            foreach (var scale in new[] { 0.8, 1.25, 1.5 })
                data.Add(surface, scale);
        return data;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Surfaces))]
    public void APopupOpenedFromAScaledWindowIsScaledToo(string surface, double scale)
    {
        // The same popup at scale 1 and at the scale: its top-level grows by the scale when its content is drawn at it (a text line's height rounds).
        var one = PopupSize(surface, 1.0);
        var scaled = PopupSize(surface, scale);
        var ratio = scaled.Width / one.Width;
        var line = $"{surface} | {scale:0.##} | popup {one.Width:0}x{one.Height:0} at 1, {scaled.Width:0}x{scaled.Height:0} at the scale | ratio {ratio:0.###}";
        if (Environment.GetEnvironmentVariable("TABFORGE_SCALE_MATRIX_OUT") is { Length: > 0 } path) File.AppendAllLines(path, new[] { line });
        Assert.True(Math.Abs(ratio - scale) < 0.04 && Math.Abs(scaled.Height / one.Height - scale) < 0.15, line);
    }

    private static Size PopupSize(string surface, double scale)
    {
        WindowUiScale.CurrentAppearance.UiScale = scale;
        var target = new Button { Content = "Target", Width = 120, Height = 30 };
        var window = new Window { Width = 500, Height = 400, Content = new StackPanel { Children = { target } } };
        try
        {
            window.Show();
            RunQueuedUiWork();
            var inner = Open(surface, target);
            for (var i = 0; i < 6; i++) { RunQueuedUiWork(); window.UpdateLayout(); }
            var host = TopLevel.GetTopLevel(inner);
            Assert.NotNull(host);
            host!.UpdateLayout();
            // A popup in its own top-level is measured by that top-level; one in the window's overlay layer by its drawn size there.
            if (!ReferenceEquals(host, window)) return host.ClientSize;
            var drawn = new Rect(inner.Bounds.Size).TransformToAABB(inner.TransformToVisual(host) ?? Matrix.Identity);
            return drawn.Size;
        }
        finally
        {
            window.Close();
            WindowUiScale.CurrentAppearance.UiScale = 1.0;
        }
    }
    // Opens the surface from the target and returns the control that is the popup's content.
    private static Control Open(string surface, Button target)
    {
        switch (surface)
        {
            case "AppContextMenu":
            case "PlainContextMenu":
                var menu = surface == "AppContextMenu" ? MenuStability.CreateContextMenu() : new ContextMenu();
                menu.Items.Add(new MenuItem { Header = "First item" });
                menu.Items.Add(new MenuItem { Header = "Second item" });
                target.ContextMenu = menu;
                menu.Open(target);
                RunQueuedUiWork();
                return menu.Items.OfType<MenuItem>().First();
            case "MenuBarSubmenu":
                var bar = MenuStability.CreateMenu();
                var top = new MenuItem { Header = "File" };
                top.Items.Add(new MenuItem { Header = "Open" });
                top.Items.Add(new MenuItem { Header = "Save" });
                bar.Items.Add(top);
                ((StackPanel)target.Parent!).Children.Insert(0, bar);
                RunQueuedUiWork();
                top.IsSubMenuOpen = true;
                RunQueuedUiWork();
                return top.Items.OfType<MenuItem>().First();
            case "Flyout":
                var flyout = new Flyout { Content = new TextBlock { Text = "Flyout content", Width = 150 } };
                flyout.ShowAt(target);
                return (Control)flyout.Content!;
            case "MenuFlyout":
                var menuFlyout = new MenuFlyout();
                menuFlyout.Items.Add(new MenuItem { Header = "Flyout item" });
                menuFlyout.ShowAt(target);
                RunQueuedUiWork();
                return menuFlyout.Items.OfType<MenuItem>().First();
            case "ToolTip":
                var tip = new TextBlock { Text = "A tooltip text" };
                ToolTip.SetTip(target, tip);
                ToolTip.SetIsOpen(target, true);
                RunQueuedUiWork();
                return tip;
            case "ComboDropdown":
                var combo = new ComboBox { Width = 150, ItemsSource = new[] { "One", "Two", "Three" } };
                ((StackPanel)target.Parent!).Children.Add(combo);
                RunQueuedUiWork();
                combo.IsDropDownOpen = true;
                RunQueuedUiWork();
                return combo.ContainerFromIndex(0) ?? throw new InvalidOperationException("no combo items");
            case "Popup":
                var popup = new Popup { PlacementTarget = target, Child = new Border { Width = 150, Height = 60 } };
                ((StackPanel)target.Parent!).Children.Add(popup);
                popup.IsOpen = true;
                RunQueuedUiWork();
                return popup.Child!;
            default: throw new ArgumentOutOfRangeException(nameof(surface));
        }
    }
}
