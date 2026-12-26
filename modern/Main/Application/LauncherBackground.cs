// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using PCLCS;

namespace PCL;

public partial class FormMain {
    private int _gameActivityQueued;
    private bool _activityClosed, _switchSuspended;
    private volatile bool _backgroundSleeping;
    private DispatcherTimer? _cleanup;
    private long _allocatedAtLastPass = GC.GetTotalAllocatedBytes();
    private long _lastInput;
    internal bool IsBackgroundSleeping => _backgroundSleeping;

    private void BindBackgroundActivity() {
        // Both shells keep their own window and cache. Subscribe only for this window's lifetime.
        var profile = Settings.Entries[VisualProfiles.Key];
        void ProfileChanged(object value) {
            if (_activityClosed || Dispatcher.HasShutdownStarted) return;
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.InvokeAsync(() => ProfileChanged(value));
                return;
            }
            if (!ReferenceEquals(ModMain.FrmMain, this)) return;
#if PCLLF_CLASSIC
            ApplyClassicVisualProfile();
#else
            RefreshGlassShell();
            RefreshShellSwitcher();
#endif
        }
        Loaded += (_, _) => {
            profile.OnChanged -= ProfileChanged;
            if (!_activityClosed) profile.OnChanged += ProfileChanged;
        };
        PreviewMouseDown += (_, _) => _lastInput = Environment.TickCount64;
        PreviewMouseWheel += (_, _) => _lastInput = Environment.TickCount64;
        PreviewKeyDown += (_, _) => _lastInput = Environment.TickCount64;
        SizeChanged += (_, _) => QueueIdleCleanup();
        Loaded += (_, _) => {
            QueueIdleCleanup();
            ModWatcher.GameActivityChanged -= QueueGameSleep;
            ModWatcher.GameActivityChanged += QueueGameSleep;
            UpdateGameSleep();
        };
        Activated += (_, _) => UpdateGameSleep();
        Deactivated += (_, _) => UpdateGameSleep();
        StateChanged += (_, _) => UpdateGameSleep();
        IsVisibleChanged += (_, _) => UpdateGameSleep();
        Closed += (_, _) => {
            _activityClosed = true;
            profile.OnChanged -= ProfileChanged;
            _cleanup?.Stop();
            _cleanup = null;
            ModWatcher.GameActivityChanged -= QueueGameSleep;
            if (ReferenceEquals(ModMain.FrmMain, this)) ModMain.SetBackgroundSleep(false);
        };
    }

    // One idle pass after a burst of navigation. The old page keeps its visual
    // tree throughout the exit motion and can still be re-entered mid-transition.
    internal void QueueIdleCleanup() {
        if (_activityClosed || !IsLoaded || Dispatcher.HasShutdownStarted) return;
        _lastInput = Environment.TickCount64;
        if (_cleanup == null) {
            _cleanup = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher);
            _cleanup.Tick += ReleaseIdleResources;
        }
        if (!_cleanup.IsEnabled) {
            _cleanup.Interval = TimeSpan.FromSeconds(8);
            _cleanup.Start();
        }
    }

    private void ReleaseIdleResources(object? sender, EventArgs args) {
        if (_cleanup == null) return;
        _cleanup.Stop();
        if (_activityClosed || !IsLoaded || !ReferenceEquals(ModMain.FrmMain, this)) return;
        long wait = 8000 - (Environment.TickCount64 - _lastInput);
        if (wait > 0) {
            _cleanup.Interval = TimeSpan.FromMilliseconds(wait);
            _cleanup.Start();
            return;
        }
        ReleaseDetachedPages();
        PCLLF.Wpf.Glass.UiEffects.TrimBackgroundCache(this);
        var total = GC.GetTotalAllocatedBytes();
        if (!_backgroundSleeping && !LauncherApplicationServices.IsLaunchActive() &&
            PageMemoryScope.TryReclaimIdle(total - _allocatedAtLastPass)) _allocatedAtLastPass = total;
    }

    partial void ReleaseDetachedPages();

    internal void SuspendForShellSwitch(bool pending) {
        if (_switchSuspended == pending) return;
        _switchSuspended = pending;
        UpdateGameSleep();
    }

    private void QueueGameSleep() {
        if (Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _gameActivityQueued, 1) != 0) return;
        Dispatcher.InvokeAsync(() => {
            Interlocked.Exchange(ref _gameActivityQueued, 0);
            UpdateGameSleep();
        });
    }

    // Both vanilla and MultiMC/Prism report their live process group through ModWatcher.
    // Never suspend that group, the dispatcher, or a separate log window.
    private void UpdateGameSleep() {
        if (_activityClosed || !IsLoaded || !ReferenceEquals(ModMain.FrmMain, this)) return;
        bool playing = Volatile.Read(ref ModWatcher.HasRunningMinecraft);
        // Losing focus alone does not put the UI to sleep, but the wallpaper can still do less work.
        GlassVideoWallpaper.SetWindowActivity(IsActive, playing);
        bool next = _switchSuspended || LauncherActivity.ShouldSleep(IsVisible, WindowState == WindowState.Minimized, IsActive, playing);
        if (_backgroundSleeping == next) return;
        _backgroundSleeping = next;
        ModMain.SetBackgroundSleep(next);
#if PCLLF_CLASSIC
        RefreshClassicSpectrum();
#endif
        ModTheme.RefreshDecorations();
        if (glassShell != null) glassShell.UpdateGameActivity();
        else GlassVideoWallpaper.SetPaused(next);
        var activity = LauncherActivity.For(this);
        activity.SetSleeping(next);
        if (next && !_switchSuspended) {
            PCLLF.Wpf.Glass.UiEffects.TrimBackgroundCache(this);
            PageMemoryScope.ScheduleBackgroundTrim(activity);
        }
    }
}
