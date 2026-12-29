using TabForge.Avalonia.Features.KeyboardMode;
﻿using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using TabForge.Platform.Theme;
using TabForge.Audio;
using TabForge.Avalonia.Features.Recording.Presenter;
using TabForge.Avalonia.Features.Lyrics;
using TabForge.Avalonia.Platform;
using TabForge.Avalonia.Shell;
using TabForge.Avalonia.Views;
using TabForge.Avalonia.Views.Dialogs;
using TabForge.Avalonia.Views.Docking;
using TabForge.Avalonia.Features.Video;
using TabForge.Docking;
using TabForge.Documents;
using TabForge.Presenters;
using TabForge.Services.Settings;
using TabForge.Services.Hotkeys;
using TabForge.Services.Music;
using TabForge.Services.Timeline;
using TabForge.Avalonia.Autosave;
using TabForge.Avalonia.Settings;
using TabForge.Avalonia.Metrics;

namespace TabForge.Avalonia;

// Owns: the main window's composition: the window chrome at the start of the constructor (title, icon, first-start size, restored placement and the
//   background resource), the dock step (tabs, song, saving, score/status/tempo/notice, pane setup, dock, track-list fit, fretboard heights and settings
//   attach), the command step (every Register call and direct Add line, in registration order) and the content frame at the end (title row, menu,
//   compact strip, notices, status bar, approvals, workspace, scaler, theme binding).
// Does not own: the command tables and handlers themselves (the feature classes), the menu tables, the bars and panes' content or the window's public
//   properties.
// Tests: TabForge.Avalonia.Tests.MainWindowTests, TabForge.Avalonia.Tests.MainWindowMenuTests, TabForge.Avalonia.Tests.TitleBarTests.
public sealed partial class MainWindow
{
    /// <summary>The handles the frame step reads from the constructor. Only the fields frame composition needs; ComposeDock/ComposeCommands extend it.</summary>
    private sealed class MainWindowComposeState
    {
        public MainWindowSettings? Settings;
        public TabStripView Tabs = null!;
        public MainWindowCommands Commands = null!;
        public DockWorkspaceController Dock = null!;
        public MainWindowDocumentPanes Panes = null!;
        public MainWindowTabs Songs = null!;
        public MainWindowStatusBar StatusBar = null!;
        public StatusNoticeBarView Notice = null!;
        public NotificationBar TopBar = null!;
        public MainWindowLiveVideo LiveVideo = null!;
        public Control CompactStrip = null!;
        public MainWindowAutosave Autosave = null!;
        public DockWorkspaceView Workspace = null!;
        public MainWindowKeyboard Keyboard = null!;
        public MainWindowTempoBar TempoBar = null!;
        public AvaloniaFileDialogs Dialogs = null!;
        public MainWindowSaving Saving = null!;
        public MainWindowMediaCollect Media = null!;
        public TabWindowRegistry Registry = null!;
        public ScorePreviewView ScorePreview = null!;
        public ContextMenuHost ContextMenus = null!;
        public MainWindowTrackListFit TrackListFit = null!;
        public ScrollViewer Score = null!;
        public EditorPaneSwitch EditorPane = null!;
        public ToolsPaneView Tools = null!;
        public ToolsPaneView Structure = null!;
        public ToolsPaneView Rhythm = null!;
        public ToolsPaneView Layout = null!;
        public MainWindowScaleFinder ScaleFinder = null!;
        public MainWindowFile File = null!;
        public RecordingPresenter.RecordingSession RecordingHooks = null!;
        public Action? LeaveLearn;
        public MainWindowLearnMode? LearnMode;
        public InstrumentPanelStrip? InstrumentStrip;
        public FretboardContextMenu? FretboardMenu;
        public Func<FretboardMode> FretboardMode = () => Services.Settings.FretboardMode.Tab;
        public Action SyncActiveEngine = null!;
    }

