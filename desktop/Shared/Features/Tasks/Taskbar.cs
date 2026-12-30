// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using MeloongCore;
using PCLCS.Applications;
using PCLCS.Loaders;
#if PCLLF_CLASSIC
using LoadingState = PCL.MyLoading.MyLoadingState;
#else
using LoadingState = PCL.LauncherLoadingState;
#endif

namespace PCL;

// Only the WPF adapter owns native taskbar writes. The scheduler and Core
// registry never dispatch work to a window or hold a reference to a control.
internal sealed class LegacyLoaderTaskbarHost<TLoader> {
    internal required Action<TLoader> Retire;
    internal required Func<int> ReadLastState;
    internal required Action<double> SetTaskbarValue;
}

public static partial class ModLoader {
    private static LauncherTaskRegistry Registry => LauncherApplicationServices.Session.Tasks;
    public static ConcurrentList<LoaderBase> LoaderTaskbar {
        get => LauncherApplicationServices.TaskOwner.RuntimeTasks;
        set => LauncherApplicationServices.TaskOwner.RuntimeTasks = value;
    }

    internal static bool HasTaskbarWork => LoaderTaskbar.Count > 0 || Registry.HasActiveWork;
    internal static bool HasTaskCards => LauncherApplicationServices.TaskOwner.HasVisibleRows;

    internal static bool HasOtherTask(LoaderBase? ownTask) {
        Guid? except = ownTask == null ? null : LauncherApplicationServices.TaskOwner.Observe(ownTask).OperationId;
        return Registry.HasVisibleWork(except: except) ||
            LoaderTaskbar.Any(task => task.Show && !ReferenceEquals(task, ownTask) && task.State == ModBase.LoadState.Loading);
    }

    internal static IEnumerable<string> ConflictingTaskNames(string? targetPath = null) =>
        NativeTaskbar.Rows.ConflictingNames(targetPath).Concat(Registry.GetUpdates()
            .Where(row => !row.Snapshot.IsSettled && (targetPath == null || row.Details?.TargetPath == null ||
                PathUtils.IsSame(row.Details.TargetPath, targetPath))).Select(row => row.Snapshot.Name)).Distinct();

    internal static IEnumerable<Action> TaskbarCancels() => LauncherApplicationServices.Tasks.GetTasks()
        .Select(handle => (Action)(() => handle.RequestCancellation(allowWaiting: true)));

    // Only cancel the visible operations that prompted this exit. Hidden game launches
    // have their own lifetime. Retain the handles even when a taskbar row disappears.
    internal static async Task<bool> CancelDownloadsForExitAsync(int timeoutMs = 10000) {
        using var deadline = new CancellationTokenSource(timeoutMs);
        var token = deadline.Token;
        try {
            // Sampling and cancellation can call back into a producer. Keep both off
            // the dispatcher and let a stalled producer veto this attempt, not force exit.
            await Task.Run(async () => {
                var tasks = LauncherApplicationServices.Tasks.GetTasks()
                    .Where(handle => handle.ReadSnapshot() is { Show: true, IsSettled: false }).ToArray();
                foreach (var handle in tasks) {
                    token.ThrowIfCancellationRequested();
                    handle.RequestCancellation(allowWaiting: true);
                }
                while (tasks.Any(handle => !handle.ReadSnapshot().IsSettled))
                    await Task.Delay(50, token).ConfigureAwait(false);
                Registry.Refresh();
            }, token).WaitAsync(token).ConfigureAwait(false);
            return !token.IsCancellationRequested;
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            return false;
        } catch (Exception error) {
            Logger.Warn(error, "等待任务结束失败");
            return false;
        }
    }

    internal static double? VisibleProgress() => LauncherApplicationServices.TaskOwner.ReadProgress(visibleOnly: true);
    // The native Windows progress bar also covers the hidden game launch job.
    private static double? TaskbarProgress() => LauncherApplicationServices.TaskOwner.ReadProgress(visibleOnly: false);

    private static volatile bool detached;
    private static readonly DesktopTaskbar NativeTaskbar = new();
    public static double LoaderTaskbarProgress;
    private static TaskbarItemProgressState LoaderTaskbarProgressLast;

    private sealed class DesktopTaskbar {
        // Initializers of other partial declarations need not have run yet.
        private readonly Lazy<LegacyLoaderTaskbar<LoaderBase, ModBase.LoadState, LoadingState>> rows =
            new(() => new(NativeLoaderHost, () => LoaderTaskbar));
        internal LegacyLoaderTaskbar<LoaderBase, ModBase.LoadState, LoadingState> Rows => rows.Value;
        private readonly LegacyLoaderTaskbarHost<LoaderBase> view = new() {
            Retire = task => LauncherApplicationServices.TaskOwner.Retire(task),
            ReadLastState = () => (int)LoaderTaskbarProgressLast,
            SetTaskbarValue = value => {
                if (ModMain.FrmMain?.TaskbarItemInfo is { } info) info.ProgressValue = value;
            }
        };

        internal void RetireRows(bool detach = false) {
            foreach (var task in Rows.Refresh(detach)) view.Retire(task);
        }

