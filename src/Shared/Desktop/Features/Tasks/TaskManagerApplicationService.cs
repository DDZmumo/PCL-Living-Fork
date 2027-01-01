// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using MeloongCore;
using PCLCS;
using PCLCS.Applications;

namespace PCL;

internal sealed record TaskManagerItem(Guid OperationId, ApplicationTaskSnapshot Task, bool CanClose, bool Cancelling,
    string ActionHint, string? Error, IReadOnlyList<TaskStage> Stages, TaskStageKind Kind) {
    internal bool Finishing => !Task.IsSettled && (Task.State is ApplicationTaskState.Succeeded or ApplicationTaskState.Failed ||
        Task.State == ApplicationTaskState.Running && !Task.CancellationAllowed && !Cancelling);
}

internal readonly record struct TaskTransferMetrics(double Progress, bool HasActiveTasks, long DownloadRate, long ReadRate,
    long WriteRate, int RemainingFiles, bool DownloadCountEstimated);

/// <summary>The producing adapter translates its own loaders. Both frontends read only immutable session rows.</summary>
internal sealed class TaskManagerApplicationService {
    private readonly ConcurrentDictionary<Guid, byte> cancelling = new();
    private readonly PCLCS.FileTaskProgress.IoRateSampler rates = new();
    private static TaskApplicationService<ModLoader.LoaderBase> Owner => LauncherApplicationServices.TaskOwner;

    internal IReadOnlyList<TaskManagerItem> ReadItems() => Owner.ReadRows().Select(ReadItem).ToArray();
    internal void ResetRates() => rates.Reset();

    internal static TaskNetworkSample ReadNetwork() {
        int threads = Math.Max(0, System.Threading.Volatile.Read(ref ModNet.NetTaskThreadCount));
        int remaining = System.Threading.Volatile.Read(ref ModNet.NetManager.FileRemain);
        return new(ModNet.NetManager.Speed, Math.Max(0, remaining), remaining < 0, threads,
            threads > 0 || remaining > 0 ? ModNet.NetTaskThreadLimit : 0);
    }

    internal static (int Active, int Limit) ReadDownloadThreads() {
        var network = Owner.ReadNetwork();
        return (network.ActiveThreads, network.ThreadLimit);
    }

    internal TaskTransferMetrics SampleTransfers(IReadOnlyList<TaskManagerItem> items) {
        var active = items.Where(item => !item.Task.IsSettled).ToArray();
        if (active.Length == 0) {
            rates.Reset();
            return new(1, false, 0, 0, 0, 0, false);
        }

        rates.Sample();
        var network = Owner.ReadNetwork();
        return new(Math.Clamp(active.Average(item => item.Task.Progress), 0, 1), true,
            network.DownloadRate + (long)rates.DownloadPerSecond, (long)rates.ReadPerSecond, (long)rates.WritePerSecond,
            network.RemainingFiles + PCLCS.FileTaskProgress.ActiveDownloads, network.Estimated);
    }

    internal void CloseOrCancel(Guid operationId) {
        var item = ReadItems().FirstOrDefault(value => value.OperationId == operationId);
        if (item == null || !item.CanClose) return;
        if (item.Task.State == ApplicationTaskState.Failed) {
            Owner.DismissFailure(operationId);
            ModMain.FrmMain?.RefreshTaskButton();
            return;
        }

        var handle = Owner.GetTasks().FirstOrDefault(task => task.OperationId == operationId);
        if (handle == null || !cancelling.TryAdd(operationId, 0)) return;
        try {
            ModBase.RunInThread(() => {
                try { handle.RequestCancellation(allowWaiting: true); }
                catch (Exception error) { Logger.Warn(error, "取消任务失败"); }
                finally {
                    cancelling.TryRemove(operationId, out _);
                    LauncherApplicationServices.Session.Tasks.Refresh();
                }
            });
        } catch (Exception error) {
            cancelling.TryRemove(operationId, out _);
            Logger.Warn(error, "无法启动任务取消操作");
        }
    }

    private TaskManagerItem ReadItem(TaskUpdate update) {
        var snapshot = update.Snapshot;
        var details = update.Details;
        bool failed = snapshot.State == ApplicationTaskState.Failed;
        bool import = details?.Kind == TaskStageKind.MmcImport;
        // A click alone does not count as an accepted cancellation. MMC can
        // enter a non-cancellable publication phase between a click and dispatch.
        bool requested = !failed && (snapshot.State == ApplicationTaskState.CancellationRequested || details?.CancellationRequested == true);
        bool canClose = failed ? snapshot.IsSettled : snapshot.CancellationAllowed &&
            snapshot.State is ApplicationTaskState.Running or ApplicationTaskState.Waiting &&
            !requested && !cancelling.ContainsKey(update.OperationId);
        string hint = requested ? "正在取消，等待文件操作结束" :
            failed && snapshot.IsSettled ? "关闭任务" :
            !snapshot.CancellationAllowed && import ? "正在保存导入结果，请等待文件操作结束" :
            !canClose ? "正在收尾，等待文件操作结束" : import ? "取消导入" : "取消任务";
        return new(update.OperationId, snapshot, canClose, requested, LauncherText.Get(hint),
            failed ? details?.Error ?? LauncherText.Get("任务失败") : null, details?.Stages ?? [], details?.Kind ?? TaskStageKind.Loader);
    }