    /// <summary>Applies the window chrome where the constructor used to: title, icon, first-start size, restored placement and the background resource.</summary>
    private void ComposeWindow(MainWindowSettings? settings)
    {
        Title = PreviewTitle;
        var iconPath = System.IO.Path.Combine(global::System.AppContext.BaseDirectory, "Assets", "TabForge.ico");
        // The icon file is read after the first frame (it is not needed to paint it).
        EventHandler? setIcon = null;
        setIcon = (_, _) =>
        {
            Opened -= setIcon;
            AvaloniaUiThread.ForApplication().Post(() =>
            {
                if (System.IO.File.Exists(iconPath)) Icon = new WindowIcon(iconPath);
            }, TabForge.Platform.UiPriority.ApplicationIdle);
        };
        Opened += setIcon;
        var defaults = new AppSettings();   // the first-start window size is the default (AppSettings.WindowWidth and WindowHeight)
        Width = defaults.WindowWidth;
        Height = defaults.WindowHeight;
        MinWidth = EffectiveMinimumWidth(this);
        MinHeight = EffectiveMinimumHeight(this);
        var placed = MainWindowPlacement.Restore(this, settings);
        MainWindowPlacement.FollowSettings(this, settings);
        if (!placed)
        {
            // Screens/Position were not ready at construction (owner-PC MainLoop neighbourhood): one deferred
            // retry after the first Opened, then never again. Sync success needs no retry.
            EventHandler? retry = null;
            retry = (_, _) =>
            {
                Opened -= retry;
                MainWindowPlacement.Restore(this, settings);
            };
            Opened += retry;
        }
        Bind(BackgroundProperty, this.GetResourceObservable("WindowBackground"));
    }

    /// <summary>Where a score-dropped audio file lands: the running playback's song second, else the cursor bar's second.</summary>
    private static double PlaybackDropSeconds(MainWindowTabs songs, Transport.AvaloniaPlaybackSessions? playback)
    {
        var song = songs.Active;
        // The performed song second (as a recording lands), not the scheduler's own clock, which restarts at the bar playback started from.
        if (playback?.Existing(song) is { IsPlaying: true } session && session.PerformedSec is var sec && !double.IsNaN(sec))
            return Math.Max(0, sec);
        var bars = AudioClipTimelineRules.BarCount(song.Project);
        var bar = bars == 0 ? 0 : Math.Clamp(song.CursorBar, 0, bars - 1);
        var fraction = song.CursorCell / (double)Math.Max(1, MusicTime.BarSlots(song.Project, bar));
        return AudioClipTimelineRules.SecondsAtBar(song.Project, bar, fraction);
    }
    /// <summary>The status bar scale readout, which also opens the fretboard scale popup (tests).</summary>
    internal StatusScaleReadout? ScaleReadout { get; private set; }