        internal void Refresh() {
            try {
                RetireRows();
                if (detached) return;
                double? current = TaskbarProgress();
                double next = current ?? 1;
                LoaderTaskbarProgress = next <= 0 || next >= 1 || LoaderTaskbarProgress > next
                    ? next : LoaderTaskbarProgress * .9 + next * .1;
#if PCLLF_CLASSIC
                if (ModMain.FrmMain?.BtnExtraDownload is { } button) button.Progress = LoaderTaskbarProgress;
#else
                ModMain.FrmMain?.RefreshTaskButton();
#endif
                TaskbarItemProgressState state = current == null || LoaderTaskbarProgress >= 1
                    ? TaskbarItemProgressState.None : LoaderTaskbarProgress < .015
                    ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.Normal;
                if (state == TaskbarItemProgressState.Normal) view.SetTaskbarValue(LoaderTaskbarProgress);
                if (view.ReadLastState() == (int)state) return;
                LoaderTaskbarProgressLast = state;
                if (ModMain.FrmMain?.TaskbarItemInfo is { } info) info.ProgressState = state;
                ModMain.FrmMain?.RefreshTaskButton();
            } catch (Exception error) {
                Logger.Error(error, "刷新任务栏进度显示失败");
            }
        }
    }

    public static void LoaderTaskbarAdd<T>(LoaderCombo<T> Loader) {
        LauncherApplicationServices.TaskOwner.Track(Loader);
        NativeTaskbar.Rows.Add(Loader);
        // The source shell may finish creating follow-up work after it closed.
        // Transfer the row immediately so the static compatibility list does not
        // retain a retired producer and its callbacks indefinitely.
        if (detached) NativeTaskbar.RetireRows(detach: true);
        else ModMain.WakeMainTimer();
    }

    public static double LoaderTaskbarProgressGet() {
        Registry.Refresh();
        return TaskbarProgress() ?? 1;
    }

#if !PCLLF_CLASSIC
    private const int TaskbarRefreshIntervalMs = 200;
    private static DispatcherOperation? TaskbarRefreshPending;
    private static long NextTaskbarRefresh;
#endif
    public static void LoaderTaskbarProgressRefresh() {
        if (detached || LoaderTaskbarProgress == 1 && LoaderTaskbarProgressLast == TaskbarItemProgressState.None && !HasTaskbarWork) return;
#if PCLLF_CLASSIC
        NativeTaskbar.Refresh();
#else
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted ||
            TaskbarRefreshPending?.Status == DispatcherOperationStatus.Pending || Environment.TickCount64 < NextTaskbarRefresh) return;
        // Let input and rendering run first. Keep a single queued pass on the modern shell.
        TaskbarRefreshPending = dispatcher.InvokeAsync(() => {
            NextTaskbarRefresh = Environment.TickCount64 + TaskbarRefreshIntervalMs;
            if (!detached) NativeTaskbar.Refresh();
        }, DispatcherPriority.Background);
#endif
    }

    internal static void AttachTaskbar(FormMain owner) {
        TaskbarBinding? binding = null;
        owner.Loaded += (_, _) => {
            if (binding != null) return;
            detached = false;
            LoaderTaskbarProgressLast = TaskbarItemProgressState.None;
            binding = new TaskbarBinding(owner);
            try {
                owner.RefreshTaskButton();
                LoaderTaskbarProgressRefresh();
            } catch {
                // A failure during replacement must not pin the rejected window.
                binding?.Dispose();
                binding = null;
                throw;
            }
        };
        owner.Unloaded += (_, _) => {
            binding?.Dispose();
            binding = null;
        };
        owner.Closed += (_, _) => {
            binding?.Dispose();
            binding = null;
            if (ModMain.FrmMain != null && !ReferenceEquals(ModMain.FrmMain, owner)) return;
            detached = true;
#if !PCLLF_CLASSIC
            TaskbarRefreshPending?.Abort();
            TaskbarRefreshPending = null;
            NextTaskbarRefresh = 0;
#endif
            NativeTaskbar.RetireRows(detach: true);
        };
    }

    // One listener per mounted window, including while it is preparing to take
    // over. It only invalidates presentation. The original producer owns hints.
    private sealed class TaskbarBinding : IDisposable {
        private FormMain? owner;
        private readonly IDisposable subscription;
        private int queued;
        private long revision;

        internal TaskbarBinding(FormMain owner) {
            this.owner = owner;
            subscription = Registry.Subscribe(Changed, replay: true);
        }

        private void Changed(TaskUpdate update) {
            if (update.Revision <= revision) return;
            revision = update.Revision;
            var window = Volatile.Read(ref owner);
            if (window == null || window.Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref queued, 1) != 0) return;
            window.Dispatcher.InvokeAsync(Refresh, DispatcherPriority.Background);
        }

        private void Refresh() {
            Interlocked.Exchange(ref queued, 0);
            if (owner == null || !ReferenceEquals(owner, ModMain.FrmMain)) return;
            ModMain.WakeMainTimer();
            owner.RefreshTaskButton();
            LoaderTaskbarProgressRefresh();
        }

        public void Dispose() {
            Interlocked.Exchange(ref owner, null);
            subscription.Dispose();
        }
    }
}