    internal static ApplicationTaskSnapshot ReadTask(ModLoader.LoaderBase task) => new(task.Uuid, task.Name,
        task.State switch {
            ModBase.LoadState.Waiting => ApplicationTaskState.Waiting,
            ModBase.LoadState.Loading => ApplicationTaskState.Running,
            ModBase.LoadState.Finished => ApplicationTaskState.Succeeded,
            ModBase.LoadState.Failed => ApplicationTaskState.Failed,
            ModBase.LoadState.Canceled => ApplicationTaskState.CancellationRequested,
            _ => throw new InvalidOperationException("Unknown loader state.")
        }, task.Progress, task.HasPendingTaskbarWork || task is IMmcTaskOperation { ProducerCompleted: false }
            ? true : task.HasActiveWorkload, task.Error?.GetType().FullName, task.Show,
            task is not IMmcTaskOperation operation || !operation.CancellationRequested && !operation.DecisionStarted && !operation.ProducerCompleted);

    internal static TaskDetails Describe(ModLoader.LoaderBase task, ApplicationTaskSnapshot snapshot) {
        string? error = snapshot.State == ApplicationTaskState.Failed
            ? PCLCS.MicrosoftLoginFailure.Summary(task.Error) ?? task.Error?.GetDisplay(true) ?? LauncherText.Get("任务失败") : null;
        bool requested = task is IMmcTaskOperation { CancellationRequested: true };
        if (task is IMmcImportProgressOperation mmc)
            return new(mmc.ImportProgress.Snapshot(task.State).Select(ImportStage), TaskStageKind.MmcImport,
                error, requested, task.TaskTargetPath);

        var children = new List<ModLoader.LoaderBase>();
        if (GeneralUtils.IsGenericInstanceOf(task, typeof(ModLoader.LoaderCombo<>)))
            ModLoader.LoaderCombo<object>.GetLoaderList(task, ref children);
        if (ModpackUpdateFlow.GetStageSnapshot(children) is { } pack)
            return new(pack.Select(PackStage), TaskStageKind.PackUpdate, error, requested, task.TaskTargetPath);
        return new(error == null ? children.Select(LoaderStage) : [], TaskStageKind.Loader, error, requested, task.TaskTargetPath);
    }

    private static TaskStage LoaderStage(ModLoader.LoaderBase task) => new(task.Name, task.State switch {
        ModBase.LoadState.Finished => TaskStageState.Succeeded,
        ModBase.LoadState.Loading => TaskStageState.Running,
        ModBase.LoadState.Waiting => TaskStageState.Waiting,
        ModBase.LoadState.Canceled => TaskStageState.Canceled,
        _ => TaskStageState.Failed
    }, task.State == ModBase.LoadState.Loading ? task.Progress : null);

    private static TaskStage PackStage(PackUpdateStageSnapshot stage) => new(stage.Name, stage.State switch {
        PackUpdateStageState.Running => TaskStageState.Running,
        PackUpdateStageState.AwaitingConfirmation => TaskStageState.AwaitingConfirmation,
        PackUpdateStageState.Finished => TaskStageState.Succeeded,
        PackUpdateStageState.Skipped => TaskStageState.Skipped,
        PackUpdateStageState.Failed => TaskStageState.Failed,
        PackUpdateStageState.Canceled => TaskStageState.Canceled,
        _ => TaskStageState.Waiting
    }, stage.Progress, stage.Detail, stage.Stage.ToString());

    private static TaskStage ImportStage(MmcImportStageSnapshot stage) {
        string detail = stage.Detail;
        if (stage.CompletedFiles is { } completedFiles)
            detail += " " + completedFiles + (stage.TotalFiles is { } total ? "/" + total : "");
        else if (stage.TotalFiles is { } totalFiles)
            detail += "（共 " + totalFiles + " 个文件）";
        if (stage.TotalBytes > 0)
            detail += " · " + StringUtils.FormatByteSize(stage.CompletedBytes) + " / " + StringUtils.FormatByteSize(stage.TotalBytes);
        else if (stage.CompletedBytes > 0)
            detail += " · 累计 " + StringUtils.FormatByteSize(stage.CompletedBytes);

        return new(stage.Name, stage.State switch {
            MmcImportStageState.Running => TaskStageState.Running,
            MmcImportStageState.Finished => TaskStageState.Succeeded,
            MmcImportStageState.Skipped => TaskStageState.Skipped,
            MmcImportStageState.Cancelling => TaskStageState.Cancelling,
            MmcImportStageState.Canceled => TaskStageState.Canceled,
            MmcImportStageState.Failed => TaskStageState.Failed,
            MmcImportStageState.NotRun => TaskStageState.NotRun,
            _ => TaskStageState.Waiting
        }, stage.Progress, detail, stage.Stage.ToString());
    }
}
