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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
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
using FlowEngine = global::PCLCS.PackUpdateFlowEngine<global::PCL.PackUpdateFile, global::PCL.PackUpdatePackage, global::PCL.PackUpdateChange, global::PCL.PackUpdatePlan, global::PCL.ModNet.NetFile, global::PCL.ResourceVersion, global::PCL.ModMinecraft.McInstance, global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::PCL.ModLoader.LoaderCombo<global::System.String>, global::MeloongCore.RedoableWorker, global::MeloongCore.ProgressProvider>;
using ThrottleDebounce;

namespace PCL
{

    internal sealed class ModpackUpdateFlow
    {
        private static PCLCS.Applications.InstallationSession Installations => LauncherApplicationServices.Session.Installations;
        private static ModLoader.LoaderTask<string, string> CreateStep(string name, Action<ModLoader.LoaderTask<string, string>> work)
        {
            var stages = new PackUpdateStageProgress();
            var task = new ModLoader.LoaderTask<string, string>(name, current => {
                stages.Reset();
                try { work(current); }
                catch (OperationCanceledException) { stages.Stop(PackUpdateStageState.Canceled); throw; }
                catch { stages.Stop(PackUpdateStageState.Failed); throw; }
            });
            Installations.BindUpdateStages(task, stages);
            task.OnStateChangedThread += (_, state, _) => {
                if (state == ModBase.LoadState.Failed) stages.Stop(PackUpdateStageState.Failed);
                else if (state == ModBase.LoadState.Canceled) stages.Stop(PackUpdateStageState.Canceled);
            };
            return task;
        }
        internal static PackUpdateStageSnapshot[] GetStageSnapshot(IEnumerable<ModLoader.LoaderBase> tasks)
        {
            foreach (var task in tasks)
                if (Installations.TryReadUpdateStages(task, out var stages)) {
                    if (task.State == ModBase.LoadState.Canceled) stages.Stop(PackUpdateStageState.Canceled);
                    else if (task.State == ModBase.LoadState.Failed) stages.Stop(PackUpdateStageState.Failed);
                    return stages.Snapshot();
                }
            return null;
        }
        private static readonly global::PCLCS.PackUpdateFlowEngine<global::PCL.PackUpdateFile, global::PCL.PackUpdatePackage, global::PCL.PackUpdateChange, global::PCL.PackUpdatePlan, global::PCL.ModNet.NetFile, global::PCL.ResourceVersion, global::PCL.ModMinecraft.McInstance, global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::PCL.ModLoader.LoaderCombo<global::System.String>, global::MeloongCore.RedoableWorker, global::MeloongCore.ProgressProvider> Engine = new global::PCLCS.PackUpdateFlowEngine<global::PCL.PackUpdateFile, global::PCL.PackUpdatePackage, global::PCL.PackUpdateChange, global::PCL.PackUpdatePlan, global::PCL.ModNet.NetFile, global::PCL.ResourceVersion, global::PCL.ModMinecraft.McInstance, global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::PCL.ModLoader.LoaderCombo<global::System.String>, global::MeloongCore.RedoableWorker, global::MeloongCore.ProgressProvider>(global::PCL.ModpackUpdate.Engine, global::PCL.ModpackUpdateFlow.CreateHost());
        private static global::PCLCS.PackUpdateFlowHost<global::PCL.PackUpdatePackage, global::PCL.PackUpdatePlan, global::PCL.ModNet.NetFile, global::PCL.ResourceVersion, global::PCL.ModMinecraft.McInstance, global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::PCL.ModLoader.LoaderCombo<global::System.String>, global::MeloongCore.RedoableWorker, global::MeloongCore.ProgressProvider> CreateHost()
        {
            return new global::PCLCS.PackUpdateFlowHost<global::PCL.PackUpdatePackage, global::PCL.PackUpdatePlan, global::PCL.ModNet.NetFile, global::PCL.ResourceVersion, global::PCL.ModMinecraft.McInstance, global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::PCL.ModLoader.LoaderCombo<global::System.String>, global::MeloongCore.RedoableWorker, global::MeloongCore.ProgressProvider>()
            {
                Session = () => LauncherApplicationServices.Session,
                CaptureInstance = instance => instance.CaptureSelection(),
                EnvironmentBusy = new Func<global::System.Boolean>(() => global::PCL.EnvironmentHistoryUi.IsBusy),
                HasRunningGame = () => LauncherApplicationServices.Session.Games.Count != 0 || ModWatcher.HasRunningMinecraft,
                HasRunningSessions = global::PCL.QuickPlayWorlds.HasRunningSessions,
                LaunchLoading = () => LauncherApplicationServices.Session.Launching != null || ModLaunch.McLaunchLoader.State == ModBase.LoadState.Loading,
                IsLocked = new Func<global::PCL.ModMinecraft.McInstance, global::System.Boolean>(Instance => global::PCL.ModMinecraft.McInstanceLock.IsLocked(Instance)),
                Hint = new Action<global::System.String>(Message => global::PCL.ModMain.Hint(Message)),
                HintRed = new Action<global::System.String>(Message => global::PCL.ModMain.Hint(Message, global::PCL.ModMain.HintType.Red)),
                SelectFile = InstallationPresenter.SelectArchive,
                CreateStep = CreateStep,
                CreateCombo = InstallationPresenter.UpdateTask,
                CreateWorker = new Func<global::PCL.ModLoader.LoaderCombo<global::System.String>, global::System.String, global::MeloongCore.RedoableWorker>((Loader, Folder) => new global::MeloongCore.RedoableWorker(global::PCL.LoaderFileOperation.CreateWorkload(Loader, Folder))),
                TryStart = (worker, instance, stopped) => LauncherApplicationServices.Session.Instances.TryStart(
                    worker, true, [instance.PathVersion, instance.PathIndie], stopped),
                OnStopped = new Action<global::MeloongCore.RedoableWorker, global::System.Action>((Worker, Work) => Worker.Stopped += () => Work()),
                StartWorker = new Action<global::MeloongCore.RedoableWorker>(Worker => Worker.Start()),
                AddTaskbar = loader => {
                    ModLoader.LoaderTaskbarAdd(loader);
                    ModMain.FrmMain?.BtnExtraDownload.ShowRefresh();
                },
                Name = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.Name),
                VersionFolder = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.PathVersion),
                GameRoot = new Func<global::PCL.ModMinecraft.McInstance, global::System.String>(Instance => Instance.PathIndie),
                Version = new Func<global::PCL.ModMinecraft.McInstance, global::PCLCS.McVersion>(Instance => Instance.Version),
                InputProjectAddress = InstallationPresenter.ProjectAddress,
                Request = new Func<global::System.String, global::Newtonsoft.Json.Linq.JToken>(Url => global::PCL.ModDownload.DlModRequest(Url)),
                ParseVersion = global::PCL.ResourceVersion.FromPlatformJson,
                EnsureWithin = new Action<global::System.String, global::System.String>((Root, FileName) => global::PCL.InstanceResourceStore.EnsureWithin(Root, FileName)),
                Message = InstallationPresenter.Confirm,
                Preview = InstallationPresenter.Preview,
                SelectVersionId = InstallationPresenter.SelectVersionId,
                Project = new Func<global::System.String, global::PCLCS.ResourcePlatforms, global::PCLCS.ResourceProjectModelData>((Id, Platform) => global::PCL.ResourceProject.FromProjectId(Id, Platform)),
                RemoveVersionCache = global::PCL.ResourceVersion.ProjectFilesCache.InvalidateProject,
                Versions = global::PCL.ResourceVersion.FromProjectId,
                ToUpdateFile = new Func<global::PCL.ResourceVersion, global::System.String, global::System.String, global::PCLCS.ModLoaders, global::PCL.ModNet.NetFile>((Version, Destination, Game, Loaders) => Version.ToNetFile(Destination, global::PCL.ResourceVersion.DownloadReason.Update, Game, Loaders)),
                Download = global::PCL.ModpackUpdate.DownloadFilesWithProgress,
                TempFolder = new Func<global::System.String>(() => global::PCL.ModMain.RequestTaskTempFolder()),
                Cancellation = new Func<global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::System.Threading.CancellationToken>(Task => Task.CreateCancellationToken()),
                SetProgress = new Action<global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::System.Double>((Task, Value) => Task.Progress = Value),
                SetStage = (Task, Stage, State, Detail) => {
                    if (!Installations.TryReadUpdateStages(Task, out var stages)) return;
                    if (Task.State == ModBase.LoadState.Canceled) stages.Stop(PackUpdateStageState.Canceled);
                    else stages.Set(Stage, State, Detail);
                },
                SetStageProgress = (task, stage, value) => { if (Installations.TryReadUpdateStages(task, out var stages)) stages.SetProgress(stage, value); },
                Progress = (task, start, finish) => {
                    var provider = task.CreateSyncProgressProvider(start, finish);
                    if (Installations.TryReadUpdateStages(task, out var stages)) {
                        var report = stages.CreateProgressReporter();
                        provider.ProgressChanged += _ => { var raw = provider.GetRaw(); report(raw.actual + raw.skiped); };
                    }
                    return provider;
                },
                SetOutput = new Action<global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String>, global::System.String>((Task, Value) => Task.Output = Value),
                CreateRuntime = global::PCL.ModpackUpdateFlow.CreateRuntime,
                RuntimeWorkload = new Func<global::PCL.ModLoader.LoaderCombo<global::System.String>, global::System.String, global::MeloongCore.ProgressProvider, global::System.Action>((Build, Folder, Progress) => global::PCL.LoaderFileOperation.CreateWorkloadWithProgress(Build, Folder, Progress)),
                CancelCombo = new Action<global::PCL.ModLoader.LoaderCombo<global::System.String>>(Build => Build.Cancel()),
                BeforeMinecraftChange = new Action<global::PCL.ModMinecraft.McInstance, global::System.String, global::System.String, global::System.Threading.CancellationToken>((Instance, OldMinecraft, NewMinecraft, Token) => global::PCL.WorldBackups.BeforeMinecraftChange(Instance, OldMinecraft, NewMinecraft, Token)),
                CaptureHistory = new Action<global::PCL.ModMinecraft.McInstance, global::System.String, global::System.Threading.CancellationToken>((Instance, Caption, Token) => global::PCL.EnvironmentHistory.CaptureAutomatic(Instance, Caption, Token)),
                ResetSettings = new Action<global::PCL.ModMinecraft.McInstance>(Instance => Instance.ResetSettingsCache()),
                LoadInstance = new Func<global::System.String, global::PCL.ModMinecraft.McInstance>(Folder => new global::PCL.ModMinecraft.McInstance(Folder).Load()),
                Explorer = global::PCL.ModBase.OpenExplorer,
                Info = new Action<global::System.String>(Message => global::MeloongCore.Logger.Info(Message))
            };
        }
        internal static bool IsUpdating
        {
            get
            {
                return global::PCL.ModpackUpdateFlow.Engine.IsUpdating;
            }
        }
        internal static void Start(global::PCL.ModMinecraft.McInstance Instance, global::System.Boolean Online)
        {
            global::PCL.ModpackUpdateFlow.Engine.Start(Instance, Online);
        }
        internal static void OpenBackups(global::PCL.ModMinecraft.McInstance Instance)
        {
            global::PCL.ModpackUpdateFlow.Engine.OpenBackups(Instance);
        }
        internal static List<ResourceVersion> GetAvailableVersions(JObject record) => Engine.GetAvailableVersions(record);
        internal static void StartSelected(ModMinecraft.McInstance instance, string version) => Engine.Start(instance, true, version);
        private static global::System.String SelectArchive(global::System.String Title)
        {
            return global::PCL.ModpackUpdateFlow.Engine.SelectArchive(Title);
        }
        private static global::System.String ChooseOnline(global::Newtonsoft.Json.Linq.JObject Baseline, global::System.String Stage, global::System.Threading.CancellationToken Token, ref global::Newtonsoft.Json.Linq.JObject Source, global::MeloongCore.ProgressProvider Progress)
        {
            return global::PCL.ModpackUpdateFlow.Engine.ChooseOnline(Baseline, Stage, Token, ref Source, Progress);
        }
        private static void Execute(global::PCL.ModMinecraft.McInstance Instance, global::System.Boolean Online, global::System.String ArchivePath, global::PCL.ModLoader.LoaderTask<global::System.String, global::System.String> Task)
        {
            global::PCL.ModpackUpdateFlow.Engine.Execute(Instance, Online, ArchivePath, Task);
        }
        internal static global::PCL.ModMinecraft.McInstance RecoverInstance(global::PCL.ModMinecraft.McInstance Instance)
        {
            return global::PCL.ModpackUpdateFlow.Engine.RecoverInstance(Instance);
        }
        private static global::PCL.ModMinecraft.McInstance ReloadInstance(global::PCL.ModMinecraft.McInstance Instance)
        {
            return global::PCL.ModpackUpdateFlow.Engine.ReloadInstance(Instance);
        }
        internal static global::PCL.ResourceVersion SelectOnlineVersion(global::System.Collections.Generic.List<global::PCL.ResourceVersion> Versions, global::System.String Name, global::System.String CurrentVersion)
        {
            var View = new global::PCL.ModpackVersionSelectView((global::System.Collections.Generic.IEnumerable<global::PCL.ResourceVersion>)Versions, Name, CurrentVersion);
            return ((global::PCL.ModMain.MyMsgBoxConfirmContent("请选择要下载并预览的整合包版本。", "选择整合包版本", "下载并预览", () => View, IsWarn: false)) == (1)) ? (View.Selected) : (global::PCL.ResourceVersion)(null);
        }
        private static global::PCL.ModLoader.LoaderCombo<global::System.String> CreateRuntime(global::PCLCS.PackUpdateRuntimeRequest Request)
        {
            return new global::PCL.ModLoader.LoaderCombo<global::System.String>("准备整合包游戏组件", (global::System.Collections.Generic.IEnumerable<global::PCL.ModLoader.LoaderBase>)global::PCL.ModDownloadLib.McInstallLoadersGet(new global::PCL.ModDownloadLib.McInstallRequest()
            {
                NewInstanceName = Request.Name,
                InstanceFolder = Request.BuildFolder,
                Components = new global::PCLCS.McComponents(Request.Minecraft, Request.Loaders),
                IsIntermediateOutput = true,
                MinecraftFolder = Request.MinecraftFolder
            }));
        }
    }
}
