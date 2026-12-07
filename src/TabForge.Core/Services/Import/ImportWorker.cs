using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using TabForge.Audio.Contracts;
using TabForge.Audio.Contracts.Platform;
using TabForge.Models;
using TabForge.Services.Files;
using TabForge.Services.Midi;
using TabForge.Services.Project;
#if WINDOWS
using LowIntegrity = TabForge.Platform.Windows.WindowsLowIntegrity;
#endif

namespace TabForge.Services.Import;

/// <summary>Settings of one out-of-process score import; <see cref="Default"/> is what the app uses.</summary>
public sealed class ImportWorkerOptions
{
    public static ImportWorkerOptions Default { get; } = new();
    /// <summary>The program started as the worker; null = this TabForge.exe.</summary>
    public string? ExecutablePath { get; init; }
    /// <summary>Memory of the worker process: committed memory on Windows (Job Object limit), resident memory elsewhere (polled); the worker is ended above this.</summary>
    public long JobMemoryLimitBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    /// <summary>Makes the guard that holds the worker (memory limit, CPU time limit, kill on close). The default is the Windows Job Object, a <see cref="PolledLimitChildGuard"/> elsewhere.</summary>
    public Func<long, TimeSpan, IChildProcessGuard> CreateJobGuard { get; init; } =
#if WINDOWS
        (jobMemoryLimitBytes, cpuTimeLimit) => new ChildProcessJob(jobMemoryLimitBytes, cpuTimeLimit, lockDown: true);
#else
        // macOS / Linux: the parent polls the worker's resident memory and CPU time and kills it over either limit.
        (jobMemoryLimitBytes, cpuTimeLimit) => new PolledLimitChildGuard(jobMemoryLimitBytes, cpuTimeLimit);
#endif
    /// <summary>Largest converted project (compressed, in the compact transfer form of <see cref="ProjectService.TransferBytes"/>) accepted back from the worker.</summary>
    public long MaxResultBytes { get; init; } = InputLimits.MaxTforgeFileBytes;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Wait after the time budget (the worker's own guard reports first) before the worker is killed.</summary>
    public TimeSpan KillGrace { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Self-test seam: the worker receives the file and then never answers (a parse stuck inside alphaTab).</summary>
    internal bool TestHang { get; init; }
    /// <summary>Self-test seam: called with the worker process right after it started.</summary>
    internal Action<Process>? Started { get; init; }
    /// <summary>Self-test seams: the Job Object cannot be created / the started worker cannot be assigned to it.</summary>
    internal bool TestFailJobCreate { get; init; }
    internal bool TestFailJobAssign { get; init; }
    /// <summary>Self-test seam (Windows): the worker cannot be started at Low integrity.</summary>
    internal bool TestFailLowStart { get; init; }
    /// <summary>Self-test seam: the worker tries to create <c>&lt;score path&gt;.probe</c> beside the score and reports the outcome as a notice.</summary>
    internal bool TestWriteProbe { get; init; }
    /// <summary>Where the log lines the worker sends go (area, line, is an error); null: the app's own trace and errors.log.</summary>
    internal Action<string, string, bool>? WorkerLog { get; init; }
}

/// <summary>
/// The import worker could not be started, did not connect, or could not be confined to its Job Object. The caller may import
/// in-process only with the user's consent for that file.
/// </summary>
public sealed class ImportWorkerUnavailableException : Exception
{
    public ImportWorkerUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

// Owns: the out-of-process import: launching the worker (Windows: at Low integrity), its pipe protocol (with the worker's log lines) and its limits.
// Does not own: the conversion rules (GuitarProImporter); the Win32 token and label calls (WindowsLowIntegrity).
// Tests: TestGuitarProImportWorker, ImportWorkerLowIntegrityTests, ImportSecurityReviewTests.
/// <summary>
/// Out-of-process score import. <c>TabForge.exe --import-worker &lt;pipe&gt; &lt;parent id&gt;</c> (the same exe, like the
/// audio engine and plug-in host modes) receives the file bytes over a current-user-only pipe with a random name, parses them with
/// alphaTab and the importer, and returns the project in the compact transfer form (gzip JSON, ProjectService.TransferBytes). Every message is a bounded frame
/// (kind byte + 32-bit length, checked before anything is allocated). The worker runs in a Job Object with a memory and a CPU-time
/// limit and is killed on Cancel or at the time budget, which frees all of its memory even while alphaTab is stuck in one call. On Windows it
/// also runs at Low integrity, so a decoder exploit cannot write to the user's files; it sends its log lines to the app, which writes them.
/// The result is validated (<see cref="ProjectValidator"/>) before use. <c>--dump</c>, <c>--exportgp</c> and the self-tests keep the
/// direct in-process <see cref="GuitarProImporter.Import"/>.
/// </summary>
public static class ImportWorker
{
    public const string Argument = "--import-worker";
    private const string PipePrefix = "TabForge.ImportWorker.";

    // The long name on Windows; the short hashed name (PipeNames.Short) elsewhere.
    internal static bool IsWorkerPipeName(string name) =>
        (name.StartsWith(PipePrefix, StringComparison.Ordinal) && name.Length <= PipePrefix.Length + 32) || (!OperatingSystem.IsWindows() && name.StartsWith("tf.", StringComparison.Ordinal) && name.Length == PipeNames.Short("").Length);
    private const byte FrameRequest = 1, FrameData = 2, FrameResult = 3, FrameError = 4, FrameNotice = 5, FrameLog = 6;
    private const int MaxRequestBytes = 64 * 1024;
    private const int MaxErrorBytes = 8 * 1024;
    /// <summary>Notices kept from one import (the worker sends at most six); more come only from a misbehaving worker.</summary>
    internal const int MaxNotices = 16;
    /// <summary>Log lines the worker sends and the app writes for one import (the rest are read and dropped).</summary>
    internal const int MaxLogLines = 64;
    private const int FlagTestHang = 1, FlagMidiTracks = 2, FlagMidiEngine = 4, FlagMidiDetect = 8, FlagTestWriteProbe = 16, FlagPdfPages = 32;
    /// <summary>The notice the write probe sends when Windows refused the file (any other text: it was created, or another error).</summary>
    internal const string ProbeDenied = "write probe: denied";

    /// <summary>
    /// Imports <paramref name="path"/> in a worker process. Runs its waits on the calling thread: call it on a worker
    /// (the app's <c>ScoreOpenFlow.OpenAsync</c> runs it under <c>Task.Run</c>), never on the UI thread. Cancellation and the time budget come from the <paramref name="context"/>, through its
    /// <see cref="ImportGuard"/> (none: not cancellable, default budget). Throws <see cref="ImportWorkerUnavailableException"/> when
    /// the worker cannot start, <see cref="OperationCanceledException"/>, <see cref="TimeoutException"/> or <see cref="InvalidDataException"/>.
    /// </summary>
    public static SongProject Import(string path, ImportWorkerOptions? options = null, List<string>? notices = null, ImportContext? context = null)
    {
        options ??= ImportWorkerOptions.Default;
        var guard = context?.Guard;
        var token = guard?.Token ?? CancellationToken.None;
        var budget = guard?.Remaining ?? ImportGuard.DefaultTimeBudget;
        path = FilePathPolicy.ExistingFile(path, "score file", GuitarProImporter.SupportedExtensions);
        token.ThrowIfCancellationRequested();
        var raw = InputLimits.ReadBoundedBytes(path, InputLimits.MaxGuitarProFileBytes, "score file");

        var exe = options.ExecutablePath ?? Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) throw new ImportWorkerUnavailableException("its program file was not found");
        var pipeName = PipeNames.ImportWorker(PipePrefix, Guid.NewGuid().ToString("N"));
        var pipeToken = PipeAuth.NewToken();
        var cpuLimit = CpuLimit(budget);
        using var job = options.CreateJobGuard(options.JobMemoryLimitBytes, cpuLimit);
        // No worker without its Job Object (memory / CPU limits, kill-on-close); the caller asks before parsing in-process.
        if (!job.IsActive || options.TestFailJobCreate) throw new ImportWorkerUnavailableException("its memory and time limits could not be set up");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);   // fail closed: a taken name fails the start
#if WINDOWS
        // Low integrity: Windows refuses the worker write access to the user's files; it stays suspended until it is in its job.
        using var low = StartLowWorker(exe, pipe, pipeName, pipeToken, options);
        var process = low.Process;
#else
        var process = StartWorkerProcess(exe, pipeName, pipeToken);
#endif

        var killed = 0;
        var timedOut = false;
        void Kill()
        {
            if (Interlocked.Exchange(ref killed, 1) != 0) return;
            job.Dispose();   // kill-on-close: ends the worker and anything it started
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { } // Not logged: kill-on-close: the process may have exited already.
        }

        using (process)
        {
            try
            {
                // The worker only parses after it received the file below, so nothing ran unconfined before this check.
                if (options.TestFailJobAssign || !job.Add(process))
                    throw new ImportWorkerUnavailableException("it could not be placed under its memory and time limits");
#if WINDOWS
                if (!low.Resume()) throw new ImportWorkerUnavailableException("it could not be started with low rights");
#endif
                options.Started?.Invoke(process);
                using var onCancel = token.Register(Kill);

                // Connections are accepted until the worker presents the launch token: a same-user process that found the pipe name is
                // dropped (a silent one after PipeAuth.PerPeerMs) and the pipe listens again; nothing is sent to it.
                var accept = PipeAuth.AcceptAsync(pipe, pipeToken, (int)Math.Min(int.MaxValue, options.ConnectTimeout.TotalMilliseconds));
                var exited = process.WaitForExitAsync(token);
                try { Task.WaitAny(new Task[] { accept, exited }, token); }
                catch (ObjectDisposedException ex) { Services.Log.Trace.Error(Services.Log.Trace.Import, "import worker: wait for connection: " + ex.Message); }
                token.ThrowIfCancellationRequested();
                if (!accept.IsCompletedSuccessfully || !accept.Result)   // both waits are over (WaitAny returned): a completed task's Result never blocks
                    throw new ImportWorkerUnavailableException(process.HasExited ? "it ended at start" : "it did not answer with the launch token");

                using var deadline = new Timer(_ => { timedOut = true; Kill(); }, null, budget + options.KillGrace, Timeout.InfiniteTimeSpan);
                try
                {
                    return ExchangeWithWorker(pipe, path, raw, options, budget, notices, Kill, MidiFlags(context));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref timedOut))
                        throw new TimeoutException($"Importing {Path.GetFileName(path)} took longer than {budget.TotalSeconds:0} seconds, so it was stopped.");
                    throw new InvalidDataException("The import process stopped unexpectedly: this score file needed more memory or time than allowed, or it is damaged.", ex);
                }
            }
            finally
            {
                Kill();
                try { process.WaitForExit(5_000); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or SystemException) { } // Not logged: finally after kill: the process may have exited.
            }
        }
    }

    /// <summary>The MIDI import options of <paramref name="context"/> and its PDF pages-only choice as request flags (none: the defaults).</summary>
    private static int MidiFlags(ImportContext? context) => context is null ? 0
        : (context.MidiMode == MidiImportMode.Midi ? FlagMidiTracks : 0) | (context.MidiFingering == MidiFingering.Engine ? FlagMidiEngine : 0)
          | (context.MidiTuning == MidiTuning.Detect ? FlagMidiDetect : 0) | (context.PdfPagesOnly ? FlagPdfPages : 0);

    /// <summary>The worker's CPU-time limit for a time budget: twice the budget, at least 20 seconds (the parent's guard and the worker's own).</summary>
    private static TimeSpan CpuLimit(TimeSpan budget) => TimeSpan.FromTicks(Math.Max(budget.Ticks, TimeSpan.FromSeconds(10).Ticks) * 2);

