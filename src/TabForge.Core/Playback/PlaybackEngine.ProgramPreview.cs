using TabForge.Audio.Contracts;
using TabForge.Models;

namespace TabForge.Playback;

/// <summary>
/// Owns: a temporary per-channel program the running playback uses instead of the score's (instrument picker preview), kept through loop restarts and partial timeline refreshes, dropped when a start, a seek rebuild or a loop-wrap recompile compiles the song again.
/// Does not own: the preview programs themselves (PlaybackEngineProgramPreview) or the document (nothing is edited, so no dirty mark or undo entry). Tests: InstrumentChoiceTests.
/// </summary>
public sealed partial class PlaybackEngine
{
    private readonly PlaybackEngineProgramPreview _programPreview = new();

    /// <summary>The channel's preview program, or -1 when none is active.</summary>
    public int ProgramPreviewOf(int channel) => _programPreview.Of(channel);

    /// <summary>Switches the channel's sound now (a stopped song has nothing to switch: the caller auditions a note); loop restarts and seeks keep it until <see cref="EndProgramPreview"/>.</summary>
    public void BeginProgramPreview(SongProject project, int deviceId, int channel, int program)
    {
        var ch = channel & 0x0F;
        _programPreview.Set(ch, MidiLimits.Clamp(program));
        PushChannelProgram(project, deviceId, ch);
    }

    /// <summary>Drops the preview and (unless resend is false) sends the song's own program again, on every channel when stopped (an audition note moved some channel's sound).</summary>
    public void EndProgramPreview(SongProject project, int deviceId, int channel, bool resend = true)
    {
        var ch = channel & 0x0F;
        _programPreview.Set(ch, -1);
        if (!resend) return;
        if (_running) PushChannelProgram(project, deviceId, ch);
        else SendSetupFromProject(project);
    }

    private void PushChannelProgram(SongProject project, int deviceId, int channel) =>
        PushChannelState(project, (e, _) => e.DeviceId == deviceId && (e.Status & 0x0F) == channel && (e.Status & 0xF0) == MidiStatus.ProgramChange, send: true);
}
