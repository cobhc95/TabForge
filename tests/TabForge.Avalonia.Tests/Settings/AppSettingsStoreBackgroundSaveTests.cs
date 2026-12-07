using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TabForge.Services.Settings;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: the settings store's background save: the debounced save and FlushInBackground serialise on the store's thread and write on a worker, two
/// writes in flight end with the newer settings in the file whichever runs last, a Flush or Dispose during a write waits for it and writes the latest
/// change, a failed write is reported on the store's thread and written again, the after-save step runs on the store's thread with the settings
/// just written, and an unreadable file is never overwritten.
/// Does not own: the file format (SettingsMigrationTests), the debounce ceiling (TrackSelectionFollowUpTests), the windows' use of the store.
/// Tests: this class.
/// </summary>
public sealed class AppSettingsStoreBackgroundSaveTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("tf-store-background");
    private readonly QueueContext _context = new();
    private string FilePath => Path.Combine(_folder.FullName, "settings.json");

    public void Dispose() { try { _folder.Delete(true); } catch (IOException) { } }

    // The store's thread is the test's: posts wait in a queue until the test runs them, as a UI thread's would.
    private sealed class QueueContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Job, object? State)> _posted = new();
        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue((d, state));
        public void Run() { while (_posted.TryDequeue(out var posted)) posted.Job(posted.State); }

        public void RunUntil(Func<bool> done)
        {
            var deadline = Environment.TickCount64 + 10_000;
            while (!done())
            {
                Run();
                Assert.True(Environment.TickCount64 < deadline, "the store did not get there in 10 s");
                Thread.Sleep(2);
            }
        }
    }

    private AppSettingsStore OpenStore(int saveDelayMs = 60_000)
    {
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);
        try { return AppSettingsStore.Open(FilePath, TimeSpan.FromMilliseconds(saveDelayMs)); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    private static void Change(AppSettingsStore store, int width)
    {
        store.Settings.WindowWidth = width;
        store.MarkChanged(null, notifyObservers: false);
    }

    // Read as plain JSON: the settings loader needs the app's setting catalogue, which a plain test does not install.
    private double WidthOnDisk
    {
        get
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(FilePath));
            return json.RootElement.GetProperty("WindowWidth").GetDouble();
        }
    }

    [Fact]
    public void TheDebouncedSaveIsWrittenOffTheStoresThreadAndItsAfterSaveRunsOnIt()
    {
        using var store = OpenStore(saveDelayMs: 30);
        int writeThread = 0, afterThread = 0;
        store.BeforeWriteForTest = () => writeThread = Environment.CurrentManagedThreadId;
        store.AfterSave = _ => afterThread = Environment.CurrentManagedThreadId;
        Change(store, 1234);
        _context.RunUntil(() => afterThread != 0);
        Assert.NotEqual(0, writeThread);
        Assert.NotEqual(Environment.CurrentManagedThreadId, writeThread);
        Assert.Equal(Environment.CurrentManagedThreadId, afterThread);
        Assert.False(store.HasPendingSave);
        Assert.Equal(1234, WidthOnDisk);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void TwoWritesInFlightEndWithTheNewerSettingsWhicheverRunsLast(bool newerFirst, int expectedWrites)
    {
        using var store = OpenStore();
        var jobs = new List<Action>();
        var writes = 0;
        store.WorkerForTest = jobs.Add;
        store.BeforeWriteForTest = () => writes++;
        Change(store, 1000);
        store.FlushInBackground();
        store.FlushInBackground();   // the same change again (a timer and a lost focus): nothing more to write
        Change(store, 1100);
        store.FlushInBackground();
        Assert.Equal(2, jobs.Count);
        Assert.True(store.HasPendingSave);
        Assert.False(File.Exists(FilePath));
        jobs[newerFirst ? 1 : 0]();
        jobs[newerFirst ? 0 : 1]();
        Assert.Equal(expectedWrites, writes);
        Assert.Equal(1100, WidthOnDisk);
        Assert.False(store.HasPendingSave);
    }

    [Fact]
    public void AFlushDuringAWriteInFlightWaitsForItAndWritesTheLatestChange()
    {
        using var store = OpenStore();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var written = new ConcurrentQueue<double>();
        store.BeforeWriteForTest = () =>
        {
            written.Enqueue(store.Settings.WindowWidth);
            if (written.Count > 1) return;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        };
        Change(store, 1000);
        store.FlushInBackground();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "the worker did not start the write");
        Change(store, 1200);   // made while the first write is on the disk
        Assert.True(store.HasPendingSave);
        _ = Task.Delay(150).ContinueWith(_ => release.Set(), TaskScheduler.Default);
        Assert.True(store.Flush());   // the window closing: waits for the write in flight, then writes the change it does not hold
        Assert.Equal(2, written.Count);
        Assert.Equal(1200, WidthOnDisk);
        Assert.False(store.HasPendingSave);
    }

    [Fact]
    public void ClosingTheStoreWritesTheLatestChangeAndAWriteStillQueuedThenWritesNothing()
    {
        var store = OpenStore();
        var jobs = new List<Action>();
        var after = new List<double>();
        store.WorkerForTest = jobs.Add;
        store.AfterSave = settings => after.Add(settings.WindowWidth);
        Change(store, 1000);
        store.FlushInBackground();
        Change(store, 1300);
        store.Dispose();   // app exit: synchronous, with the change the queued write does not hold
        Assert.Equal(1300, WidthOnDisk);
        Assert.Equal(new[] { 1300.0 }, after);
        var stamp = File.GetLastWriteTimeUtc(FilePath);
        Assert.Single(jobs);
        jobs[0]();
        _context.Run();
        Assert.Equal(1300, WidthOnDisk);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(FilePath));
        Assert.Single(after);
    }

    [Fact]
    public void AFailedBackgroundWriteIsReportedOnTheStoresThreadAndTheChangeIsWrittenByTheNextSave()
    {
        using var store = OpenStore();
        var fail = true;
        int failedOn = 0, failures = 0;
        store.BeforeWriteForTest = () => { if (fail) throw new IOException("the disk is busy"); };
        store.SaveFailed += (_, _) => { failures++; failedOn = Environment.CurrentManagedThreadId; };
        Change(store, 1400);
        store.FlushInBackground();
        _context.RunUntil(() => failures > 0);
        Assert.Equal(Environment.CurrentManagedThreadId, failedOn);
        Assert.True(store.HasPendingSave);
        Assert.False(File.Exists(FilePath));
        fail = false;
        store.FlushInBackground();
        _context.RunUntil(() => !store.HasPendingSave);
        Assert.Equal(1, failures);
        Assert.Equal(1400, WidthOnDisk);
    }

    [Fact]
    public void TheAfterSaveStepWaitsForTheSaveThatWritesTheLiveSettings()
    {
        using var store = OpenStore();
        var jobs = new List<Action>();
        var after = new List<(double Live, double OnDisk)>();
        store.WorkerForTest = jobs.Add;
        store.AfterSave = settings => after.Add((settings.WindowWidth, WidthOnDisk));
        Change(store, 1000);
        store.FlushInBackground();
        Change(store, 1500);   // the live settings are ahead of what the first write holds
        jobs[0]();
        _context.Run();
        Assert.Equal(1000, WidthOnDisk);
        Assert.Empty(after);
        store.FlushInBackground();
        jobs[1]();
        _context.Run();
        Assert.Equal(new[] { (1500.0, 1500.0) }, after);
    }

    [Fact]
    public void AnUnreadableSettingsFileIsNotOverwrittenInTheBackground()
    {
        File.WriteAllText(FilePath, "{ not json");
        using var store = OpenStore();
        Assert.True(store.LoadFailed);
        var jobs = new List<Action>();
        store.WorkerForTest = jobs.Add;
        Change(store, 1600);
        store.FlushInBackground();
        Assert.Empty(jobs);
        Assert.Equal("{ not json", File.ReadAllText(FilePath));
        Assert.True(store.HasPendingSave);
    }
}
