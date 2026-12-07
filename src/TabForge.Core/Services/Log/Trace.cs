
using TabForge.Services.Files;

namespace TabForge.Services.Log;

// Owns: the opt-in debug trace switch and its output to the diagnostics folder (or to a forwarder: the Low-integrity import worker's lines go to the app).
// Does not own: the traced code; errors.log is ErrorLog's; the worker's log frames (ImportWorker).
// Tests: ImportWorkerLowIntegrityTests (forwarding).
/// <summary>
/// One opt-in debug switch: <c>TABFORGE_TRACE=area,area</c> (areas: playback, engine, layout, import, ui, or all).
/// Traces go to the user diagnostics folder (%LOCALAPPDATA%\TabForge\Diagnostics\trace-&lt;area&gt;.log), bounded in size.
/// The older one-off hooks keep working as aliases: TABFORGE_MIDI_LOG (playback), TABFORGE_LAYOUT_LOG (layout) and
/// TABFORGE_CAPTION_LOG (ui) still write where they always did; the TF_* probe variables are unchanged.
/// Read once at start-up; when the variable is unset nothing is traced and nothing is written.
/// </summary>
internal static class Trace
{
    public const string Variable = "TABFORGE_TRACE";
    public const string Playback = "playback";
    public const string Engine = "engine";
    public const string Layout = "layout";
    public const string Import = "import";
    public const string Ui = "ui";

    private static readonly IReadOnlyList<string> KnownAreas = new[] { Playback, Engine, Layout, Import, Ui };
    private static readonly HashSet<string> Enabled = ParseAreas(Environment.GetEnvironmentVariable(Variable));

    /// <summary>The areas named in a TABFORGE_TRACE value (comma/semicolon/space separated, case-insensitive; "all" = every area).</summary>
    internal static HashSet<string> ParseAreas(string? value)
    {
        var areas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value)) return areas;
        foreach (var part in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("all", StringComparison.OrdinalIgnoreCase)) areas.UnionWith(KnownAreas);
            else if (KnownAreas.Contains(part, StringComparer.OrdinalIgnoreCase)) areas.Add(part.ToLowerInvariant());
        }
        return areas;
    }

    /// <summary>True when TABFORGE_TRACE names this area.</summary>
    public static bool IsOn(string area) => Enabled.Contains(area);

    /// <summary>The trace file for an area (or a named capture inside it) in the user diagnostics folder.</summary>
    public static string PathFor(string area) => FilePathPolicy.DefaultDiagnosticsPath($"trace-{area}.log");

    private static Action<string, string, bool>? _forward;

    /// <summary>
    /// Sends every line to <paramref name="forward"/> (area, line, is an error) instead of the files; null writes the files again. The Windows import
    /// worker runs at Low integrity and may not write into the profile, so it hands its lines to the app, which writes them (ImportWorker).
    /// </summary>
    internal static void ForwardTo(Action<string, string, bool>? forward) => Volatile.Write(ref _forward, forward);

    /// <summary>True when <paramref name="area"/> is one of the trace areas.</summary>
    internal static bool IsKnownArea(string area) => KnownAreas.Contains(area, StringComparer.Ordinal);

    /// <summary>Records a swallowed error: always into errors.log, and into the area's trace file too when the area is on. Never throws.</summary>
    public static void Error(string area, string line)
    {
        if (Volatile.Read(ref _forward) is { } forward) { Forward(forward, area, line, true); return; }
        ErrorLog.Sink.Write(area, line);
        Write(area, line);
    }

    private static void Forward(Action<string, string, bool> forward, string area, string line, bool error)
    {
        try { forward(area, line, error); }
        catch (Exception ex) // Not logged: the log cannot log its own failure
        {
            System.Diagnostics.Debug.WriteLine($"{Variable} forward failed: {ex.Message}");
        }
    }

    /// <summary>Appends one time-stamped line to the area's trace file when the area is on. Never throws.</summary>
    public static void Write(string area, string line)
    {
        if (!IsOn(area)) return;
        if (Volatile.Read(ref _forward) is { } forward) { Forward(forward, area, line, false); return; }
        try { DiagnosticFileService.AppendCappedLine(PathFor(area), $"{DateTime.Now:HH:mm:ss.fff} {line}", InputLimits.MaxLayoutLogBytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) // Not logged: the log cannot log its own failure
        {
            System.Diagnostics.Debug.WriteLine($"{Variable} write failed: {ex.Message}");
        }
    }
}
