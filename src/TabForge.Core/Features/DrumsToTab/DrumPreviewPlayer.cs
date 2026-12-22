using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TabForge.Features.DrumsToTab;

// Owns: Listen in the Drums to tab window: plays a stretch of the recording on the default output (Windows), so the preview tab can be
//   heard against its source. One stretch at a time; Stop or Dispose ends it. Outside the song's audio engine on purpose: nothing is in the
//   song yet.
// Does not own: the playhead drawn over the preview (the window, from Position).
// Tests: none of its own.
public sealed class DrumPreviewPlayer : IDisposable
{
    private WaveOutEvent? _out;
    private AudioFileReader? _reader;
    private double _startSec;

    public static bool Available => OperatingSystem.IsWindows();

    public bool Playing => _out?.PlaybackState == PlaybackState.Playing;

    /// <summary>Seconds played since the stretch started (0 when stopped).</summary>
    public double Position => _reader is null || !Playing ? 0 : Math.Max(0, _reader.CurrentTime.TotalSeconds - _startSec);

    /// <summary>Plays <paramref name="seconds"/> of <paramref name="file"/> from <paramref name="startSec"/>; throws when the file cannot be read.</summary>
    public void Play(string file, double startSec, double seconds)
    {
        Stop();
        _reader = new AudioFileReader(file) { CurrentTime = TimeSpan.FromSeconds(Math.Max(0, startSec)) };
        _startSec = Math.Max(0, startSec);
        _out = new WaveOutEvent();
        _out.Init(new OffsetSampleProvider(_reader) { Take = TimeSpan.FromSeconds(seconds) });
        _out.Play();
    }

    public void Stop()
    {
        var output = _out;
        _out = null;
        output?.Stop();
        output?.Dispose();
        _reader?.Dispose();
        _reader = null;
    }

    public void Dispose() => Stop();
}
