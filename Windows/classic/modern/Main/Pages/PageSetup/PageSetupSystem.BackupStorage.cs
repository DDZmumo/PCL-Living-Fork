// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using MeloongCore;
using MeloongCore.Wpf;

namespace PCL;

public partial class PageSetupSystem {
    private bool BindingBackupRetention;
    private void RefreshBackupRetention() {
        BindingBackupRetention = true;
        try {
            ComboWorldBackupRetention.SelectedIndex = Settings.Get<bool>("LaunchWorldBackupKeepAll") ? 0 : 1;
            ComboHistoryRetention.SelectedIndex = Settings.Get<bool>("LaunchEnvironmentHistoryAutoCleanup") ? 1 : 0;
            PanWorldBackupRetentionCount.Visibility = ComboWorldBackupRetention.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            PanHistoryRetentionCount.Visibility = ComboHistoryRetention.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        } finally { BindingBackupRetention = false; }
    }
    private void WorldBackupRetentionChanged(object sender, SelectionChangedEventArgs args) {
        if (ComboWorldBackupRetention is null || PanWorldBackupRetentionCount is null || ComboWorldBackupRetention.SelectedIndex < 0) return;
        bool keepAll = ComboWorldBackupRetention.SelectedIndex == 0;
        PanWorldBackupRetentionCount.Visibility = keepAll ? Visibility.Collapsed : Visibility.Visible;
        if (!BindingBackupRetention) Settings.Set("LaunchWorldBackupKeepAll", keepAll);
    }
    private void HistoryRetentionChanged(object sender, SelectionChangedEventArgs args) {
        if (ComboHistoryRetention is null || PanHistoryRetentionCount is null || ComboHistoryRetention.SelectedIndex < 0) return;
        bool limited = ComboHistoryRetention.SelectedIndex == 1;
        PanHistoryRetentionCount.Visibility = limited ? Visibility.Visible : Visibility.Collapsed;
        if (!BindingBackupRetention) Settings.Set("LaunchEnvironmentHistoryAutoCleanup", limited);
    }
    internal Func<string> SelectBackupFolder = () => {
        string initial = null;
        try { initial = BackupStorage.Location.CheckedRoot(); }
        catch (BackupStorageLinkException) { } // The old path is unsafe even as a picker default.
        return Dialogs.SelectFolder(LauncherText.Get("选择备份与还原点存储位置（空文件夹）"), false, initial).FirstOrDefault();
    };
    internal Func<string, string, bool> ConfirmBackupRecovery = (reason, target) => ModMain.MyMsgBox(
        reason + "\r\n\r\n" + LauncherText.Format("仅将今后的备份与还原点保存到：{0}", target) + "\r\n\r\n" +
        LauncherText.Get("旧备份将保留在原处，不会迁移或显示在新目录中。若有未完成的存档恢复操作，请取消并先处理原目录。"),
        LauncherText.Get("启用新备份目录"), LauncherText.Get("取消"), LauncherText.Get("启用新目录"), IsWarn: true, HighLight: false) == 2;
    internal Func<string, string, bool> ConfirmBackupMove = (oldRoot, newRoot) => ModMain.MyMsgBox(
        "将世界备份和环境还原点从：\r\n" + oldRoot + "\r\n\r\n迁移到：\r\n" + newRoot +
        "\r\n\r\n数据复制并校验成功后才切换位置，随后清理旧目录。请选择空文件夹，并等待当前游戏和文件任务结束。",
        "更改备份存储位置", "取消", "迁移", IsWarn: true, HighLight: false) == 2;
    internal Action<string> ReportBackupStorageError = message => ModMain.MyMsgBox(message, LauncherText.Get("备份迁移未完成"), IsWarn: true);

    private void RefreshBackupStorage() {
        string status = "";
        try { TextBackupStoragePath.Text = BackupStorage.Location.CheckedRoot(); }
        catch (BackupStorageLinkException error) {
            TextBackupStoragePath.Text = error.BlockedPath;
            status = error.Message + "\n" + LauncherText.Get("可选择新的空文件夹，旧备份会保留在原处。");
        }
        catch (Exception error) { TextBackupStoragePath.Text = LauncherText.Get("无法读取存储位置"); status = error.Message; }
        bool changing = BackupStorage.IsChanging;
        BtnBackupStorageChoose.IsEnabled = !changing;
        BtnBackupStorageOpen.IsEnabled = !changing && status.Length == 0;
        LabBackupStorageStatus.Text = changing ? LauncherText.Get("正在迁移，请在任务列表中查看进度。") : status;
        LabBackupStorageStatus.Visibility = changing || status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void BtnBackupStorageChoose_Click(object sender, MouseButtonEventArgs e) {
        try {
            if (BackupStorage.IsChanging) { ModMain.Hint(LauncherText.Get("备份数据正在迁移，请稍候。")); return; }
            string selected = SelectBackupFolder();
            if (string.IsNullOrWhiteSpace(selected)) return;
            var source = BackupStorage.ForSettings();
            string target = Path.GetFullPath(selected);
            string current = null;
            BackupStorageLinkException obstruction = null;
            try { current = source.CheckedRoot(); }
            catch (BackupStorageLinkException error) { obstruction = error; }
            if (obstruction is not null) {
                target = source.ValidateRecovery(target, obstruction);
                if (!ConfirmBackupRecovery(obstruction.Message, target)) return;
            } else {
                target = source.ValidateDestination(target);
                if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase) || !ConfirmBackupMove(current, target)) return;
            }
            if (!BackupStorage.StartChange(target, (result, failure, canceled) => {
                RefreshBackupStorage();
                if (failure is not null) { Logger.Warn(failure, "迁移备份存储位置失败"); ReportBackupStorageError(failure.Message); }
                else if (result is not null && obstruction is not null)
                    ModMain.Hint(LauncherText.Get("新备份目录已启用，旧备份保留在原处。"), ModMain.HintType.Green);
                else if (result is not null) {
                    ModMain.Hint(result.CleanupComplete ? LauncherText.Get("备份与还原点已迁移，新位置已生效。") : "新位置已生效，旧目录部分文件未清理，请保留并检查：" + result.PreviousRoot,
                        result.CleanupComplete ? ModMain.HintType.Green : ModMain.HintType.Red);
                } else if (canceled) ModMain.Hint(LauncherText.Get("迁移已取消，原备份位置保持有效。"));
            }, source, obstruction)) ModMain.Hint(LauncherText.Get("备份数据正在迁移，请稍候。"));
            RefreshBackupStorage();
        } catch (Exception error) { Logger.Warn(error, "更改备份存储位置失败"); ReportBackupStorageError(error.Message); RefreshBackupStorage(); }
    }
    private void BtnBackupStorageOpen_Click(object sender, MouseButtonEventArgs e) {
        try {
            string root = BackupStorage.Location.CheckedRoot();
            if (!Directory.Exists(root)) { ModMain.Hint(LauncherText.Get("当前备份目录尚未创建。")); return; }
            ModBase.OpenExplorer(root);
        } catch (Exception error) { ModMain.MyMsgBox(error.Message, LauncherText.Get("无法打开备份目录"), IsWarn: true); }
    }
}
