using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace TabForge.Avalonia.Shell.Win32;

// Owns: making one of our own windows unable to become the foreground window or to be listed by Alt+Tab (the internal playback benchmark's window,
//     so the owner's keys never reach it): the no-activate and tool-window extended styles, without the app-window one.
// Does not own: when a window is treated so (PerfPlay.Prepare), its place off screen or its taskbar entry (WindowMetrics, Window.ShowInTaskbar).
// Tests: TabForge.Avalonia.Tests.PerfPlayWindowTests (the style rule; the styles themselves need a real window).
internal static class WindowsNoActivate
{
    private const int GwlExStyle = -20;
    internal const long NoActivate = 0x08000000, ToolWindow = 0x00000080, AppWindow = 0x00040000;

    /// <summary>The extended style of a window that is never activated: Windows does not hand it the keyboard when the window in front closes, and Alt+Tab leaves it out.</summary>
    internal static long Styled(long exStyle) => (exStyle | NoActivate | ToolWindow) & ~AppWindow;

    /// <summary>Best effort: gives the window those styles; does nothing off Windows, without a handle, or for a handle that is not this process's window.</summary>
    internal static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (window.TryGetPlatformHandle() is not { } handle || handle.Handle == IntPtr.Zero) return;
        if (GetWindowThreadProcessId(handle.Handle, out var owner) == 0 || owner != (uint)Environment.ProcessId) return;
        var now = GetWindowLongPtr(handle.Handle, GwlExStyle).ToInt64();
        if (Styled(now) != now) SetWindowLongPtr(handle.Handle, GwlExStyle, new IntPtr(Styled(now)));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
