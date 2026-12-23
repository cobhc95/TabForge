using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NAudio.Wave;
using TabForge.Audio.Contracts.Platform;

namespace TabForge.Platform.Portable;

// Owns: one short preview played on the default output through tfportable (miniaudio), for the app process.
// Does not own: the song's sound (the audio engine's MiniaudioOut) or what is played (DrumPreviewPlayer).
// Threads: made, started and disposed on one thread at a time; the source is read on miniaudio's audio thread. Dispose waits for a running callback.
// Tests: DrumPreviewPlayerTests (on miniaudio's null device, when the library is present).
/// <summary>The preview output of Linux and macOS.</summary>
internal sealed unsafe class PortablePreviewOutput : IWavePlayer
{
    private const int PeriodFrames = 1024;   // about 20 ms: a preview needs no low latency
    private readonly TfPortable _library;
    private readonly ISampleProvider _source;
    private readonly float[] _block;
    private readonly int _channels;
    private GCHandle _self;
    private nint _context, _stream;
    private volatile PlaybackState _state = PlaybackState.Stopped;

    /// <param name="nullDevice">True: miniaudio's null backend, which plays to nowhere (tests).</param>
    public PortablePreviewOutput(TfPortable library, ISampleProvider source, bool nullDevice = false)
    {
        _library = library; _source = source;
        _channels = source.WaveFormat.Channels;
        _block = new float[PeriodFrames * 4 * _channels];
        _context = library.AudioContextCreate(nullDevice);
        if (_context == 0) throw new InvalidOperationException("No audio output was found.");
        _self = GCHandle.Alloc(this);
        _stream = library.AudioStreamOpen(_context, false, "", _channels, source.WaveFormat.SampleRate, PeriodFrames, &OnData, &OnEvent, GCHandle.ToIntPtr(_self),
            out var channels, out _, out _, out var error);
        if (_stream != 0 && channels == _channels) return;
        Dispose();
        throw new InvalidOperationException($"The audio output could not be opened (miniaudio error {error}).");
    }

    public PlaybackState PlaybackState => _state;
    public float Volume { get; set; } = 1f;
    public WaveFormat OutputWaveFormat => _source.WaveFormat;
    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    public void Init(IWaveProvider waveProvider) { }   // the source is given at construction

    public void Play()
    {
        if (_stream == 0 || _state == PlaybackState.Playing) return;
        _state = PlaybackState.Playing;
        if (_library.AudioStreamStart(_stream) == 0) return;
        _state = PlaybackState.Stopped;
        throw new InvalidOperationException("The audio output could not be started.");
    }

    public void Pause() => Halt(PlaybackState.Paused);

    public void Stop()
    {
        if (_state == PlaybackState.Stopped) return;
        Halt(PlaybackState.Stopped);
        PlaybackStopped?.Invoke(this, new StoppedEventArgs());
    }

    private void Halt(PlaybackState state)
    {
        _state = state;
        if (_stream != 0) _ = _library.AudioStreamStop(_stream);   // returns once no callback runs
    }

    public void Dispose()
    {
        _state = PlaybackState.Stopped;
        if (_stream != 0) _library.AudioStreamClose(_stream);
        _stream = 0;
        if (_context != 0) _library.AudioContextDestroy(_context);
        _context = 0;
        if (_self.IsAllocated) _self.Free();
    }

    // Audio thread. A source that fails or runs out plays silence.
    private void Fill(float* output, int frames)
    {
        var target = new Span<float>(output, frames * _channels);
        try
        {
            while (_state == PlaybackState.Playing && target.Length > 0)
            {
                var got = _source.Read(_block, 0, Math.Min(_block.Length, target.Length));
                if (got <= 0) break;
                _block.AsSpan(0, got).CopyTo(target);
                target = target[got..];
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _state = PlaybackState.Stopped; }   // an exception must not cross into native code
        target.Clear();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnData(nint user, float* output, float* input, uint frames)
    {
        if (GCHandle.FromIntPtr(user).Target is PortablePreviewOutput self) self.Fill(output, (int)frames);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnEvent(nint user, int reason)
    {
        if (reason == 1 && GCHandle.FromIntPtr(user).Target is PortablePreviewOutput self) self._state = PlaybackState.Stopped;   // the device went away
    }
}
