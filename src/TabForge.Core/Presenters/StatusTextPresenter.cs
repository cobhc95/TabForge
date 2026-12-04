// Owns: the status bar's texts from plain state: the position line (the playhead's bar.beat and time while the transport runs, else the editing cursor
//       with the time at it, and the audio-track hint), the bar's written:expected duration with its marked state and tooltip, the time signature and key labels,
//       and the tempo readout's text.
// Does not own: the text controls, the marked-bar brush, the master readout's change check, the playhead and selection (the caller reads them),
//       or the tempo map and bar analysis (MusicTime decides those).
// Tests: no dedicated test class.
using TabForge.Models;
using TabForge.Services.Bars;
using TabForge.Services.Editing;
using TabForge.Services.Hotkeys;
using TabForge.Services.Music;

namespace TabForge.Presenters;

/// <summary>The window state the status bar text is built from; the caller reads it on the UI thread. A struct, so the per-frame status update allocates no box.</summary>
/// <param name="Project">The song whose bars are shown.</param>
/// <param name="SelectedTrack">The track the editing cursor is on, or null when there is none.</param>
/// <param name="TransportRunning">True while the transport plays; the status then shows the playhead.</param>
/// <param name="PlayheadBar">The playhead's bar (zero based), or -1 when there is no playhead.</param>
/// <param name="PlayheadCell">The playhead's cell (zero based).</param>
/// <param name="SelectedBar">The editing cursor's bar (zero based).</param>
/// <param name="SelectedCell">The editing cursor's cell (zero based).</param>
/// <param name="TimeSec">The performed time in seconds at the shown position (the playhead, else the cursor); NaN shows no time.</param>
public readonly record struct StatusTextInput(
    SongProject Project,
    TrackModel? SelectedTrack,
    bool TransportRunning,
    int PlayheadBar,
    int PlayheadCell,
    int SelectedBar,
    int SelectedCell,
    double TimeSec = double.NaN);

/// <summary>The texts the status bar shows for one <see cref="StatusTextInput"/>.</summary>
public readonly record struct StatusTextReadout(
    string PositionText,
    string BarStateText,
    bool BarStateMarked,
    string BarStateTooltip,
    string TimeSignatureText,
    string KeyText,
    int Tempo);

/// <summary>
/// The status bar's texts. <see cref="Compose"/> decides what each text says; <see cref="MasterInfoText"/> formats the master readout line.
/// Thread: UI thread only (the caller passes plain values read there).
/// </summary>
public static class StatusTextPresenter
{
    private const string MarkedBarTooltip = "This bar is incomplete or too long for its time signature";
    private const string PlainBarTooltip = "Bar duration: written : expected";

    /// <summary>The status texts for the given window state. Playing shows the playhead; a stopped transport shows the editing cursor.</summary>
    public static StatusTextReadout Compose(StatusTextInput input)
    {
        var project = input.Project;
        var track = input.SelectedTrack;
        // While the transport runs the status shows the playing position (like the standard LCD), not the editing cursor.
        var playing = input.TransportRunning && input.PlayheadBar >= 0;
        var shownBar = playing ? Math.Clamp(input.PlayheadBar, 0, Math.Max(0, BarRangeEditor.MaxMeasures(project) - 1)) : input.SelectedBar;
        var shownCell = playing ? Math.Max(0, input.PlayheadCell) : input.SelectedCell;
        // The bar's actual:theoretical duration; the time signature and key come from the bar, or the song where the bar sets none.
        var bar = MusicTime.BarOf(project, shownBar);
        var numerator = bar?.TimeSigNum ?? project.TimeSignatureNumerator;
        var denominator = bar?.TimeSigDenom ?? project.TimeSignatureDenominator;
        var time = double.IsNaN(input.TimeSec) ? "" : $"  ·  {TimeText(input.TimeSec)}";
        var barText = playing
            ? $"Bar {shownBar + 1}.{BeatOf(shownCell, Math.Max(1, MusicTime.BarSlots(project, shownBar)), numerator)}"   // bar.beat of the playhead
            : $"Bar {shownBar + 1}";
        var positionText = track is null ? "No track"
            : playing ? $"{barText}{time}  ·  {track.Name}"
            : track.IsAudio ? $"{track.Name}  ·  {EditorGuard.Message}"   // nothing to edit on an audio track: the hint replaces the cursor
            : $"{barText}{time}  ·  {track.Name}  ·  cell {shownCell + 1}";
        var state = MusicTime.AnalyzeBar(project, shownBar, track);
        var shownKey = bar?.KeySignature ?? project.KeySignature;
        var shownKeyMinor = bar?.KeySignatureMinor ?? project.KeySignatureMinor;

        return new StatusTextReadout(
            PositionText: positionText,
            BarStateText: $"{numerator}/{denominator}  {state.Used:0.##}:{state.Slots}",
            BarStateMarked: state.Marked,
            BarStateTooltip: state.Marked ? MarkedBarTooltip : PlainBarTooltip,
            TimeSignatureText: $"{numerator}/{denominator}",
            KeyText: KeyNames.Short(shownKey, shownKeyMinor),
            Tempo: MusicTime.TempoAt(project, shownBar));
    }

    /// <summary>The tempo readout: the quarter note and its tempo, followed by the divider before the scale readout.</summary>
    public static string TempoText(int tempo) => $"♩={tempo}  ·";

    /// <summary>Minutes, seconds and tenths ("0:32.4"); a negative time reads as zero.</summary>
    public static string TimeText(double seconds)
    {
        var tenths = (long)(Math.Max(0, seconds) * 10 + 1e-6);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{tenths / 600}:{tenths / 10 % 60:00}.{tenths % 10}");
    }

    /// <summary>The 1-based beat of a cell: the bar's slots split evenly into the time signature's beats.</summary>
    private static int BeatOf(int cell, int slots, int beats) => Math.Clamp(cell * Math.Max(1, beats) / slots, 0, Math.Max(1, beats) - 1) + 1;
}
