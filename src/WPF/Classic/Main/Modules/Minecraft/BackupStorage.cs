// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using PCLCS;
using PCLCS.Applications;

namespace PCL;

internal static class BackupStorage {
    private static BackupApplicationService Service => LauncherApplicationServices.Session.Backups;
    // Production uses the LF-only HKCU key. TestRoot keeps existing isolated
    // filesystem fixtures from accessing a real user's Registry namespace.
    internal static Func<IBackupStoragePreference> PreferenceFactory = () => LocalGameData.TestRoot is null ? new BackupStorageRegistryStore() : null;
    internal static bool IsChanging => Service.IsChanging;
    internal static BackupStorageLocation Location => Service.Location(LocalGameData.Root, PreferenceFactory);
    internal static string Root => Location.CheckedRoot();
    internal static bool Updating(string game) => IsChanging || LauncherApplicationServices.Session.IsCleaning ||
        PageInstanceMod.UpdatingInstanceModFolders.Any(folder => PathUtils.IsSame(folder, Path.Combine(game, "mods")));
    internal static bool Busy(string game) => Updating(game) || WorldBackups.Service.IsBusyAt(game) || WorldBackups.HasActiveGame(game);
    private static void EnsureIdle(ModLoader.LoaderBase ownTask = null) {
        if (ModWatcher.HasRunningMinecraft || ModLaunch.McLaunchLoader.State == ModBase.LoadState.Loading ||
            WorldBackups.IsBusy || EnvironmentHistoryUi.IsBusy || InstanceDeletionOperation.HasActiveOperations ||
            ModLoader.HasOtherTask(ownTask))
            throw new IOException("请等待游戏和文件任务结束后，再更改备份存储位置。");
    }
    internal static BackupStorageMoveResult MoveTo(string target, CancellationToken token, Action<double> progress = null, ModLoader.LoaderBase ownTask = null) {
        using var lease = Service.TryBeginChange() ?? throw new IOException("请等待游戏和文件任务结束后，再更改备份存储位置。");
        return Change(lease, Location.PrepareChange(target), token, progress, ownTask);
    }
    private static BackupStorageMoveResult Change(InstanceReservation lease, BackupStorageChange plan, CancellationToken token,
        Action<double> progress, ModLoader.LoaderBase ownTask) {
        void VerifyIdle() {
            EnsureIdle(ownTask);
            BackupApplicationService.VerifyIdle(ModMinecraft.McFolderList.Select(folder => folder.Location).Append(LauncherApplicationServices.SelectionOwner.Runtime.FolderCache),
                plan.Target, game => plan.Recovery ? LauncherApplicationServices.Session.HasGameAt(game) : WorldBackups.HasActiveGame(game),
                version => ModpackUpdate.Pending(version).Any(), token);
        }
        var result = Service.Change(lease, plan, WorldBackups.Service.Gate, EnvironmentHistory.Service.Gate, VerifyIdle, token, progress);
        WorldBackups.ClearSummaryCache();
        return result;
    }
    internal static bool StartMove(string target, Action<BackupStorageMoveResult, Exception, bool> stopped) =>
        StartChange(target, stopped, null);

    internal static bool StartChange(string target, Action<BackupStorageMoveResult, Exception, bool> stopped, BackupStorageChange plan) {
        var lease = Service.TryBeginChange();
        if (lease == null) return false;
        bool started = false;
        try {
            EnsureIdle(); BackupStorageMoveResult result = null; Exception failure = null; bool canceled = false;
            ModLoader.LoaderCombo<string> loader = null;
            var step = new ModLoader.LoaderTask<string, string>(plan?.Recovery != true ? "复制并校验备份数据" : LauncherText.Get("启用新备份目录"), task => {
                try {
                    var token = task.CreateCancellationToken();
                    result = Change(lease, plan ?? Location.PrepareChange(target), token,
                        PCLCS.FileTaskProgress.ForTask(() => task.Progress, value => task.Progress = value), loader);
                    task.Output = result.Root;
                } catch (Exception error) when (!error.IsCanceled()) { failure = error; throw; }
            });
            loader = new ModLoader.LoaderCombo<string>("更改备份与还原点存储位置", new[] { step });
            var worker = new RedoableWorker(LoaderFileOperation.CreateWorkload(loader, target));
            worker.Failed += error => failure ??= error;
            worker.Canceled += () => canceled = true;
            worker.Stopped += () => {
                lease.Dispose();
                ModBase.RunInUi(() => stopped(result, canceled ? null : failure, canceled));
            };
            worker.Start(); started = true; ModLoader.LoaderTaskbarAdd(loader);
            ModMain.FrmMain?.BtnExtraDownload?.ShowRefresh();
            return true;
        } catch { if (!started) lease.Dispose(); throw; }
    }
}
