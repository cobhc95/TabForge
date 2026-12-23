using System.Text;

namespace TabForge.Audio.Contracts.Platform;

// Owns: the calls of tfportable's plug-in editor windows (macOS builds of the library only, native/tfportable/tfwindow_mac.mm).
// Does not own: which plug-in is in which window (AudioEngine/Editors/MacEditorHost.cs).
// Threads: the process's main thread only.
public sealed unsafe partial class TfPortable
{
    /// <summary>True when this build of the library can open editor windows (macOS).</summary>
    public bool HasWindows => Has("tf_window_begin");

    /// <summary>Opens a hidden window with a content area of the given size in points; zero when it cannot. <paramref name="place"/>: from the main screen's top left, ignored when no screen shows it.</summary>
    public nint WindowOpen(string title, int width, int height, bool dark, bool onTop, (int X, int Y)? place)
    {
        var text = Encoding.UTF8.GetBytes(title + "\0");
        fixed (byte* titlePtr = text)
            return ((delegate* unmanaged[Cdecl]<byte*, int, int, int, int, int, int, int, nint>)Fn("tf_window_open"))(
                titlePtr, width, height, dark ? 1 : 0, onTop ? 1 : 0, place is null ? 0 : 1, place?.X ?? 0, place?.Y ?? 0);
    }

    /// <summary>The NSView the plug-in attaches to.</summary>
    public nint WindowView(nint window) => ((delegate* unmanaged[Cdecl]<nint, nint>)Fn("tf_window_view"))(window);
    public void WindowShow(nint window) => ((delegate* unmanaged[Cdecl]<nint, void>)Fn("tf_window_show"))(window);
    public void WindowSize(nint window, int width, int height) => ((delegate* unmanaged[Cdecl]<nint, int, int, void>)Fn("tf_window_size"))(window, width, height);

    /// <summary>The window's content size and place, and whether its close button was pressed (it stays open until <see cref="WindowClose"/>).</summary>
    public (int Width, int Height, int X, int Y, bool CloseAsked) WindowState(nint window)
    {
        int width = 0, height = 0, x = 0, y = 0;
        var closed = ((delegate* unmanaged[Cdecl]<nint, int*, int*, int*, int*, int>)Fn("tf_window_state"))(window, &width, &height, &x, &y) != 0;
        return (width, height, x, y, closed);
    }

    public void WindowAskClose(nint window) => ((delegate* unmanaged[Cdecl]<nint, void>)Fn("tf_window_ask_close"))(window);
    public void WindowClose(nint window) => ((delegate* unmanaged[Cdecl]<nint, void>)Fn("tf_window_close"))(window);

    /// <summary>Handles the waiting window events and run-loop work, waiting up to <paramref name="waitMs"/> for the first.</summary>
    public void WindowPump(int waitMs) => ((delegate* unmanaged[Cdecl]<int, void>)Fn("tf_window_pump"))(waitMs);
}
