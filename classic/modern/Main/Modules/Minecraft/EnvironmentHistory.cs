// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using global::System.IO;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using global::System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using MeloongCore;
using MeloongCore.Extensions;
using MeloongCore.Wpf;
using MeloongCore.Wpf.Extensions;
using Microsoft.VisualBasic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using ThrottleDebounce;

namespace PCL
{

    // 内容寻址存储使多次还原点共用未变化的文件；还原点仅保存在本机，不随整合包导出。
    internal sealed class EnvironmentHistory
    {
        private static readonly global::System.Object Gate = new object();
        internal static readonly global::PCLCS.EnvironmentHistoryEngine<global::PCL.ModMinecraft.McInstance> Service = new global::PCLCS.EnvironmentHistoryEngine<global::PCL.ModMinecraft.McInstance>(global::PCL.EnvironmentHistory.Gate, global::PCL.EnvironmentHistory.CreateHost());
        internal static readonly global::System.String[] GameEnvironmentFolders = global::PCLCS.EnvironmentHistoryRules.GameEnvironmentFolders;
        internal static string TestRoot
        {
            get
            {
                return global::PCL.EnvironmentHistory.Service.TestRoot;
            }
            set
            {
                global::PCL.EnvironmentHistory.Service.TestRoot = value;
            }
        }
        private static int Restoring
        {
            get
            {
                return global::PCL.EnvironmentHistory.Service.RestoringCount;
            }
        }
        private static global::PCLCS.EnvironmentHistoryHost<global::PCL.ModMinecraft.McInstance> CreateHost()
        {
            return new global::PCLCS.EnvironmentHistoryHost<global::PCL.ModMinecraft.McInstance>()
            {
                DataRoot = new Func<global::System.String>(() => global::PCL.BackupStorage.Root),
                Hash = global::PCL.LocalGameData.Hash,
                AtomicWrite = new Action<global::System.String, global::System.Byte[]>((FileName, Bytes) => global::PCL.LocalGameData.AtomicWrite(FileName, Bytes, (global::System.String)null, false)),
                Target = global::PCL.ModpackUpdate.Target,
                RelativePath = global::PCL.ModpackUpdate.RelativePath,
                AddSlashSuffix = new Func<global::System.String, global::System.String>(Value => global::MeloongCore.PathUtils.AddSlashSuffix(Value)),
                RemoveExtendedPrefix = global::MeloongCore.PathUtils.RemoveExtendedPrefix,
                SafeName = global::PCL.InstanceResourceStore.SafeName,
                Digest = new Func<global::System.String, global::System.String>(FileName => global::PCL.ModpackUpdate.Digest(FileName)),
                EnsureNoLinks = global::PCL.InstanceCloner.EnsureNoLinks,
                EnsureWithin = new Action<global::System.String, global::System.String>((Root, FileName) => global::PCL.InstanceResourceStore.EnsureWithin(Root, FileName)),
                IsParentOf = new Func<global::System.String, global::System.String, global::System.Boolean>((Parent, Child) => global::MeloongCore.PathUtils.IsParentOf(Parent, Child)),
                SamePath = new Func<global::System.String, global::System.String, global::System.Boolean>((Left, Right) => global::MeloongCore.PathUtils.IsSame(Left, Right)),
                ApplyTransaction = new Action<global::System.String, global::System.String, global::System.Collections.Generic.List<global::System.Tuple<global::System.String, global::System.String, global::System.String>>, global::System.Threading.CancellationToken, global::System.Action<global::System.Int32>>((GameRoot, VersionFolder, Operations, Token, BeforeApply) => global::PCL.ModpackUpdate.ApplyTransaction(GameRoot, VersionFolder, Operations, Token, BeforeApply)),
                ApplyTransactionWithProgress = (GameRoot, VersionFolder, Operations, Token, Progress, BeforeApply) => global::PCL.ModpackUpdate.Engine.ApplyTransactionWithProgress(
                    GameRoot, VersionFolder, Operations, Token, Progress, BeforeApply,
                    validatePolicy: () => PCLCS.PackGuard.ThrowIfLocked(PCLCS.PackFeature.Restore)),
                VersionPath = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.PathVersion),
                GameFolder = instance => BackupApplicationService.GameFolder(instance),
                VanillaName = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.Version.VanillaName),
                LibraryPaths = new Func<global::PCL.ModMinecraft.McInstance, global::System.Collections.Generic.IEnumerable<global::System.String>>(Instance => ModMinecraft.McLibListGetForBackup(Instance, BackupApplicationService.MinecraftRoot(Instance.PathVersion)).Select(Library => Library.LocalPath)),
                ModLoaderVersions = new Func<global::PCL.ModMinecraft.McInstance, global::System.Collections.Generic.IEnumerable<global::System.String>>(Instance => Instance.Version.ModLoaderVersions.Select(Pair => ((Pair.Key.ToString() + " ") + Pair.Value))),
                JsonObject = new Func<global::PCL.ModMinecraft.McInstance, global::Newtonsoft.Json.Linq.JObject>(Instance => Instance.JsonObject),
                AutoCleanup = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean>(Instance => BackupPreferences.HistoryAutoCleanup(Instance)),
                Retention = new Func<global::PCL.ModMinecraft.McInstance, global::System.Int32>(Instance => BackupPreferences.HistoryRetention(Instance)),
                Info = new Action<global::System.String>(Message => global::MeloongCore.Logger.Info(Message)),
                Warn = new Action<global::System.Exception, global::System.String>((ErrorValue, Message) => global::MeloongCore.Logger.Warn(ErrorValue, Message)),
                OpenFolder = new Action<global::System.String>(Folder => global::PCL.ModBase.OpenExplorer(Folder)),
                Hint = new Action<global::System.String>(Message => global::PCL.ModMain.Hint(Message))
            };
        }
        internal static global::System.Int32 CoverageVersion(global::Newtonsoft.Json.Linq.JObject Point)
        {
            return global::PCL.EnvironmentHistory.Service.CoverageVersion(Point);
        }
        internal static global::System.Collections.Generic.IEnumerable<global::System.String> FoldersForCoverage(global::System.Int32 Version)
        {
            return global::PCL.EnvironmentHistory.Service.FoldersForCoverage(Version);
        }
        private static global::System.String Store(global::System.String VersionFolder)
        {
            return global::PCL.EnvironmentHistory.Service.Store(VersionFolder);
        }
        internal static global::System.Boolean IsGameFile(global::System.String Relative)
        {
            return global::PCL.EnvironmentHistory.Service.IsGameFile(Relative);
        }
        internal static global::System.Boolean IsGameFileCovered(global::System.String Relative, global::System.Int32 Version)
        {
            return global::PCL.EnvironmentHistory.Service.IsGameFileCovered(Relative, Version);
        }
        internal static global::System.Collections.Generic.Dictionary<global::System.String, global::System.String> Files(global::System.String VersionFolder, global::System.String GameRoot)
        {
            return global::PCL.EnvironmentHistory.Service.Files(VersionFolder, GameRoot);
        }
        private static global::System.Collections.Generic.Dictionary<global::System.String, global::System.String> FilesWithCoverage(global::System.String VersionFolder, global::System.String GameRoot, global::System.Int32 Version)
        {
            return global::PCL.EnvironmentHistory.Service.FilesWithCoverage(VersionFolder, GameRoot, Version);
        }
        internal static global::System.String Capture(global::System.String VersionFolder, global::System.String GameRoot, global::System.String Label, global::System.Threading.CancellationToken Token, global::System.Collections.Generic.Dictionary<global::System.String, global::System.String> Dependencies = null, global::System.String Description = "")
        {
            return global::PCL.EnvironmentHistory.Service.Capture(VersionFolder, GameRoot, Label, Token, Dependencies, Description);
        }
        internal static global::System.String CaptureInstance(global::PCL.ModMinecraft.McInstance Instance, global::System.String Label, global::System.Threading.CancellationToken Token)
        {
            return global::PCL.EnvironmentHistory.Service.CaptureInstance(Instance, Label, Token);
        }
        internal static string CaptureAutomatic(ModMinecraft.McInstance instance, string label, CancellationToken token) {
            token.ThrowIfCancellationRequested();
            MmcInstanceCapabilities.RequireLegacy(instance.PathVersion, "创建旧格式自动环境还原点");
            if (!BackupPreferences.HistoryAutoEnabled(instance)) return null;
            return Service.CaptureInstance(instance, label, token);
        }
        internal static string CaptureWithProgress(string VersionFolder, string GameRoot, string Label, CancellationToken Token, Action<double> Progress, Dictionary<string, string> Dependencies = null, string Description = "")
        {
            return Service.CaptureWithProgress(VersionFolder, GameRoot, Label, Token, Progress, Dependencies, Description);
        }
        internal static string CaptureInstanceWithProgress(ModMinecraft.McInstance Instance, string Label, CancellationToken Token, Action<double> Progress)
        {
            return Service.CaptureInstanceWithProgress(Instance, Label, Token, Progress);
        }
        internal static string RestoreWithProgress(string VersionFolder, string GameRoot, string McRoot, string Id, CancellationToken Token, Action<double> Progress, Action<int> BeforeApply = null, Func<string> CaptureBefore = null)
        {
            return Service.RestoreWithProgress(VersionFolder, GameRoot, McRoot, Id, Token, Progress, BeforeApply, CaptureBefore);
        }
        internal static global::System.Collections.Generic.List<global::Newtonsoft.Json.Linq.JObject> Points(global::System.String VersionFolder)
        {
            return global::PCL.EnvironmentHistory.Service.Points(VersionFolder);
        }
        internal static global::System.Boolean IsManualPoint(global::Newtonsoft.Json.Linq.JObject Point)
        {
            return global::PCL.EnvironmentHistory.Service.IsManualPoint(Point);
        }
        internal static void ApplyRetention(global::PCL.ModMinecraft.McInstance Instance, global::System.String NewestId, global::System.Threading.CancellationToken Token)
        {
            global::PCL.EnvironmentHistory.Service.ApplyRetention(Instance, NewestId, Token);
        }
        internal static global::System.Int32 PruneAutomatic(global::System.String VersionFolder, global::System.Int32 Count, global::System.String NewestId, global::System.Threading.CancellationToken Token)
        {
            return global::PCL.EnvironmentHistory.Service.PruneAutomatic(VersionFolder, Count, NewestId, Token);
        }
        internal static void MarkHealthy(global::System.String VersionFolder, global::System.String Id, global::System.Boolean Healthy)
        {
            global::PCL.EnvironmentHistory.Service.MarkHealthy(VersionFolder, Id, Healthy);
        }
        internal static global::System.String Restore(global::System.String VersionFolder, global::System.String GameRoot, global::System.String McRoot, global::System.String Id, global::System.Threading.CancellationToken Token, global::System.Action<global::System.Int32> BeforeApply = null, global::System.Func<global::System.String> CaptureBefore = null)
        {
            return global::PCL.EnvironmentHistory.Service.Restore(VersionFolder, GameRoot, McRoot, Id, Token, BeforeApply, CaptureBefore);
        }
        internal static void OpenFolder(global::System.String VersionFolder)
        {
            global::PCL.EnvironmentHistory.Service.OpenFolder(VersionFolder);
        }
        internal static global::System.String DeletePoints(global::System.String VersionFolder, global::System.Collections.Generic.IEnumerable<global::System.String> Ids)
        {
            return global::PCL.EnvironmentHistory.Service.DeletePoints(VersionFolder, Ids);
        }
    }

    internal sealed class EnvironmentHistoryUi
    {
        internal static event ChangedEventHandler Changed;

        internal delegate void ChangedEventHandler();
        internal static readonly global::PCLCS.EnvironmentHistoryWorkflow<global::PCL.ModMinecraft.McInstance> Service = new global::PCLCS.EnvironmentHistoryWorkflow<global::PCL.ModMinecraft.McInstance>(global::PCL.EnvironmentHistory.Service, global::PCL.EnvironmentHistoryUi.CreateHost());
        private static int Busy
        {
            get
            {
                return global::PCL.EnvironmentHistoryUi.Service.BusyCount;
            }
        }
        internal static bool IsBusy
        {
            get
            {
                return global::PCL.EnvironmentHistoryUi.Service.IsBusy;
            }
        }
        private static global::PCLCS.EnvironmentHistoryWorkflowHost<global::PCL.ModMinecraft.McInstance> CreateHost()
        {
            return new global::PCLCS.EnvironmentHistoryWorkflowHost<global::PCL.ModMinecraft.McInstance>()
            {
                Session = () => LauncherApplicationServices.Session,
                IsBusy = BackupStorage.Busy,
                VersionPath = instance => instance.PathVersion,
                GameFolder = instance => BackupApplicationService.GameFolder(instance),
                Name = instance => instance.Name,
                HasPending = version => ModpackUpdate.Pending(version).Any(),
                RecoverInstance = ModpackUpdateFlow.RecoverInstance,
                Confirm = Confirm,
                SelectPoint = SelectPoint,
                HintError = message => ModMain.Hint(message, ModMain.HintType.Red),
                NotifyChanged = () => ModBase.RunInUi(PublishChanged),
                EnvironmentRestored = instance => ModBase.RunInUiWait(() => RefreshRestored(instance)),
                StartWork = global::PCL.EnvironmentHistoryUi.StartWork
            };
        }
        private static bool Confirm(EnvironmentHistoryApproval request) {
            if (request.Action == EnvironmentHistoryAction.Delete)
                return ModMain.MyMsgBox($"永久删除选中的 {request.Count} 个还原点？\r\n还原点记录及不再使用的数据将直接删除，无法还原。不会删除游戏文件或其他还原点。",
                    "删除还原点", "删除", "取消", IsWarn: true) == 1;
            if (request.Action == EnvironmentHistoryAction.RecoverInterrupted)
                return ModMain.MyMsgBox("上次环境修改被中断，需要先恢复到修改前。", "恢复未完成的操作", "恢复", "取消", IsWarn: true) == 1;
            return ModMain.MyMsgBox("将整体恢复该时间点的 Minecraft、加载器、模组和配置，并移除之后新增的环境文件。\r\n" +
                "存档、截图和地图标记保持当前内容；恢复旧游戏版本后，请确认它仍支持你的存档。\r\n\r\n" +
                (request.Shared ? "此版本未使用独立目录，恢复模组和配置也会影响共用目录的其他版本。\r\n\r\n" : "") +
                "恢复前会自动保存当前环境。\r\n" + request.Description, "恢复游戏环境", "恢复", "取消", IsWarn: true) == 1;
        }
        private static string SelectPoint(IReadOnlyList<EnvironmentHistoryChoice> choices) {
            static string Label(EnvironmentHistoryChoice item) => item.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
                " · " + item.Label + (item.Healthy ? " · 正常运行" : "");
            int? choice = null;
            ModBase.RunInUiWait(() => choice = ModMain.MyMsgBoxSelect(choices.Select(item => (IMyRadio)new MyRadioBox {
                Text = Label(item), ToolTip = item.Description }), "选择环境还原点", "下一步", "取消"));
            return choice is int index && index >= 0 && index < choices.Count ? choices[index].Id : null;
        }
        private static void RefreshRestored(ModMinecraft.McInstance instance) {
            instance.ResetSettingsCache();
            ModBase.IniClearCache(Path.Combine(instance.PathVersion, "PCL", "Setup.ini"));
            var refreshed = new ModMinecraft.McInstance(instance.PathVersion).Load();
            bool Matches(ModMinecraft.McInstance other) => other != null && PathUtils.IsSame(other.PathVersion, instance.PathVersion);
            if (Matches(PageInstanceLeft.Instance)) PageInstanceLeft.Instance = refreshed;
            if (Matches(ModMinecraft.McInstanceSelected)) ModMinecraft.McInstanceSelected = refreshed;
            ModMain.FrmMain?.PageNameRefresh();
        }
        private static void PublishChanged()
        {
            Changed?.Invoke();
        }
        internal static void Start(global::PCL.ModMinecraft.McInstance Instance, global::System.Boolean Restore, global::System.String PointId = null, global::System.Collections.Generic.IEnumerable<global::System.String> DeleteIds = null)
        {
            if (Restore && ModModpackMode.Locked(PCLCS.PackFeature.Restore)) {
                ModMain.Hint(PCLCS.PackGuard.Reason(PCLCS.PackFeature.Restore), ModMain.HintType.Red);
                return;
            }
            global::PCL.EnvironmentHistoryUi.Service.Start(Instance, Restore, PointId, DeleteIds);
        }
        private static global::System.Boolean StartWork(global::PCL.ModMinecraft.McInstance Instance, global::PCLCS.EnvironmentHistoryWork Work)
        {
            var StepLoader = new global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>(Work.StepName, Task => {
                var Token = Task.CreateCancellationToken();
                Work.Progress = global::PCLCS.FileTaskProgress.ForTask(() => Task.Progress, Value => Task.Progress = Value);
                Work.Execute(Token, Output => Task.Output = Output);
            });
            var Loader = new global::PCL.ModLoader.LoaderCombo<global::System.String>(Work.Title, new[] { StepLoader }) { OnStateChanged = global::PCL.ModDownloadLib.LoaderStateChangedHintOnly };
            var Worker = new global::MeloongCore.RedoableWorker(global::PCL.LoaderFileOperation.CreateWorkload(Loader, Instance.PathVersion));
            if (!Work.TryStart(Worker)) return false;
            global::PCL.ModLoader.LoaderTaskbarAdd(Loader);
            global::PCL.ModMain.FrmMain?.BtnExtraDownload?.ShowRefresh();
            return true;
        }
    }
}
