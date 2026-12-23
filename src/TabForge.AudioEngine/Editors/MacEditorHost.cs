using System.Runtime.InteropServices;
using TabForge.Audio.Contracts.Midi;
using TabForge.Audio.Contracts.Platform;
using TabForge.AudioEngine.Plugins;

namespace TabForge.AudioEngine.Editors;

// Owns: the plug-in editor windows on macOS: one Cocoa window per plug-in in this (engine) process, whose NSView the plug-in attaches to (VST3 NSView,
//   CLAP cocoa), and the main-thread loop that runs them and the main run loop plug-ins need for their timers.
// Does not own: the native windows (native/tfportable/tfwindow_mac.mm), docking into TabForge's FX window (macOS has no windows shared between processes:
//   an editor always gets its own window), the generic parameter panel.
// Tests: the mac-plugins workflow (--native-editor) opens, resizes, closes and reopens real editors on a Mac.
// Threads: the process's main thread only (never the audio thread).
// Failure: Show returns false (the window is closed again) when the plug-in has no Cocoa view or attaching fails.

/// <summary>Plug-in editor windows on macOS (Cocoa), run on the engine's main thread.</summary>
public sealed class MacEditorHost : IPluginEditorHost
{
    private const int WaitMs = 10;
    /// <summary>The window's size until the attached view reports its own; it is resized before it is shown.</summary>
    private const int StartWidth = 400, StartHeight = 300;

    private sealed class Editor
    {
        public required nint Window { get; init; }
        public required EditorRate Rate { get; init; }
        public (int W, int H) Size;
        public (int X, int Y) Place;
        public Action<int, int>? Sized, Moved, ResizeHandler;
    }

    private readonly TfPortable _library;
    private readonly EngineLogWriter _log;
    private readonly Dictionary<IPluginInstance, Editor> _open = new(ReferenceEqualityComparer.Instance);
    private bool _dockedNoted;

    public MacEditorHost(TfPortable library, EngineLogWriter log) => (_library, _log) = (library, log);

    public bool IsSupported => true;
    public string UnsupportedReason => "";
    public Action? UserClosed { get; set; }
    public int OpenCount => _open.Count;
    public Func<IPluginInstance, long>? ProcessCalls { get; set; }

    public bool Show(IPluginInstance plugin, string title, IntPtr owner, bool dark, bool docked = false, bool onTop = false, Action<int, int>? sized = null,
        (int X, int Y)? place = null, Action<int, int>? moved = null)
    {
        if (docked && !_dockedNoted) { _dockedNoted = true; _log.Write("editor: docking is not offered on this system; the editor opens in its own window"); }
        if (_open.TryGetValue(plugin, out var existing)) { _library.WindowShow(existing.Window); return true; }
        if (!plugin.HasEditor) { _log.Write($"editor: {EditorDiagnostics.Describe(plugin)} offers no Cocoa editor view"); return false; }
        var window = _library.WindowOpen(title, StartWidth, StartHeight, dark, onTop, place);
        if (window == 0) { _log.Write("editor: the Cocoa window was not created"); return false; }
        (int Width, int Height)? size = null;
        try { size = plugin.OpenEditor(_library.WindowView(window)); }
        catch (Exception ex) { _log.Write($"editor open failed: {ex.Message}"); }
        if (size is not { } own)
        {
            _log.Write($"editor: {EditorDiagnostics.Describe(plugin)} did not attach to the Cocoa window");
            _library.WindowClose(window);
            return false;
        }
        _library.WindowSize(window, own.Width, own.Height);
        var state = _library.WindowState(window);
        var editor = new Editor { Window = window, Rate = new EditorRate(title, plugin), Size = own, Place = (state.X, state.Y), Sized = sized, Moved = moved };
        _open[plugin] = editor;
        sized?.Invoke(own.Width, own.Height);
        if (plugin is IEditorResizeSource source)
        {
            editor.ResizeHandler = (w, h) => OnPluginResize(plugin, editor, w, h);
            source.ResizeRequested += editor.ResizeHandler;
        }
        _library.WindowShow(window);
        _log.Write($"editor open: '{title}' {EditorDiagnostics.Describe(plugin)} {own.Width}x{own.Height} host=cocoa-floating runtime='{RuntimeInformation.FrameworkDescription}'");
        return true;
    }

