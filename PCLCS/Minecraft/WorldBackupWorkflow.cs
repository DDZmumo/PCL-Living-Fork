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
using PCLCS.Applications;
using Newtonsoft.Json.Linq;

namespace PCLCS;

/// <summary>LF backup commands and confirmations; the host supplies its existing loader and worker lifetime.</summary>
public sealed class WorldBackupWorkflow<TInstance> where TInstance : class {
    private readonly WorldBackupEngine<TInstance> _engine;
    private readonly WorldBackupWorkflowHost<TInstance> _host;
    public int BusyCount;
    public bool IsBusy => Volatile.Read(ref BusyCount) != 0;

    public WorldBackupWorkflow(WorldBackupEngine<TInstance> engine, WorldBackupWorkflowHost<TInstance> host) {
        _engine = engine;
        _host = host;
    }

    public void Start(TInstance? instance, string? restoreId = null, IEnumerable<string>? deleteIds = null,
        string? worldIdentifier = null) {
        if (instance is null || _engine.IsBusyAt(_host.GameFolder(instance)) ||
            _engine.HasActiveGame(_host.GameFolder(instance)) || _host.LauncherBusy(_host.GameFolder(instance))) {
            _host.Hint("请先关闭游戏并等待版本任务完成。", true);
            return;
        }
        if (PackGuard.Locked(PackFeature.Maps)) { _host.Hint(PackGuard.Reason(PackFeature.Maps), true); return; }
        bool removing = deleteIds is not null;
        string[]? ids = deleteIds?.ToArray();
        bool restoring = restoreId is not null;
        WorldBackupWork work = null!;
        string version = _host.VersionPath(instance), game = _host.GameFolder(instance);
        var target = new BackupTarget(version, game, worlds: true);
        var storage = new BackupDirectory(_engine.Store(game));
        bool pending = !removing && _engine.HasPendingRecovery(game);
        void Revalidate(CancellationToken token) {
            token.ThrowIfCancellationRequested();
            target.Validate(_host.VersionPath(instance), _host.GameFolder(instance));
            storage.Validate(_engine.Store(game));
            if (_host.LauncherBusy(game)) throw new IOException("该游戏目录正在使用。");
        }
        work = new() {
            StepName = removing ? "删除存档备份" : restoring ? "恢复世界" : "备份世界",
            Execute = (token, setOutput) => {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
                using var writer = PackGuard.TrackWriter(PackFeature.Maps, linked.Cancel);
                token = linked.Token;
                Revalidate(token);
                if (!removing && !restoring && pending != _engine.HasPendingRecovery(game))
                    throw new IOException("存档恢复事务已变化，请重试。");
                Action<double>? progress = work.Progress;
                if (removing) {
                    if (_host.Confirm($"永久删除选中的 {ids!.Length} 份存档备份？\r\n备份文件将直接删除，无法还原。不会删除当前存档。",
                        "删除存档备份", "删除") != 1) throw new OperationCanceledException();
                    Revalidate(token);
                    PackGuard.ThrowIfLocked(PackFeature.Maps);
                    setOutput(_engine.DeletePointsWithCancellation(game, ids!, token));
                    return;
                }
                if (restoring) {
                    var point = _engine.Points(game)
                        .FirstOrDefault(item => item["id"]!.ToString() == restoreId);
                    if (point is null) throw new IOException("该备份已不存在，请刷新列表。");
                    string text = $"将 {point["label"]} 恢复到 {point["created"]!.ToObject<DateTime>().ToLocalTime():yyyy-MM-dd HH:mm:ss}。\r\n{point["description"]}\r\n\r\n恢复前会自动备份当前世界。";
                    if (!_host.SamePath(version, game))
                        text += "\r\n此版本使用共用目录，恢复结果也会影响使用该存档目录的其他版本。";
                    if (_host.Confirm(text, "恢复存档备份", "恢复") != 1) throw new OperationCanceledException();
                    Revalidate(token);
                    PackGuard.ThrowIfLocked(PackFeature.Maps);
                    if (!JToken.DeepEquals(point, _engine.Metadata(game, restoreId!))) throw new IOException("存档备份已更改，请重新确认。");
                    setOutput(_engine.RestoreWithProgress(game, restoreId!, _host.Retention(instance), token, progress,
                        validateRequest: () => { Revalidate(token); PackGuard.ThrowIfLocked(PackFeature.Maps); }));
                    return;
                }
                List<string> saved;
                if (worldIdentifier is null) {
                    saved = _engine.CaptureFolderWithProgress(game, "手动备份", _host.Retention(instance), token, progress,
                        validateRequest: () => Revalidate(token));
                } else {
                    saved = new List<string> {
                        _engine.CaptureWorldWithProgress(game, worldIdentifier, "手动备份", _host.Retention(instance), token, progress, validateRequest: () => Revalidate(token))
                    };
                }
                setOutput(saved.Count.ToString());
                if (saved.Count == 0) _host.Hint("此游戏目录没有可备份的存档。", false);
            },
            Title = (removing ? "删除备份：" : restoring ? "恢复世界：" : "备份世界：") + _host.InstanceName(instance),
        };
        var operation = restoring || pending ? InstanceOperation.Restore : InstanceOperation.Snapshot;
        if (!_host.Session().Backups.Start(work, operation, [version, game],
            () => Interlocked.Increment(ref BusyCount), () => Interlocked.Decrement(ref BusyCount),
            _engine.NotifyChanged, () => _host.StartWork(instance, work)))
            _host.Hint("请先关闭游戏并等待版本任务完成。", true);
    }
}
