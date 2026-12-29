// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MeloongCore;
using PCLCS;

namespace PCL;

public partial class FormMain {
    private int _gameActivityQueued;
    private bool _activityClosed, _switchSuspended;
    private volatile bool _backgroundSleeping;
    private DispatcherTimer? _cleanup;
    private bool _memoryOnlyRetry;
    private DispatcherTimer? _gameMemoryTimer;
    private CancellationTokenSource? _gameIdle;
    private long _lastGameReclaim;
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
            StopGameReclaim();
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
        if (!_cleanup.IsEnabled || _memoryOnlyRetry) {
            _memoryOnlyRetry = false;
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
        if (!_memoryOnlyRetry) {
            ReleaseDetachedPages();
            PCLLF.Wpf.Glass.UiEffects.TrimBackgroundCache(this);
        }
        _memoryOnlyRetry = false;
        if (_backgroundSleeping || _switchSuspended) return;
        var total = GC.GetTotalAllocatedBytes();
        if (PageMemoryScope.TryReclaimIdle(total - _allocatedAtLastPass, IsMouseCaptureWithin || HasForegroundWork(), out var retry)) {
            _allocatedAtLastPass = total;
        } else if (retry > TimeSpan.Zero) {
            _memoryOnlyRetry = true;
            _cleanup.Interval = retry;
            _cleanup.Start();
        }
    }

    private static bool HasForegroundWork() =>
        LauncherApplicationServices.IsLaunchActive() || LauncherApplicationServices.IsAccountOperationActive() ||
        ModLoader.LoaderTaskbar.Any(task => task.State == ModBase.LoadState.Loading);

    partial void ReleaseDetachedPages();

    // A window can already be asleep when the game process appears. Keep this
    // lifetime independent from ordinary minimization and from a shell handoff.
    private void UpdateGameReclaim(bool playing, bool sleeping) {
        if (!playing) _lastGameReclaim = 0;
        if (!playing || !sleeping || _switchSuspended || IsActive) {
            StopGameReclaim();
            return;
        }
        if (_gameIdle != null) return;
        _gameIdle = new CancellationTokenSource();
        if (_gameMemoryTimer == null) {
            _gameMemoryTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher);
            _gameMemoryTimer.Tick += ReclaimForGame;
        }
        // Debounce short focus changes. A rapid series of Alt-Tab switches
        // must not repeatedly force a collection and refault the same pages.
        long delay = _lastGameReclaim == 0 ? 0 : 30000 - (Environment.TickCount64 - _lastGameReclaim);
        _gameMemoryTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1500, delay));
        _gameMemoryTimer.Start();
    }

    private void StopGameReclaim() {
        _gameMemoryTimer?.Stop();
        _gameIdle?.Cancel();
        _gameIdle?.Dispose();
        _gameIdle = null;
    }

    private bool CanReclaimForGame(CancellationToken token) {
        if (token.IsCancellationRequested || _activityClosed || _switchSuspended || !_backgroundSleeping ||
            IsActive || !IsLoaded || Dispatcher.HasShutdownStarted ||
            !Volatile.Read(ref ModWatcher.HasRunningMinecraft) || !ReferenceEquals(ModMain.FrmMain, this)) return false;
        // Keep the launcher responsive while it is still preparing the game,
        // transferring files, or interacting with the user in another window.
        if (HasForegroundWork() ||
            Application.Current.Windows.OfType<Window>().Any(w => w.IsActive)) {
            _gameMemoryTimer!.Interval = TimeSpan.FromSeconds(3);
            _gameMemoryTimer.Start();
            return false;
        }
        return true;
    }

    private void ReclaimForGame(object? sender, EventArgs args) {
        _gameMemoryTimer!.Stop();
        try {
            if (_gameIdle == null || !CanReclaimForGame(_gameIdle.Token)) return;
            var token = _gameIdle.Token;
            ReleaseDetachedPages();
            PCLLF.Wpf.Glass.UiEffects.TrimGameBackgroundCache(this);
            GlassVideoWallpaper.ReleasePausedDecoder();
            _ = ReclaimGameCachesAsync(token);
        } catch (Exception error) { Logger.Warn(error, "释放游戏后台界面缓存失败", LogBehavior.None); }
    }

    private async Task ReclaimGameCachesAsync(CancellationToken token) {
        try {
            // Let the dispatcher and decoder release their last references first.
            await Task.Delay(400, token).ConfigureAwait(false);
            if (!await StillIdle().ConfigureAwait(false)) return;
            ModDependencyInspector.TrimIdleMemory();
            // The log window can become active without activating its owner.
            // Re-check it and task activity before each process-wide operation.
            if (!await StillIdle().ConfigureAwait(false) || token.IsCancellationRequested) return;
            PageMemoryScope.ReclaimForGame();
            await Dispatcher.InvokeAsync(() => {
                if (!CanReclaimForGame(token)) return;
                _lastGameReclaim = Environment.TickCount64;
                // The pseudo-handle denotes this process only. No changes to Java,
                // other processes, system caches or working-set limits.
                if (OperatingSystem.IsWindows()) _ = EmptyLauncherWorkingSet(new IntPtr(-1));
            }, DispatcherPriority.ApplicationIdle, token).Task.ConfigureAwait(false);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Logger.Warn(error, "回收启动器后台内存失败", LogBehavior.None); }
        Task<bool> StillIdle() => Dispatcher.InvokeAsync(() => CanReclaimForGame(token),
            DispatcherPriority.ApplicationIdle, token).Task;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyLauncherWorkingSet(IntPtr currentProcess);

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
        UpdateGameReclaim(playing, next);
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
            if (!playing) PageMemoryScope.ScheduleBackgroundTrim(activity);
        }
    }
}