#if !WINDOWS
    /// <summary>Starts the worker process with its pipe name and launch token (macOS / Linux; Windows: StartLowWorker).</summary>
    private static Process StartWorkerProcess(string exe, string pipeName, string pipeToken)
    {
        Process process;
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(Argument);
            start.ArgumentList.Add(pipeName);
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add(pipeToken);
            process = Process.Start(start) ?? throw new ImportWorkerUnavailableException("it did not start");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new ImportWorkerUnavailableException(ex.Message, ex);
        }
        return process;
    }
#endif

    /// <summary>Sends the request and the file, reads the notices and the reply, and restores the project the worker returned.</summary>
    private static SongProject ExchangeWithWorker(NamedPipeServerStream pipe, string path, byte[] raw, ImportWorkerOptions options, TimeSpan budget, List<string>? notices, Action kill, int midiFlags)
    {
        var request = new byte[8 + Encoding.UTF8.GetByteCount(path)];
        BinaryPrimitives.WriteInt32LittleEndian(request, (options.TestHang ? FlagTestHang : 0) | (options.TestWriteProbe ? FlagTestWriteProbe : 0) | midiFlags);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(4), (int)Math.Min(int.MaxValue, budget.TotalMilliseconds));
        Encoding.UTF8.GetBytes(path, request.AsSpan(8));
        if (request.Length > MaxRequestBytes) throw new InvalidDataException("The score file's path is too long.");
        WriteFrame(pipe, FrameRequest, request);
        WriteFrame(pipe, FrameData, raw);
        pipe.Flush();

        var kind = ReadNotices(pipe, notices, out var length, options.WorkerLog);
        if (kind == FrameError)
        {
            if (length > MaxErrorBytes) throw new InvalidDataException("The import process sent an invalid reply.");
            var message = Encoding.UTF8.GetString(ReadPayload(pipe, length));
            throw new InvalidDataException(message.Length == 0 ? "This score file is invalid, truncated, or unsupported." : message);
        }
        if (kind != FrameResult) throw new InvalidDataException("The import process sent an invalid reply.");
        if (length > options.MaxResultBytes)
            throw new InvalidDataException($"The imported song is larger than the {options.MaxResultBytes / (1024.0 * 1024):0.#} MiB limit, so it was refused.");
        var result = ReadPayload(pipe, length);
        kill();   // the answer is in: the worker's memory is released now, not when it gets round to exiting
        // The same checks as a .tforge from disk: bounded gunzip, JSON shape, ProjectValidator.
        return ProjectService.RestoreTransferBytes(result);
    }

    /// <summary>Reads the notice frames the worker sends before its reply (an embedded project it could not use, the import's reports), keeping at
    /// most <see cref="MaxNotices"/> (the rest are read and dropped), and its log frames, written through <paramref name="log"/> (none: the app's
    /// trace and errors.log; at most <see cref="MaxLogLines"/>); returns the kind and length of the reply frame after them.</summary>
    internal static byte ReadNotices(Stream pipe, List<string>? notices, out int length, Action<string, string, bool>? log = null)
    {
        var kind = ReadHeader(pipe, out length);
        for (int count = 0, lines = 0; kind is FrameNotice or FrameLog;)
        {
            if (length > MaxErrorBytes) throw new InvalidDataException("The import process sent an invalid reply.");
            var text = Encoding.UTF8.GetString(ReadPayload(pipe, length));
            if (kind == FrameNotice && count++ < MaxNotices) notices?.Add(text);
            if (kind == FrameLog && lines++ < MaxLogLines) WriteWorkerLog(text, log);
            kind = ReadHeader(pipe, out length);
        }
        return kind;
    }

    /// <summary>One log frame of the worker ("E" or "T", the area, a tab, the line) written by the app, marked as the worker's.</summary>
    private static void WriteWorkerLog(string frame, Action<string, string, bool>? log)
    {
        var tab = frame.IndexOf('\t', StringComparison.Ordinal);
        if (frame.Length < 2 || tab < 1 || frame[0] is not ('E' or 'T')) return;
        var area = frame[1..tab];
        if (!Services.Log.Trace.IsKnownArea(area)) area = Services.Log.Trace.Import;
        var text = frame[(tab + 1)..];
        var line = text.StartsWith("import worker: ", StringComparison.Ordinal) ? text : "import worker: " + text;
        if (log is not null) log(area, line, frame[0] == 'E');
        else if (frame[0] == 'E') Services.Log.Trace.Error(area, line);
        else Services.Log.Trace.Write(area, line);
    }

    /// <summary>The worker's side: log lines kept until the reply (it may not write the files itself at Low integrity), then sent as log frames.</summary>
    private sealed class WorkerLogBuffer
    {
        private readonly List<string> _lines = new();

        public void Add(string area, string line, bool error)
        {
            if (line.Length > 2_000) line = line[..2_000];
            lock (_lines) if (_lines.Count < MaxLogLines) _lines.Add((error ? "E" : "T") + area + "\t" + line);
        }

        public void SendTo(Stream pipe)
        {
            string[] lines;
            lock (_lines) { lines = _lines.ToArray(); _lines.Clear(); }
            foreach (var line in lines) WriteFrame(pipe, FrameLog, Encoding.UTF8.GetBytes(line));
        }
    }

