using NAudio.Wave;
using TabForge.Audio.Contracts;
using TabForge.Platform;

namespace TabForge.Features.DrumsToTab;

// Owns: Listen in the Audio to drum tab window: plays a stretch of the recording on the default output, so the preview tab can be
//   heard against its source. One stretch at a time; Stop or Dispose ends it. Outside the song's audio engine on purpose: nothing is in the
//   song yet.
// Does not own: opening the output (PreviewOutputs), the decoders, or the playhead drawn over the preview (the window, from Position).
// Tests: DrumPreviewPlayerTests.
public sealed class DrumPreviewPlayer : IDisposable
{
    private readonly Func<ISampleProvider, IWavePlayer> _open;
    private IWavePlayer? _out;
    private Stretch? _stretch;

    public DrumPreviewPlayer() : this(PreviewOutputs.Open) { }

    /// <param name="open">Opens the output for a source (tests give one without a sound card).</param>
    internal DrumPreviewPlayer(Func<ISampleProvider, IWavePlayer> open) => _open = open;

    public bool Playing => _out?.PlaybackState == PlaybackState.Playing && _stretch is { Done: false };

    /// <summary>Seconds played since the stretch started (0 when stopped).</summary>
    public double Position => Playing ? _stretch!.Seconds : 0;

    /// <summary>Plays <paramref name="seconds"/> of <paramref name="file"/> from <paramref name="startSec"/>; throws when the file cannot be read.</summary>
    public void Play(string file, double startSec, double seconds)
    {
        Stop();
        _stretch = new Stretch(file, Math.Max(0, startSec), seconds);
        try
        {
            _out = _open(_stretch);
            _out.Play();
        }
        catch { Stop(); throw; }
    }

    public void Stop()
    {
        var output = _out;
        _out = null;
        output?.Stop();
        output?.Dispose();   // no more reads after this
        _stretch?.Dispose();
        _stretch = null;
    }

    public void Dispose() => Stop();

    // The stretch as a source: the portable decoders first, NAudio's reader for the rest, as everywhere a recording is read.
    private sealed class Stretch : ISampleProvider, IDisposable
    {
        private readonly IAudioDecoder? _decoder;
        private readonly AudioFileReader? _reader;
        private readonly long _take;   // samples, all channels
        private long _read;
        private volatile bool _done;

        public Stretch(string file, double startSec, double seconds)
        {
            var start = TimeSpan.FromSeconds(startSec);
            _decoder = AudioDecoders.TryOpenManaged(file);
            if (_decoder is not null)
            {
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_decoder.SampleRate, _decoder.Channels);
                if (start > TimeSpan.Zero) _decoder.Seek(start);
            }
            else
            {
                AudioDecoders.ThrowIfUnreadableHere(file);
                _reader = new AudioFileReader(file) { CurrentTime = start };
                WaveFormat = _reader.WaveFormat;
            }
            _take = (long)(seconds * WaveFormat.SampleRate) * WaveFormat.Channels;
        }

        public WaveFormat WaveFormat { get; }
        public bool Done => _done;
        public double Seconds => Interlocked.Read(ref _read) / (double)(WaveFormat.SampleRate * WaveFormat.Channels);

        public int Read(float[] buffer, int offset, int count)
        {
            var want = (int)Math.Min(count, _take - _read);
            var got = want <= 0 ? 0 : _decoder?.Read(buffer, offset, want) ?? _reader!.Read(buffer, offset, want);
            if (got <= 0) { _done = true; return 0; }
            Interlocked.Add(ref _read, got);
            return got;
        }

        public void Dispose() { _decoder?.Dispose(); _reader?.Dispose(); }
    }
}
