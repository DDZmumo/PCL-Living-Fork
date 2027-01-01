// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using PCLCS.Applications;

namespace PCLCS;

/// <summary>Admit one version, its game and destination together, including the original on migration.</summary>
public sealed class InstanceCloneWorkflow<TInstance, TOptions, TResult, TChange, TPlan>
        where TInstance : class where TOptions : InstanceCloneOptionsData where TResult : InstanceCloneResultData
        where TChange : InstanceCloneMigrationChangeData where TPlan : InstanceCloneMigrationPlanData<TChange> {
    private readonly InstanceCloneEngine<TInstance, TOptions, TResult, TChange, TPlan> engine;
    private readonly InstanceCloneWorkflowHost<TInstance> host;
    public int BusyCount;
    public bool IsBusy => Volatile.Read(ref BusyCount) != 0;
    public Action<TInstance, string, string, CancellationToken>? BeforeMinecraftChangeHandler;
    public InstanceCloneWorkflow(InstanceCloneEngine<TInstance, TOptions, TResult, TChange, TPlan> engine, InstanceCloneWorkflowHost<TInstance> host) { this.engine = engine; this.host = host; }
    public ManagedCloneOperation BeginManagedClone(MmcInstanceInspection source, string name, MmcInstanceCloneOptions options) {
        var operation = host.Session().Backups.BeginManagedClone(source, name, options, () => Interlocked.Decrement(ref BusyCount));
        Interlocked.Increment(ref BusyCount);
        return operation;
    }

    private const string Busy = "请先关闭游戏并等待版本任务完成。";
    public bool CanStart(TInstance? instance) {
        if (instance is not null) {
            var capability = MmcInstanceCapabilities.LegacyOperation(host.VersionPath(instance), "克隆或测试副本迁回");
            if (!capability.Allowed) { host.Hint(capability.RefusalReason!, false); return false; }
        }
        if (instance is null || host.IsBusy(engine.GameRootForInstance(instance))) {
            host.Hint(Busy, false);
            return false;
        }
        return true;
    }

    private void Submit(TInstance instance, InstanceCloneWork work, InstanceOperation operation, params string[] paths) {
        work.ReleaseBusy = work.Refuse;
        if (!host.Session().Backups.Start(work, operation, paths,
            () => Interlocked.Increment(ref BusyCount), () => Interlocked.Decrement(ref BusyCount), host.NotifyChanged,
            () => { host.StartWork(instance, work); return true; })) host.Hint(Busy, false);
    }

    public void Start(TInstance? instance, string newName, TOptions? options) {
        if (!CanStart(instance)) return;
        string version = host.VersionPath(instance!), game = engine.GameRootForInstance(instance);
        string destination;
        try { destination = engine.Destination(version, newName); }
        catch (IOException error) { host.Hint(error.Message, false); return; }
        var target = new BackupTarget(version, game, worlds: options?.CopySaves == true);
        var selected = engine.SnapshotOptions(options);
        var work = new InstanceCloneWork { StepName = "复制为独立测试版本", Title = "克隆版本：" + host.Name(instance!) };
        work.Execute = (token, setOutput) => {
            void Validate() {
                token.ThrowIfCancellationRequested();
                target.Validate(host.VersionPath(instance!), engine.GameRootForInstance(instance));
                if (host.IsBusy(game)) throw new IOException(Busy);
            }
            Validate();
            var result = engine.CloneWithProgress(version, game, Path.GetFileName(destination), selected, token,
                work.Progress, validateRequest: Validate);
            setOutput(result.VersionFolder);
            host.Hint("已创建测试副本：" + result.Name, true);
        };
        Submit(instance!, work, InstanceOperation.Snapshot, version, game, destination);
    }

    public void Migrate(TInstance? cloneInstance) {
        if (!CanStart(cloneInstance)) return;
        string clone = host.VersionPath(cloneInstance!), cloneGame = engine.GameRootForInstance(cloneInstance);
        string original, game;
        TInstance source;
        try {
            original = engine.SourceVersionFolder(clone);
            source = host.CreateInstance(original);
            game = engine.GameRootForInstance(source);
            if (!BackupDirectory.Same(cloneGame, clone) || !BackupDirectory.Same(host.VersionPath(source), original))
                throw new IOException("测试副本必须为独立目录，且原版本不能发生变化。");
            if (host.IsBusy(game)) throw new IOException(Busy);
        } catch (Exception error) {
            host.Hint("无法读取测试副本来源：" + error.Message, false);
            return;
        }
        var copy = new BackupTarget(clone, cloneGame);
        var destination = new BackupTarget(original, game, worlds: true);
        var history = new BackupDirectory(host.HistoryStore(original));
        var backup = BeforeMinecraftChangeHandler;
        var work = new InstanceCloneWork { StepName = "预览并迁移测试环境", Title = "迁移测试版本：" + host.Name(cloneInstance!) };
        work.Execute = (token, setOutput) => {
            void Validate() {
                token.ThrowIfCancellationRequested();
                copy.Validate(host.VersionPath(cloneInstance!), engine.GameRootForInstance(cloneInstance));
                destination.Validate(host.VersionPath(source), engine.GameRootForInstance(source));
                history.Validate(host.HistoryStore(original));
                if (!BackupDirectory.Same(engine.SourceVersionFolder(clone), original))
                    throw new IOException("测试副本来源已更改，请重新选择。");
                if (host.IsBusy(game) || host.IsBusy(cloneGame)) throw new IOException(Busy);
            }
            Validate();
            TPlan plan = engine.PreviewMigration(clone, game, token);
            if (!BackupDirectory.Same(plan.SourceVersionFolder!, original)) throw new IOException("测试副本来源已变化。");
            if (plan.Changes.Count == 0) throw new IOException("测试副本与原环境没有可迁移的变化。");
            string preview = string.Join("\r\n", plan.Changes.Take(30).Select(item => item.Kind + " · " + item.Relative!.Substring(2)));
            if (plan.Changes.Count > 30) preview += "\r\n" + $"另有 {plan.Changes.Count - 30} 项变更。";
            if (host.Confirm("将测试环境迁移到原版本：" + Path.GetFileName(plan.SourceVersionFolder) + "\r\n" + $"Minecraft：{plan.OldMinecraft} → {plan.NewMinecraft}" + "\r\n\r\n" + preview + "\r\n\r\n迁移前会保存原环境还原点；存档和截图保留原内容。", "迁移测试环境", "保存还原点并迁移", "取消", true) != 1) throw new OperationCanceledException();
            Validate();
            Action<string, string>? before = backup == null ? null : (oldVersion, newVersion) => {
                Validate();
                backup(source, oldVersion, newVersion, token);
            };
            setOutput(engine.ApplyMigration(plan, token, () => {
                Validate();
                return host.CaptureInstance(source, "测试副本迁移前", token);
            }, before, validateRequest: Validate));
            host.ResetSettingsCache(source);
            host.Hint("已迁移测试环境；原环境可从还原点恢复。", true);
        };
        Submit(cloneInstance!, work, InstanceOperation.Clone, clone, cloneGame, original, game);
    }
}