    /// <summary>Builds the content frame where the constructor used to: title row/menu/compact strip, the notices, the status bar, approvals, the dock
    /// workspace, the layout scaler and the theme binding.</summary>
    private void ComposeFrame(MainWindowComposeState state)
    {
        ScaleReadout = state.StatusBar.Scale;
        Lifetime = new MainWindowLifetime(this, state.Keyboard, state.Songs, state.TempoBar, state.Dock, state.StatusBar, state.Panes.Selection, state.Songs, new ToolWindowKeyForwarding(this, state.Keyboard), new Shell.Win32.PluginEditorHotkeys(this, state.Keyboard))
        { FinishBeforeClose = state.LiveVideo.FinishBeforeClose, CommitBeforeClose = () => state.RecordingHooks?.StopRecording() };
        var leftStrip = new Features.LeftStrip.LeftStripFeature(state.Commands, state.Settings, _composerDrumHooks);
        var menu = MainWindowMenu.Build(state.Commands, this, new DockViewMenus(state.Dock, state.Settings, this,
            state.StatusBar.ShowTransient,
            realLayout: () => state.LearnMode?.RealLayout, mode: state.FretboardMode),
            state.Settings?.Settings.Hotkeys ?? new HotkeySettings(), state.EditorPane.Pills, state.File);
        if (state.Settings is { } iconSettings)
        {
            // Icon size: the menu row's icons are built once, so each applied size resizes them in place.
            void SizeIcons(AppSettings applied) { foreach (var box in menu.GetVisualDescendants().OfType<Control>().Where(c => c.Name == MenuRowToggles.PanelName).SelectMany(c => c.GetVisualDescendants()).OfType<Viewbox>()) box.Width = box.Height = IconSizing.Current; }
            iconSettings.SettingsChanged += SizeIcons;
            Closed += (_, _) => iconSettings.SettingsChanged -= SizeIcons;
        }
        leftStrip.Attach(menu, (Platform.Controls.CompactTrackStrip)state.CompactStrip);
        // The workspace's rails run from its top edge (under the menu or mode bar) to the top of the timeline, beside the fretboard row too,
        // so the timeline and track list below keep the full width.
        DockPanel.SetDock(leftStrip.Left, Dock.Left);
        DockPanel.SetDock(leftStrip.Right, Dock.Right);
        state.Workspace.LeftRail.Children.Add(leftStrip.Left);
        state.Workspace.RightRail.Children.Add(leftStrip.Right);
        state.Dock.Refresh();
        var titleRow = TitleBarView.For(this, state.Tabs, state.Commands);
        state.LiveVideo.RecordingChanged += titleRow.ShowRecording;
        state.LiveVideo.RecordingChanged += on => state.StatusBar.Activity.VideoRecording = on;   // the status bar's state word reads Recording
        var middleClick = new TabForge.Shell.MiddleClickTracker();
        titleRow.AddHandler(InputElement.PointerPressedEvent, (_, e) => TabBehaviourSettings.OnTitleBarPressed(e, state.Settings, middleClick), RoutingStrategies.Bubble);
        titleRow.AddHandler(InputElement.PointerReleasedEvent, (_, e) => TabBehaviourSettings.OnTitleBarReleased(e, state.Settings, state.Songs, middleClick), RoutingStrategies.Bubble);
        foreach (var top in new Control[] { titleRow, menu, state.CompactStrip }) DockPanel.SetDock(top, Dock.Top);
        var approvals = new MainWindowApprovalNotices(this, state.Songs, state.Settings, state.SyncActiveEngine, state.Registry.Services.Trust);
        approvals.Register(state.Commands);
        // All persistent notices live on the single top bar; the bottom rows stay docked but hidden.
        state.Autosave.AttachNotificationBar(state.TopBar);
        approvals.AttachNotificationBar(state.TopBar);
        PreferencesActions = new Views.PreferencesRowActions
        {
            RunCommand = id => state.Commands.Run(id),
            ManageLinkedAudio = owner => approvals.ShowLinkedAudioReviewAsync(owner),
            ManageQuarantine = approvals.ShowQuarantineAsync,
            ConfigureAsio = driver => Playback?.Engine?.ShowAsioPanelAsync(driver) ?? Task.FromResult("The audio engine is not available."),
            RunningAsioDevice = () => Playback?.Engine?.RunningAsioDevice,   // the same client App.Engine holds (AvaloniaPlaybackHost hands it to the sessions)
        };
        DockPanel.SetDock(state.Notice, Dock.Bottom);
        DockPanel.SetDock(state.Autosave.Notice, Dock.Bottom);
        // The "Video saved" strip sits at the top, above the workspace (and its fretboard pane), not under the status bar.
        DockPanel.SetDock(state.LiveVideo.SavedNotice, Dock.Top);
        var framed = titleRow.Frame(new DockPanel
        {
            LastChildFill = true,
            Children =
            {
                titleRow, menu, state.CompactStrip, state.LiveVideo.SavedNotice, state.Notice, state.Autosave.Notice, state.StatusBar.View,
                approvals.MediaNotice, approvals.TrustNotice, state.Workspace,
            },
        });
        var scaler = new LayoutTransformControl { Child = framed };
        Content = scaler;
        if (state.Settings is not null)
        {
            var theme = new ThemeSettingsBinding(this, scaler, state.Settings, state.Panes);
            Closed += (_, _) => theme.Dispose();
        }
        // The minimum size follows the UI scale now and at every scale change (each main window re-reads its own scale), and is clamped to the
        // screen again once the window is open (screens may not be known while it is built), on another screen and when the screens change.
        ApplyScaledMinimum();
        ThemeSettingsBinding.UiScaleChanged += ApplyScaledMinimum;
        EventHandler screensChanged = (_, _) => ApplyScaledMinimum();
        Opened += (_, _) =>
        {
            ApplyScaledMinimum();
            if (Screens is { } screens) screens.Changed += screensChanged;
        };
        ScalingChanged += (_, _) => ApplyScaledMinimum();
        PositionChanged += (_, _) => ApplyScaledMinimum();   // a move can reach another screen (cheap: a screen lookup and two compares)
        Closed += (_, _) =>
        {
            ThemeSettingsBinding.UiScaleChanged -= ApplyScaledMinimum;
            if (Screens is { } screens) screens.Changed -= screensChanged;
        };
    }

    private void ApplyScaledMinimum()
    {
        var (width, height) = (EffectiveMinimumWidth(this), EffectiveMinimumHeight(this));
        if (MinWidth != width) MinWidth = width;
        if (MinHeight != height) MinHeight = height;
    }
}
