// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class MainWindow
{
    internal static Action? TrimLauncherWorkingSet { get; set; }
    internal int GameReclaims { get; private set; }

    private void ObserveIdlePages(Workbench vm)
    {
        // As in WPF, coalesce a burst of navigation and postpone collection
        // while the user is still typing, dragging or scrolling. No idle poll.
        long lastInput = Environment.TickCount64;
        long baseline = GC.GetTotalAllocatedBytes();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        void Input(object? sender, RoutedEventArgs e) => lastInput = Environment.TickCount64;
        void Changed()
        {
            lastInput = Environment.TickCount64;
            if (!timer.IsEnabled)
            {
                timer.Interval = TimeSpan.FromSeconds(8);
                timer.Start();
            }
        }
        void Release(object? sender, EventArgs e)
        {
            timer.Stop();
            if (closing || vm.Lifetime.IsCancellationRequested || !IsVisible ||
                WindowState == WindowState.Minimized || LauncherActivity.For(this).Sleeping) return;
            long wait = 8000 - (Environment.TickCount64 - lastInput);
            if (wait > 0)
            {
                timer.Interval = TimeSpan.FromMilliseconds(wait);
                timer.Start();
                return;
            }
            long total = GC.GetTotalAllocatedBytes();
            bool busy = vm.Running || vm.Working || vm.Scanning || vm.JavaScanning || DialogLayer.IsVisible;
            if (!busy && vm.IsHome && total - baseline >= 32L << 20) Host.ReleaseInactivePreviews();
            if (PageMemoryScope.TryReclaimIdle(total - baseline, busy, out var retry)) baseline = total;
            else if (retry > TimeSpan.Zero)
            {
                timer.Interval = retry;
                timer.Start();
            }
        }
        timer.Tick += Release;
        vm.PageUpdated += Changed;
        AddHandler(PointerMovedEvent, Input, RoutingStrategies.Tunnel, true);
        AddHandler(PointerWheelChangedEvent, Input, RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, Input, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, Input, RoutingStrategies.Tunnel, true);
        Closed += (_, _) =>
        {
            timer.Stop();
            timer.Tick -= Release;
            vm.PageUpdated -= Changed;
            RemoveHandler(PointerMovedEvent, Input);
            RemoveHandler(PointerWheelChangedEvent, Input);
            RemoveHandler(PointerPressedEvent, Input);
            RemoveHandler(KeyDownEvent, Input);
        };
    }

    // Follow the WPF host's activity policy. There is no periodic collection;
    // losing focus outside a running game must not trigger the expensive pass.
    private void ObserveBackground(Workbench vm)
    {
        ObserveIdlePages(vm);
        var activity = LauncherActivity.For(this);
        var scene = Wallpaper.Scene(vm)!;
        CancellationTokenSource? idle = null;
        long last = 0;
        bool opened = false, closed = false;
        bool Hidden() => !IsVisible || WindowState == WindowState.Minimized;
        bool Focused() => !Hidden() && IsActive;
        bool Playing() => vm.Running && vm.ProcessActive && !vm.Launching;
        bool Busy() => vm.Working || vm.Scanning || vm.JavaScanning || DialogLayer.IsVisible ||
            Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.Windows.Any(w => w.IsActive && w.IsVisible && w.WindowState != WindowState.Minimized);
        bool CanTrim(CancellationToken ct) =>
            !closed && !ct.IsCancellationRequested && Playing() && activity.Sleeping && !Focused();

        async Task<bool> StillIdle(CancellationToken ct)
        {
            while (CanTrim(ct) && Busy()) await Task.Delay(3000, ct);
            return CanTrim(ct);
        }
        void Cancel()
        {
            idle?.Cancel();
            idle?.Dispose();
            idle = null;
        }

        async Task ReleaseAsync(CancellationToken ct)
        {
            try
            {
                long delay = last == 0 ? 0 : 30000 - (Environment.TickCount64 - last);
                await Task.Delay((int)Math.Max(1500, delay), ct);
                if (!await StillIdle(ct)) return;
                Host.ReleaseInactivePreviews();
                scene.ReleasePausedResources(Hidden());
                if (Hidden() && DesktopGlass != null)
                {
                    DesktopGlass.Dispose();
                    DesktopGlass = null;
                }
                // Let the compositor drop the retired scene before compacting.
                await Task.Delay(400, ct);
                if (!await StillIdle(ct)) return;
                await Task.Run(() =>
                {
                    DependencyReview.TrimIdleMemory();
                    ModRelations.TrimIdleMemory();
                    ct.ThrowIfCancellationRequested();
                    PageMemoryScope.ReclaimForGame();
                }, ct);
                if (!await StillIdle(ct)) return;
                last = Environment.TickCount64;
                GameReclaims++;
                TrimLauncherWorkingSet?.Invoke();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning("Launcher background cleanup: {0}", error.GetType().Name);
            }
        }

        void Activity()
        {
            // Hide can detach the visual tree before Deactivated arrives.
            // After the first Opened, that is precisely the time to release it.
            if (closed || !opened) return;
            var playing = Playing();
            bool sleep = LauncherActivity.ShouldSleep(IsVisible, WindowState == WindowState.Minimized, IsActive, playing);
            bool changed = activity.Sleeping != sleep;
            activity.SetSleeping(sleep);
            if (!Hidden() && DesktopGlass == null) DesktopGlass = CreateDesktopGlass?.Invoke(this);
            scene.SetActivity(sleep, Hidden());
            if (!playing) last = 0;
            if (!playing || !sleep || Focused())
            {
                Cancel();
                if (changed && sleep && !playing) PageMemoryScope.ScheduleBackgroundTrim(activity);
            }
            else if (idle == null)
            {
                idle = CancellationTokenSource.CreateLinkedTokenSource(vm.Lifetime.Token);
                _ = ReleaseAsync(idle.Token);
            }
        }
        void FirstShow(object? sender, EventArgs e) { opened = true; Activity(); }
        void Focus(object? sender, EventArgs e) => Activity();
        void State(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) Activity();
        }
        void Model(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(vm.Running) or nameof(vm.ProcessActive) or nameof(vm.Launching)) Activity();
        }
        Opened += FirstShow;
        Activated += Focus;
        Deactivated += Focus;
        PropertyChanged += State;
        vm.PropertyChanged += Model;
        Closed += (_, _) =>
        {
            closed = true;
            Cancel();
            vm.PropertyChanged -= Model;
            PropertyChanged -= State;
            Opened -= FirstShow;
            Deactivated -= Focus;
            Activated -= Focus;
        };
    }
}

public sealed partial class WorkspaceHost
{
    internal void ReleaseInactivePreviews()
    {
        // Keep account sessions, selections, form state and unsaved notes intact.
        thumbnails.Clear();
        if (vm.IsHome && !vm.Working) cached.Clear();
    }
}