#if WINDOWS
    /// <summary>
    /// Starts the worker suspended at Low integrity, after labelling its pipe so a Low process may open it, and checks the level it got. Any
    /// failure is <see cref="ImportWorkerUnavailableException"/>: the file is refused, never parsed in this (Medium) process without consent.
    /// </summary>
    private static LowIntegrity.Started StartLowWorker(string exe, NamedPipeServerStream pipe, string pipeName, string pipeToken,
        ImportWorkerOptions options)
    {
        if (options.TestFailLowStart || !LowIntegrity.LetLowOpen(pipe))
            throw new ImportWorkerUnavailableException("it could not be started with low rights");
        LowIntegrity.Started started;
        try
        {
            started = LowIntegrity.Start(exe,
                new[] { Argument, pipeName, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), pipeToken });
        }
        catch (Win32Exception ex)
        {
            throw new ImportWorkerUnavailableException("it could not be started with low rights: " + ex.Message, ex);
        }
        if (LowIntegrity.IntegrityRid(started.Process) is int rid && rid <= LowIntegrity.LowRid) return started;
        try { started.Process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { } // swallow: Not logged: the suspended worker may be gone already
        started.Process.Dispose();
        started.Dispose();
        throw new ImportWorkerUnavailableException("it could not be started with low rights");
    }