    /// <summary>The plug-in asked for another size: the window follows, then the view is told.</summary>
    private void OnPluginResize(IPluginInstance plugin, Editor editor, int width, int height)
    {
        if (Math.Abs(editor.Size.W - width) <= 1 && Math.Abs(editor.Size.H - height) <= 1) return;
        editor.Size = (width, height);
        _library.WindowSize(editor.Window, width, height);
        TellSize(plugin, width, height);
        editor.Sized?.Invoke(width, height);
    }

    private void TellSize(IPluginInstance plugin, int width, int height)
    {
        if (plugin is not IEditorSizeSink sink) return;
        try { sink.SetEditorSize(width, height); } catch (Exception ex) { _log.Write($"editor size failed: {ex.Message}"); }
    }

    /// <summary>Presses the close button of a plug-in's window (the build machine's check of the user's close).</summary>
    public void AskClose(IPluginInstance plugin) { if (_open.TryGetValue(plugin, out var editor)) _library.WindowAskClose(editor.Window); }

    /// <summary>The plug-in's view goes first (it takes its own view out of the window), then the window.</summary>
    public void CloseFor(IPluginInstance plugin)
    {
        if (!_open.Remove(plugin, out var editor)) return;
        if (plugin is IEditorResizeSource source && editor.ResizeHandler is { } handler)
            try { source.ResizeRequested -= handler; } catch (Exception ex) { _log.Write($"editor resize unsubscribe failed: {ex.Message}"); }
        try { plugin.CloseEditor(); } catch (Exception ex) { _log.Write($"editor close failed: {ex.Message}"); }
        _library.WindowClose(editor.Window);
    }

    public void CloseAll()
    {
        foreach (var plugin in _open.Keys.ToList()) CloseFor(plugin);
        UserClosed = null;
    }

    /// <summary>Main thread, ~30 times a second: what the user did to the windows, the plug-ins' editor idle (meters, resize requests) and the diagnostics lines.</summary>
    public void Idle()
    {
        foreach (var (plugin, editor) in _open.ToList())
        {
            var state = _library.WindowState(editor.Window);
            if (state.CloseAsked)
            {
                CloseFor(plugin);
                try { UserClosed?.Invoke(); } catch (Exception ex) { _log.Write($"editor closed handler failed: {ex.Message}"); }
                continue;
            }
            if (editor.Place != (state.X, state.Y)) { editor.Place = (state.X, state.Y); editor.Moved?.Invoke(state.X, state.Y); }
            if (state.Width > 0 && state.Height > 0 && editor.Size != (state.Width, state.Height))
            {
                editor.Size = (state.Width, state.Height);
                TellSize(plugin, state.Width, state.Height);
                editor.Sized?.Invoke(state.Width, state.Height);
            }
            try { plugin.EditorIdle(); } catch (Exception ex) { _log.Write($"editor idle failed: {ex.Message}"); }
            if (editor.Rate.Tick(() => ProcessCalls?.Invoke(plugin) ?? -1) is { } line) _log.Write(line);
        }
    }

    /// <summary>One turn of the main loop: the ~30 Hz idle, then up to 10 ms in the Cocoa event loop, which also runs the plug-ins' own timers.</summary>
    public bool PumpOnce(ref long lastIdle, Func<bool>? idle, int quietWaitMs = 33, IntPtr alsoWake = default)
    {
        if (System.Diagnostics.Stopwatch.GetElapsedTime(lastIdle).TotalMilliseconds >= EditorWindows.IdleIntervalMs)
        {
            lastIdle = System.Diagnostics.Stopwatch.GetTimestamp();
            Idle();
            if (idle is not null && !idle()) return false;
        }
        _library.WindowPump(WaitMs);
        return true;
    }
}
