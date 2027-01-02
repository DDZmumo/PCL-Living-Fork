// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;

namespace PCLCS;

/// <summary>原 LF 环境还原点命令、确认、恢复前留档和真实工作任务生命周期。</summary>
public sealed class EnvironmentHistoryWorkflow<TInstance> where TInstance : class {
    private readonly EnvironmentHistoryEngine<TInstance> engine;
    private readonly EnvironmentHistoryWorkflowHost<TInstance> host;
    public int BusyCount;
    public bool IsBusy => Volatile.Read(ref BusyCount) != 0;
    public EnvironmentHistoryWorkflow(EnvironmentHistoryEngine<TInstance> engine, EnvironmentHistoryWorkflowHost<TInstance> host) {
        this.engine = engine; this.host = host;
    }

    public void Start(TInstance? instance, bool restore, string? pointId = null, IEnumerable<string>? deleteIds = null) {
        const string busy = "请先关闭游戏并等待版本任务完成。";
        if (instance is null) { host.HintError(busy); return; }
        string version = host.VersionPath(instance);
        var capability = MmcInstanceCapabilities.LegacyOperation(version, "旧格式环境还原点修改");
        if (!capability.Allowed) { host.HintError(capability.RefusalReason!); return; }
        string game = host.GameFolder(instance);
        if (host.IsBusy(game)) { host.HintError(busy); return; }
        if (restore && PackGuard.Locked(PackFeature.Restore)) { host.HintError(PackGuard.Reason(PackFeature.Restore)); return; }
        string[]? ids = deleteIds?.Distinct(StringComparer.Ordinal).ToArray();
        bool removing = ids is not null, pending = !removing && host.HasPending(version);
        var target = new BackupTarget(version, game);
        var storage = new BackupDirectory(engine.Store(version));
        void Revalidate(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            target.Validate(host.VersionPath(instance), host.GameFolder(instance));
            storage.Validate(engine.Store(version));
            MmcInstanceCapabilities.RequireLegacy(version, "旧格式环境还原点修改");
            if (host.IsBusy(game)) throw new IOException(busy);
        }
        var work = new EnvironmentHistoryWork {
            StepName = removing ? "删除还原点" : restore ? "恢复游戏环境" : "创建环境还原点",
            Title = (removing ? "删除还原点：" : restore ? "环境恢复：" : "保存环境：") + host.Name(instance)
        };
        work.Execute = (token, setOutput) => {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var writer = restore ? PackGuard.TrackWriter(PackFeature.Restore, linked.Cancel) : null;
            token = linked.Token;
            Revalidate(token);
            if (ids != null) {
                if (!host.Confirm(new(EnvironmentHistoryAction.Delete, ids.Length))) throw new OperationCanceledException();
                Revalidate(token);
                setOutput(engine.DeletePointsWithCancellation(version, ids, token));
                return;
            }
            if (pending != host.HasPending(version)) throw new IOException("未完成的环境事务已变化，请重试。");
            if (pending) {
                if (!host.Confirm(new(EnvironmentHistoryAction.RecoverInterrupted))) throw new OperationCanceledException();
                Revalidate(token);
                if (restore) PackGuard.ThrowIfLocked(PackFeature.Restore);
                instance = host.RecoverInstance(instance);
                Revalidate(token);
            }
            if (host.HasPending(version)) throw new IOException("请先完成未结束的环境修改。");
            if (!restore) {
                setOutput(engine.CaptureInstanceWithProgress(instance, "手动还原点", token, work.Progress, () => Revalidate(token)));
                return;
            }
            var points = engine.Points(version).OrderByDescending(item => (bool)item["healthy"]!)
                .ThenByDescending(item => (DateTime)item["created"]!).ToArray();
            if (points.Length == 0) throw new IOException("尚无环境还原点。可先创建还原点，后续更新前也会自动保存。");
            var id = pointId ?? host.SelectPoint(Array.AsReadOnly(points.Select(item => new EnvironmentHistoryChoice(
                item["id"]!.ToString(), (DateTime)item["created"]!, item["label"]!.ToString(), (bool)item["healthy"]!,
                item["description"]?.ToString())).ToArray())) ?? throw new OperationCanceledException();
            var point = points.FirstOrDefault(item => item["id"]!.ToString() == id)
                ?? throw new IOException("该还原点已不存在，请刷新列表。");
            if (!host.Confirm(new(EnvironmentHistoryAction.Restore, Shared: !BackupDirectory.Same(version, game),
                Description: point["description"]?.ToString()))) throw new OperationCanceledException();
            Revalidate(token);
            PackGuard.ThrowIfLocked(PackFeature.Restore);
            if (host.HasPending(version) || !JToken.DeepEquals(point, engine.Points(version).FirstOrDefault(item => item["id"]!.ToString() == id)))
                throw new IOException("还原点或环境状态已更改，请重新确认。");
            string output = engine.RestoreWithProgress(version, game, BackupDirectory.MinecraftRoot(version), id, token, work.Progress,
                beforeApply: _ => PackGuard.ThrowIfLocked(PackFeature.Restore),
                captureBefore: () => engine.CaptureInstanceWithProgress(instance, "恢复前自动保存", token,
                    FileTaskProgress.Slice(work.Progress, 0.32, 0.62), () => Revalidate(token)),
                validateRequest: () => Revalidate(token));
            setOutput(output);
            engine.ApplyRetention(instance, output, token);
            host.EnvironmentRestored(instance);
        };
        var operation = restore || pending ? InstanceOperation.Restore : InstanceOperation.Snapshot;
        if (!host.Session().Backups.Start(work, operation, [version, game],
            () => Interlocked.Increment(ref BusyCount), () => Interlocked.Decrement(ref BusyCount),
            host.NotifyChanged, () => host.StartWork(instance, work))) host.HintError(busy);
    }
}
