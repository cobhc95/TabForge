using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless.XUnit;
using TabForge.Audio;
using TabForge.Audio.Contracts;
using TabForge.Avalonia.Features.Video;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Playback;
using TabForge.Avalonia.Transport;
using TabForge.Avalonia.Views;
using TabForge.Documents;
using TabForge.Features.Video;
using TabForge.Models;
using TabForge.Presets;
using TabForge.Rendering;
using TabForge.Services.Media;
using TabForge.Services.Settings;
using TabForge.Services.Tracks;
using Xunit;

namespace TabForge.Avalonia.Tests;

/// <summary>
/// Owns: audio kept beside a song still sounds once the song is opened again. A save stores the path relative to the song ("Audio\take.wav"), so playback,
/// File > Render and the video export each have to hand the engine the song's folder; a path without one is refused and the clip is silently left out.
/// Tests: Transport/AvaloniaEngineRouting, Views/AvaloniaRenderRunner, Features/Video/AvaloniaVideoExporter, Core/Services/Media/MediaAccess.
/// </summary>
[Collection(TimingCollection.Name)]   // MediaAccess and its Resolved event are shared by the process
public sealed class SavedSongAudioPlaysTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tf-saved-audio-" + Guid.NewGuid().ToString("N"));
    private readonly IMediaFileSystem _fileSystem = MediaPathPolicy.FileSystem;
    private readonly string _relative = Path.Combine("Audio", "take (feat. A B).wav");

    private sealed class FixedFileSystem : IMediaFileSystem
    {
        public DriveType DriveTypeOf(string root) => DriveType.Fixed;
        public string? FinalPathOf(string fullPath) => fullPath;
    }

    public SavedSongAudioPlaysTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Audio"));
        File.WriteAllBytes(Path.Combine(_folder, _relative), new byte[44]);
        MediaPathPolicy.FileSystem = new FixedFileSystem();
    }

    public void Dispose()
    {
        MediaPathPolicy.FileSystem = _fileSystem;
        Directory.Delete(_folder, recursive: true);
    }

    private SongDocument Reopened()
    {
        var song = new SongDocument(() => null) { Project = DemoSongFactory.Create() };
        var track = NewTrackFactory.CreateTrack(song.Project, TrackKind.Audio);
        track.AudioClips.Add(new AudioClip { File = _relative, Name = "take", StartSec = 1, SourceLengthSec = 2, FileLengthSec = 2 });
        song.Project.Tracks.Add(track);
        song.Path = Path.Combine(_folder, "Song.gp");
        return song;
    }

    [Fact]
    public void PlaybackSendsTheEngineTheFullPathOfAudioBesideTheSong()
    {
        var song = Reopened();
        MediaAccess.Evaluate(_relative, song.Media);   // the background check has answered
        using var client = AvaloniaPlaybackComposition.CreateEngineClient(new TabForge.Plugins.PluginTrust())!;
        client.AttachFakeForTest();
        var sent = new List<ClipSpec>();
        client.ClipsSentForTest = (_, clips) => sent.AddRange(clips);

        AvaloniaEngineRouting.Apply(song.Project, null, client, new PluginSettings(), 100, song);

        Assert.Equal(Path.Combine(_folder, _relative), Assert.Single(sent).File);
    }

    [Fact]
    public void RenderAndVideoExportCarryTheSongsFolder()
    {
        var song = Reopened();
        var plan = new RenderPlan(new TabForge.Playback.ScoreTimeline(), 0, 1, null, new Dictionary<TrackModel, string>());

        var render = AvaloniaRenderRunner.Request(song.Project, plan, new RenderSettings(), new PluginSettings(), 100, null, null, song.Media);

        var shot = new VideoExportPlan(plan.Timeline, 0, 1, new VideoViewSpec { Layout = VideoLayout.ScoreOnly }, Path.Combine(_folder, "v.mp4"), 30);
        using var client = AvaloniaPlaybackComposition.CreateEngineClient(new TabForge.Plugins.PluginTrust())!;
        var video = AvaloniaVideoExporter.Request(song.Project, new AppSettings(), client, shot, new AvaloniaPlaybackSessionTests.FakeUiThread(), null, null, song.Media);

        Assert.Same(song.Media, render.Media);
        Assert.Same(song.Media, video.Media);
        Assert.Equal(_folder, render.Media!.BaseDirectory);
    }

    [Fact]
    public void AWaitingReaderIsToldEvenWhenTheWaveformAnsweredFirst()
    {
        // The file system holds the background check until the waveform worker's own check of the same path has filled the cache.
        var gate = new HeldFileSystem(); MediaPathPolicy.FileSystem = gate;
        var song = Reopened();
        using var told = new ManualResetEventSlim();
        void Told() => told.Set();
        MediaAccess.Resolved += Told;
        try
        {
            Assert.Null(MediaAccess.EvaluateNoWait(_relative, song.Media));
            Assert.True(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.True(MediaAccess.Evaluate(_relative, song.Media).Allowed);
            gate.Release.Set();

            Assert.True(told.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "nobody was told the path is known");
            Assert.True(MediaAccess.EvaluateNoWait(_relative, song.Media) is { Allowed: true });
        }
        finally { gate.Release.Set(); MediaAccess.Resolved -= Told; }
    }

    [AvaloniaFact]
    public void AllowingAFolderOfASavedSongIsStoredAndFoundWhenItIsOpenedAgain()
    {
        MediaPathPolicy.FileSystem = new RemovableFileSystem();
        var stick = Directory.CreateDirectory(Path.Combine(_folder, "Stick")).FullName;   // outside the song's own folder, which is moved down one level here
        var settings = new AppSettings();
        var linked = Path.Combine(stick, "take.wav");
        File.WriteAllBytes(linked, new byte[44]);
        SongDocument Shown()
        {
            var song = Reopened();
            song.Path = Path.Combine(_folder, "Audio", "Song.gp");
            _ = new MainWindowTabs(song, _ => System.Threading.Tasks.Task.FromResult(TabForge.Presenters.PromptButton.Cancel),
                _ => System.Threading.Tasks.Task.FromResult(false), settings: settings);
            return song;
        }

        var first = Shown();
        var asked = MediaAccess.Evaluate(linked, first.Media);
        Assert.Equal(MediaAccessState.NeedsApproval, asked.State);

        MediaAccess.Approve(asked.Verdict, first.Media);

        Assert.Single(settings.Audio.ApprovedMedia);
        Assert.True(MediaAccess.Evaluate(linked, Shown().Media).Allowed);
    }

    private sealed class RemovableFileSystem : IMediaFileSystem
    {
        public DriveType DriveTypeOf(string root) => DriveType.Removable;
        public string? FinalPathOf(string fullPath) => fullPath;
    }

    // Only the first caller (the background check) waits.
    private sealed class HeldFileSystem : IMediaFileSystem
    {
        private int _calls;
        public ManualResetEventSlim Entered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public DriveType DriveTypeOf(string root) => DriveType.Fixed;
        public string? FinalPathOf(string fullPath)
        {
            if (Interlocked.Increment(ref _calls) == 1) { Entered.Set(); Release.Wait(TimeSpan.FromSeconds(20)); }
            return fullPath;
        }
    }
}