#endif

    /// <summary>Windows: the mandatory level of <paramref name="process"/>'s token (0x1000 Low, 0x2000 Medium); null elsewhere or when unknown.</summary>
    internal static int? IntegrityLevelOf(Process process) =>
#if WINDOWS
        LowIntegrity.IntegrityRid(process);
#else
        null;
#endif

    /// <summary>The write probe of the tests: the worker tries to create a file beside the score; Windows refuses it at Low integrity.</summary>
    private static string WriteProbe(string path)
    {
        var probe = path + ".probe";
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write)) { }
            return "write probe: created";
        }
        catch (UnauthorizedAccessException) { return ProbeDenied; }
        catch (IOException ex) { return "write probe: " + ex.Message; }
    }

    private static void LowerPriority()
    {
        try { using var self = Process.GetCurrentProcess(); self.PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            Services.Log.Trace.Error(Services.Log.Trace.Import, "import worker: priority: " + ex.Message);   // the import runs at normal priority
        }
    }

    /// <summary>Worker process entry (<c>--import-worker &lt;pipe&gt; &lt;parent id&gt; &lt;token&gt;</c>): one request, one reply, then exit. No UI toolkit, no settings.</summary>
    public static int Run(string[] args) => Run(args, null);

    /// <summary>The worker entry with the app's picture decoder (PDF page pictures in JPEG, picture files); none refuses those pictures.</summary>
    internal static int Run(string[] args, IPictureDecoder? pictures)
    {
        if (args.Length < 2 || !IsWorkerPipeName(args[1])) return 2;
        if (args.Length < 4 || !PipeAuth.IsWellFormed(args[3])) return 2;   // no launch token: not started by TabForge
        if (args.Length >= 3 && int.TryParse(args[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parentId))
            WatchParent(parentId);
        // Windows: the worker runs at Low integrity and may not write into the profile; its log lines go to the app with the reply.
        var log = OperatingSystem.IsWindows() ? new WorkerLogBuffer() : null;
        if (log is not null) Services.Log.Trace.ForwardTo(log.Add);
        try
        {
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(10_000);
            PipeAuth.WriteHello(pipe, args[3]);
            if (ReadHeader(pipe, out var requestLength) != FrameRequest || requestLength is < 8 or > MaxRequestBytes) return 3;
            var request = ReadPayload(pipe, requestLength);
            if (ReadHeader(pipe, out var dataLength) != FrameData || dataLength > InputLimits.MaxGuitarProFileBytes) return 3;
            var data = ReadPayload(pipe, dataLength);
            var flags = BinaryPrimitives.ReadInt32LittleEndian(request);
            var budgetMs = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(4)));
            var path = Encoding.UTF8.GetString(request, 8, request.Length - 8);
            if ((flags & FlagTestHang) != 0) Thread.Sleep(Timeout.Infinite);
            if ((flags & FlagTestWriteProbe) != 0) WriteFrame(pipe, FrameNotice, Encoding.UTF8.GetBytes(WriteProbe(path)));
            if (FileTypes.IsImportOnly(Path.GetExtension(path))) LowerPriority();   // reading page pictures is long work: the app stays responsive
            // macOS / Linux: kernel limits on itself as well, so a burst between the parent's polls is stopped (Windows: the Job Object).
            if (!OperatingSystem.IsWindows()) UnixSelfLimits.Apply(ImportWorkerOptions.Default.JobMemoryLimitBytes, CpuLimit(TimeSpan.FromMilliseconds(budgetMs)));

            byte kind;
            byte[] reply;
            try
            {
                if (!GuitarProImporter.SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("This is not a score file.");
                var context = new ImportContext(new ImportGuard(CancellationToken.None, TimeSpan.FromMilliseconds(budgetMs)))
                {
                    MidiMode = (flags & FlagMidiTracks) != 0 ? MidiImportMode.Midi : MidiImportMode.Tab,
                    MidiFingering = (flags & FlagMidiEngine) != 0 ? MidiFingering.Engine : MidiFingering.LowestFret,
                    MidiTuning = (flags & FlagMidiDetect) != 0 ? MidiTuning.Detect : MidiTuning.Standard,
                    PdfPagesOnly = (flags & FlagPdfPages) != 0,
                    Pictures = pictures,
                };
                SongProject project;
                project = GuitarProImporter.ImportBytes(data, path, context);
                data = Array.Empty<byte>();
                reply = ProjectService.TransferBytes(project, $"imported song ({project.Tracks.Count} tracks, {project.Tracks.Select(t => t.Measures.Count).DefaultIfEmpty(0).Max():N0} bars)");
                kind = FrameResult;
                if (context.EmbeddedRejection is { } rejected)
                {
                    var text = Encoding.UTF8.GetBytes(rejected.Length > 2_000 ? rejected[..2_000] : rejected);
                    WriteFrame(pipe, FrameNotice, text);
                }
                if (context.DamageNotice is { } damaged)
                    WriteFrame(pipe, FrameNotice, Encoding.UTF8.GetBytes(damaged.Length > 2_000 ? damaged[..2_000] : damaged));
                foreach (var report in new[] { context.KeyswitchNotice, context.MidiNotice, context.PdfNotice, context.PdfFacts?.ToNotice() })
                    if (report is not null) WriteFrame(pipe, FrameNotice, Encoding.UTF8.GetBytes(report.Length > 2_000 ? report[..2_000] : report));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Services.Log.Trace.Error(Services.Log.Trace.Import, "import worker: damage notice: " + ex.Message);
                var message = ex is InvalidDataException ? ex.Message : "This score file is invalid, truncated, or unsupported.";
                if (message.Length > 2_000) message = message[..2_000];
                reply = Encoding.UTF8.GetBytes(message);
                kind = FrameError;
            }
            log?.SendTo(pipe);
            WriteFrame(pipe, kind, reply);
            pipe.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Services.Log.Trace.Error(Services.Log.Trace.Import, "import worker: pipe: " + ex.Message);   // the pipe is gone: kept by no one at Low
            return 1;
        }
        finally
        {
            if (log is not null) Services.Log.Trace.ForwardTo(null);
        }
    }

    /// <summary>The worker ends with its parent even outside a job (the parent normally kills it through the job first).</summary>
    private static void WatchParent(int parentId)
    {
        new Thread(() =>
        {
            try { using var parent = Process.GetProcessById(parentId); parent.WaitForExit(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { } // Not logged: parent watch: the parent may have exited already.
            Environment.Exit(4);
        }) { IsBackground = true, Name = "TabForge import worker parent watch" }.Start();
    }

    private static void WriteFrame(Stream stream, byte kind, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[5];
        header[0] = kind;
        BinaryPrimitives.WriteInt32LittleEndian(header[1..], payload.Length);
        stream.Write(header);
        stream.Write(payload);
    }

    private static byte ReadHeader(Stream stream, out int length)
    {
        Span<byte> header = stackalloc byte[5];
        stream.ReadExactly(header);
        length = BinaryPrimitives.ReadInt32LittleEndian(header[1..]);
        if (length < 0) throw new InvalidDataException("The import process sent an invalid reply.");
        return header[0];
    }

    private static byte[] ReadPayload(Stream stream, int length)
    {
        var payload = new byte[length];
        stream.ReadExactly(payload);
        return payload;
    }
}
