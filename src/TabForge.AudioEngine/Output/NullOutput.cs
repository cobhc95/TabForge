using NAudio.Wave;

namespace TabForge.AudioEngine.Output;

// Owns: the headless null audio device (discarded mix, clocked thread or manual pump, single allocation).

/// <summary>
/// The headless "device" (driver <see cref="AudioOutputFactory.Null"/>): no sound card, the mix is read and discarded.
/// Clocked: its own thread calls the source at the block cadence (block frames / sample rate) while playing, like a
/// real driver callback. Manual (device name <see cref="AudioOutputFactory.NullManual"/>): no thread; a test calls
/// <see cref="Pump"/> to run exactly the blocks it wants, in process. Either way the callback buffer is allocated once.
/// </summary>
public sealed class NullOutput : IWavePlayer, IResetRequestingOutput
{
    private readonly ISampleProvider _source;
    private readonly IWaveProvider _wave;
    private readonly byte[] _buffer;
    private readonly bool _manual;
    private readonly object _pumpGate = new();
    private Thread? _thread;
    private volatile PlaybackState _state = PlaybackState.Stopped;
    private long _blocks;

    public NullOutput(ISampleProvider source, int blockFrames, bool manual)
    {
        _source = source;
        BlockFrames = Math.Clamp(blockFrames, 16, 8192);
        // Read through the same byte wrapper the real drivers use: the mix then writes into a byte[] seen as float[] (NAudio's
        // WaveBuffer), so code that copies from the output block behaves headless exactly as it does on a sound card.
        _wave = source.ToWaveProvider();
        _buffer = new byte[BlockFrames * source.WaveFormat.Channels * sizeof(float)];
        _manual = manual;
    }

    public int BlockFrames { get; }
    /// <summary>Paces itself on its own thread (sleeps 1 ms at a time), as opposed to the manual mode a test pumps.</summary>
    internal bool Clocked => !_manual;
    /// <summary>Blocks read from the source so far.</summary>
    public long Blocks => Interlocked.Read(ref _blocks);

    public PlaybackState PlaybackState => _state;
    public float Volume { get; set; } = 1f;
    public WaveFormat OutputWaveFormat => _source.WaveFormat;
    public event EventHandler<StoppedEventArgs>? PlaybackStopped;
    public event EventHandler? ResetRequested;

    /// <summary>Test seam: the device is lost, as a WASAPI endpoint that was unplugged stops its stream with an error.</summary>
    public void LoseDevice(Exception error) => PlaybackStopped?.Invoke(this, new StoppedEventArgs(error));

    /// <summary>Test seam: the device asks to be reopened, as an ASIO driver does with its reset request.</summary>
    public void RequestReset() => ResetRequested?.Invoke(this, EventArgs.Empty);

    public void Init(IWaveProvider waveProvider) { }

    public void Play()
    {
        if (_state == PlaybackState.Playing) return;
        _state = PlaybackState.Playing;
        if (_manual || _thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "TabForge null output", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Pause() => _state = PlaybackState.Paused;

    public void Stop()
    {
        if (_state == PlaybackState.Stopped && _thread is null) return;
        _state = PlaybackState.Stopped;
        var thread = _thread;
        _thread = null;
        // Returns only once no callback runs (as a real driver's Stop does).
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(5000);
        lock (_pumpGate) { }
        PlaybackStopped?.Invoke(this, new StoppedEventArgs());
    }

    /// <summary>Manual mode (any thread, one at a time): reads <paramref name="blocks"/> blocks now; returns how many ran.</summary>
    public int Pump(int blocks = 1)
    {
        if (!_manual) throw new InvalidOperationException("A clocked null output pumps itself.");
        var done = 0;
        lock (_pumpGate)
            for (; done < blocks && _state == PlaybackState.Playing; done++) ReadBlock();
        return done;
    }

    private void ReadBlock()
    {
        _wave.Read(_buffer, 0, _buffer.Length);
        Interlocked.Increment(ref _blocks);
    }

    private void Run()
    {
        // Paced clock: one block per period, no per-block events (PlaybackStopped fires once in Stop).
        // The inner wait is bounded (Sleep for >1 ms, brief spin otherwise) so an idle headless run costs no busy loop;
        // a long stall skips ahead instead of bursting to catch up.
        var period = BlockFrames * (double)Stopwatch.Frequency / OutputWaveFormat.SampleRate;
        var next = (double)Stopwatch.GetTimestamp();
        while (_state != PlaybackState.Stopped)
        {
            if (_state == PlaybackState.Playing) lock (_pumpGate) ReadBlock();
            next += period;
            var now = Stopwatch.GetTimestamp();
            if (now > next + period * 4) next = now;   // fell far behind (debugger, starved machine): no burst to catch up
            while (_state != PlaybackState.Stopped)
            {
                var remainingMs = (next - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
                if (remainingMs <= 0) break;
                if (remainingMs > 1) Thread.Sleep(1); else Thread.SpinWait(20);
            }
        }
    }

    public void Dispose() => Stop();
}
