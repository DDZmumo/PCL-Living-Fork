// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MeloongCore;
using MeloongCore.Extensions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Shared;

namespace PCL
{
    // Both shells forward to the same session and retain their own prompt view and taskbar adapters.
    public static partial class ModLauncherUpdate
    {
        private const string ReleasePage = ModBase.LauncherReleasesUrl + "/latest";
        internal const string CnbManifestUrl = LauncherUpdateApplicationService.CnbManifestUrl;
        internal const string CnbPreviewManifestUrl = LauncherUpdateApplicationService.CnbPreviewManifestUrl;
        internal const string GitHubLatestUrl = LauncherUpdateApplicationService.GitHubLatestUrl;
        internal const string GitHubReleaseListUrl = LauncherUpdateApplicationService.GitHubReleaseListUrl;
        private static LauncherUpdateApplicationService Updates => LauncherApplicationServices.Session.Updates;
        private static LauncherUpdateVersion CurrentVersion => new(ModBase.VersionBaseName, ModBase.ReleaseBaselineVersion);
        internal static bool IsCheckingForShellSwitch => Updates.BlocksShellSwitch;
#if PCLLF_CLASSIC
        private static WpfShellHost UpdateHost => ClassicShellFactory.Host;
        private const ShellKind ThisShell = ShellKind.Classic;
#else
        private static WpfShellHost UpdateHost => LauncherShellSession.Host;
        private const ShellKind ThisShell = ShellKind.Modern;
#endif

        internal static void Bind(WpfShellHost host) => host.RegisterUpdates(ThisShell, new() {
            Prompt = (tag, source, startup, selected) => ShowPrompt(tag, (UpdateSource)source, startup, selected),
            NoUpdate = tag => ModMain.MyMsgBox(LauncherText.Format("当前版本：{0}\r\n当前通道最新版本：{1}\r\n\r\n当前没有更新的版本。", ModBase.VersionBaseName, tag),
                LauncherText.Get("PCL Living Fork 更新"), ForceWait: true),
            Failure = ShowUpdateFailure,
            ReleaseNotes = ShowReleaseNotes,
            RefreshIndicator = RefreshDeferredUpdateButton,
            DownloadsActive = () => ModNet.HasDownloadingTask(),
            DeletionActive = () => InstanceDeletionOperation.HasActiveOperations,
            ReserveShutdown = InstanceDeletionOperation.TryReserveShutdown
        });

        internal enum UpdateSource { Cnb = 0, GitHub = 1 }
        internal enum UpdateChannel { Stable = 0, StableAndPrerelease = 1 }

        internal static bool AutomaticCheckEnabled => Settings.Get<bool>("ToolLauncherUpdateAutoCheck");
        internal static UpdateChannel PreferredUpdateChannel() =>
            (UpdateChannel)LauncherUpdateApplicationService.PreferredUpdateChannel(Settings.Get<int>("ToolLauncherUpdateChannel"));
        internal static bool ChangeUpdateChannel(int value, Func<bool> confirm) =>
            Updates.ChangeUpdateChannel((LauncherUpdateChannel)PreferredUpdateChannel(), value, confirm,
                channel => Settings.Set("ToolLauncherUpdateChannel", channel), RefreshDeferredUpdateIndicator);
        internal static UpdateSource PreferredUpdateSource() =>
            (UpdateSource)LauncherUpdateApplicationService.PreferredUpdateSource(Settings.Get<int>("ToolLauncherUpdateSource"));
        internal static void ChangeUpdateSource(int value) =>
            Updates.ChangeUpdateSource((LauncherUpdateSource)PreferredUpdateSource(), value,
                source => Settings.Set("ToolLauncherUpdateSource", source), RefreshDeferredUpdateIndicator);

        private static string UpdateSourceName(UpdateSource Source) => Source == UpdateSource.GitHub ? "GitHub" : "CNB";

        private static string UpdateVersionText(string tag) => tag.Contains("-")
            ? LauncherText.Format("当前版本：{0}\r\n最新预发布版：{1}", ModBase.VersionBaseName, tag)
            : LauncherText.Format("当前版本：{0}\r\n最新正式版：{1}", ModBase.VersionBaseName, tag);

        internal sealed class UpdateTransport : ILauncherUpdateTransport
        {
            internal Func<string, JObject> ReadJson = url => JObject.Parse(ModNet.NetRequestByClient(url, Accept: "application/json", Timeout: 5000, RequireJson: true));
            internal Func<string, JArray> ReadReleaseList = url => JArray.Parse(ModNet.NetRequestByClient(url,
                Accept: url.StartsWith(ModBase.LauncherCnbUrl + "/", StringComparison.Ordinal) ? "application/vnd.cnb.api+json" : "application/json",
                Timeout: 5000, RequireJson: true));
            internal Func<string, string> ReadText = url => ModNet.NetRequestByClient(url, Timeout: 8000);
            internal Action<string, string, FileChecker> Download = DownloadWithTask;

            JObject ILauncherUpdateTransport.ReadJson(string url, CancellationToken token) => ReadJson(url);
            JArray ILauncherUpdateTransport.ReadReleaseList(string url, CancellationToken token) => ReadReleaseList(url);
            string ILauncherUpdateTransport.ReadText(string url, CancellationToken token) => ReadText(url);
            void ILauncherUpdateTransport.Download(LauncherUpdateDownload download, CancellationToken token) =>
                Download(download.Url, download.Target, new FileChecker { Hash = download.Hash, ActualSize = download.Size });
            void ILauncherUpdateTransport.Log(string message) => Logger.Info(message);
        }

        internal static bool NewerRelease(string tag, string current) => NewerReleaseForChannel(tag, current, UpdateChannel.Stable);
        internal static int CompareReleaseVersions(string first, string second) => CurrentVersion.CompareReleaseVersions(first, second);
        internal static bool NewerReleaseForChannel(string tag, string current, UpdateChannel channel) =>
            new LauncherUpdateVersion(current, ModBase.ReleaseBaselineVersion).NewerReleaseForChannel(tag, (LauncherUpdateChannel)channel);
        internal static bool ValidAssetUrl(string value) => LauncherUpdateApplicationService.ValidAssetUrl(value);
        internal static bool ShouldPromptForUpdate(string tag, string current, string ignoredTag) =>
            new LauncherUpdateVersion(current, ModBase.ReleaseBaselineVersion).ShouldPromptForUpdate(tag, ignoredTag, (LauncherUpdateChannel)PreferredUpdateChannel());
        internal static string IgnoreTagAfterChoice(string ignoredTag, string tag, int choice) =>
            LauncherUpdateApplicationService.IgnoreTagAfterChoice(ignoredTag, tag, (LauncherUpdateChoice)choice);
        internal static JObject ReleaseExecutable(JObject info) => LauncherUpdateApplicationService.ReleaseExecutable(info);
        internal static string ManifestHash(string manifest, string name) => LauncherUpdateApplicationService.ManifestHash(manifest, name);
        internal static JObject FindLatestRelease(string current, UpdateTransport transport = null) =>
            FindLatestReleaseForSource(current, PreferredUpdateSource(), transport);
        internal static List<JObject> GetPageReleases(UpdateSource source, UpdateChannel channel, UpdateTransport transport = null) =>
            Updates.GetPageReleases((LauncherUpdateSource)source, (LauncherUpdateChannel)channel, transport ?? new UpdateTransport());
        internal static bool CanInstallPageRelease(JObject release) => LauncherUpdateApplicationService.CanInstallPageRelease(release);
        internal static JObject FindLatestReleaseForSource(string current, UpdateSource source, UpdateTransport transport = null) =>
            FindLatestReleaseForChannel(current, source, PreferredUpdateChannel(), transport);
        internal static JObject FindLatestReleaseForChannel(string current, UpdateSource source, UpdateChannel channel, UpdateTransport transport = null) =>
            Updates.FindLatestReleaseForChannel(new(current, ModBase.ReleaseBaselineVersion), (LauncherUpdateSource)source,
                (LauncherUpdateChannel)channel, transport ?? new UpdateTransport());
        internal static string DownloadUpdate(JObject info, string staged, UpdateTransport transport = null) =>
            Updates.DownloadUpdate(info, staged, transport ?? new UpdateTransport(), Installer);
        internal static JObject ReleaseForDownloadSource(JObject info, UpdateSource source, UpdateTransport transport = null) =>
            Updates.ReleaseForDownloadSource(info, (LauncherUpdateSource)source, transport ?? new UpdateTransport());

        internal static ModLoader.LoaderCombo<int> CreateUpdateDownloadTask(string Url, string Target, FileChecker Check)
        {
            string Source = new Uri(Url).Host == "cnb.cool" ? "CNB" : "GitHub";
            string Version = System.Text.RegularExpressions.Regex.Match(Url, @"/(v[0-9.]+(?:-[0-9A-Za-z.-]+)?)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
            ModNet.LoaderDownload Download = new ModNet.LoaderDownload("下载启动器更新", new[] { new ModNet.NetFile(new[] { Url }, Target, Check) }) { ProgressWeight = 1 };
            return new ModLoader.LoaderCombo<int>("下载启动器更新：" + Version + "（" + Source + "）", new List<ModLoader.LoaderBase> { Download }) { OnStateChanged = ModDownloadLib.LoaderStateChangedHintOnly };
        }
        private static void DownloadWithTask(string Url, string Target, FileChecker Check)
        {
            var Work = CreateUpdateDownloadTask(Url, Target, Check);
            // A retired source can create a follow-up download. The shared task registry
            // tracks it even after this module's window and local taskbar have detached.
            if (UpdateHost is null && ModMain.FrmMain is null) Work.WaitForExit();
            else
            {
                ModBase.RunInUiWait(() =>
                {
                    Work.Start(1); ModLoader.LoaderTaskbarAdd(Work);
                    if (!LauncherApplicationServices.Session.IsSwitching && LauncherApplicationServices.Session.ActiveShell == ThisShell)
                        ModMain.FrmMain?.RefreshTaskButton(pulse: true);
                });
                Work.WaitForExit(StartIfNeeded: false);
            }
        }
        internal static void RequestSelectedUpdate(JObject release, UpdateSource source) =>
            QueueCheck(false, null, (JObject)release.DeepClone(), (LauncherUpdateSource)source);
        internal static void CheckForUpdates(bool Startup, Task StartupNoticeClosed = null) =>
            QueueCheck(Startup, StartupNoticeClosed, null, null);

        private static void QueueCheck(bool startup, Task noticeClosed, JObject selected, LauncherUpdateSource? selectedSource)
        {
            if (startup && !AutomaticCheckEnabled) return;
            var lease = Updates.TryBeginCheck();
            if (lease is null)
            {
                if (!startup) ModMain.Hint(LauncherText.Get(selected is null ? "正在检查更新，请稍候……" : "正在检查或准备更新，请稍候……"));
                return;
            }
            try
            {
                var check = CaptureDeferredUpdateCheck();
                var host = UpdateHost;
                var token = host.UpdateCancellation;
                if (!startup && selected is null)
                    ModMain.Hint(LauncherText.Format("正在通过 {0} 检查 PCL Living Fork 更新……", UpdateSourceName((UpdateSource)check.Policy.PreferredSource)));
                void Work()
                {
                    using (lease)
                    {
                        try
                        {
                            var actions = new LauncherUpdateCheckActions {
                                ReadPolicy = DeferredUpdatePolicy,
                                AutomaticCheckEnabled = () => AutomaticCheckEnabled,
                                ReadIgnoredTag = ReadIgnoredTag,
                                SaveIgnoredTag = tag => Settings.Set(IgnoredUpdateTagKey, tag),
                                DeferredChanged = RefreshDeferredUpdateIndicator,
                                TakePreloaded = (source, channel) => GlassStartupPreload.TakeRelease((UpdateSource)source, (UpdateChannel)channel),
                                WaitForStartupNotice = () => {
                                    if (!GlassStartupPreload.WaitForInterface() || !AutomaticCheckEnabled) return false;
                                    noticeClosed?.WaitAsync(token).GetAwaiter().GetResult();
                                    return AutomaticCheckEnabled;
                                },
                                NoUpdate = tag => {
                                    if (selected is not null) ModMain.Hint(LauncherText.Get("当前没有更新的版本。"));
                                    else host.ShowNoUpdate(tag);
                                },
                                Prompt = (tag, source) => {
                                    bool reuse = startup && host.Session.ActiveShell == ThisShell;
                                    if (startup && !reuse) GlassStartupPreload.TakeUpdateView(tag, (UpdateSource)source);
                                    return host.PromptForUpdate(tag, source, reuse, selected is not null);
                                }
                            };
                            var update = Updates.CheckForUpdates(check, CurrentVersion, startup, actions, new UpdateTransport(), selected, selectedSource, token);
                            if (update is not null) DownloadAndUpdate(update);
                        }
                        catch (Exception ex) when (ex.IsCanceled())
                        {
                            if (!startup) ModMain.Hint(LauncherText.Get("已取消启动器更新。"));
                        }
                        catch (Exception ex)
                        {
                            if (startup) Logger.Info("启动更新检查未完成，将在下次启动时重试。");
                            else UpdateFailure(selected is null ? ex.Message : PclLogger.ModernizeRuntimeMessage(ex.GetDisplay(false)));
                        }
                    }
                }
                if (selected is not null) Task.Run(Work);
                else ModBase.RunInNewThread(Work, "PCL Living Fork 更新检查", ThreadPriority.BelowNormal);
            }
            catch { lease.Dispose(); throw; }
        }

        private static LauncherUpdateDecision ShowPrompt(string tag, UpdateSource source, bool startup, bool selected)
        {
            var view = startup ? GlassStartupPreload.TakeUpdateView(tag, source) : null;
            int choice = ModMain.MyMsgBoxConfirmContent(LauncherText.Get("请选择本次更新的下载源。"),
                LauncherText.Get(selected ? "更新 PCL Living Fork" : "发现 PCL Living Fork 新版本"), LauncherText.Get("下载并更新"),
                () => view ??= new UpdatePromptView(tag, source), LauncherText.Get(selected ? "取消" : "暂不更新"), IsWarn: false);
            if (choice == 1) ModBase.RunInUiWait(() => source = view.SelectedSource);
            return new(selected && choice != 1 ? LauncherUpdateChoice.Cancel : (LauncherUpdateChoice)choice, (LauncherUpdateSource)source);
        }

        private static void DownloadAndUpdate(LauncherUpdateSelection selection)
        {
            try
            {
                ModMain.Hint(LauncherText.Get("正在下载 PCL Living Fork 更新……"));
                Updates.DownloadAndUpdate(selection, Paths.Base, ModBase.LauncherExecutableName, new UpdateTransport(), Installer,
                    UpdateHost.UpdateInstallActions(), UpdateHost.UpdateCancellation);
            }
            catch (Exception ex) when (ex.IsCanceled()) { ModMain.Hint(LauncherText.Get("已取消启动器更新。")); }
            catch (Exception ex) { UpdateFailure(ex.Message); }
        }
        private static void UpdateFailure(string reason)
        {
            try { UpdateHost.ShowUpdateFailureAsync(reason).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        private static void ShowUpdateFailure(string Reason)
        {
            bool GitHubFirst = PreferredUpdateSource() == UpdateSource.GitHub;
            switch (ModMain.MyMsgBox(LauncherText.Format("更新未完成，现有启动器已保留。\r\n\r\n{0}", Reason), LauncherText.Get("PCL Living Fork 更新失败"), GitHubFirst ? LauncherText.Get("GitHub 下载页") : LauncherText.Get("国内下载页"), GitHubFirst ? LauncherText.Get("CNB 备用") : LauncherText.Get("GitHub 备用"), LauncherText.Get("取消"), IsWarn: true))
            {
                case 1: ModBase.OpenWebsite(GitHubFirst ? ReleasePage : ModBase.LauncherCnbUrl + "/-/releases"); break;
                case 2: ModBase.OpenWebsite(GitHubFirst ? ModBase.LauncherCnbUrl + "/-/releases" : ReleasePage); break;
            }
        }
        private static readonly PCLCS.Platform.WindowsUpdateInstaller Installer =
            new(ModBase.LauncherDisplayName, ModernBundleIdentity.IsLivingExecutable);

        internal static void ValidateExecutable(string FileName, string ExpectedHash) => Installer.ValidateExecutable(FileName, ExpectedHash);
        internal static bool IsLivingExecutable(string FileName) => Installer.IsLivingExecutable(FileName);
        internal static void ReplaceExecutable(string Staged, string Target, string ExpectedHash, bool Restart) =>
            Installer.ReplaceExecutable(Staged, Target, ExpectedHash, Restart);

        internal static bool HandleUpdateCommand(string[] Arguments)
        {
            try
            {
                if (!Installer.HandleUpdateCommand(Arguments)) return false;
            }
            catch (Exception ex)
            {
                if (MessageBox.Show(LauncherText.Format("自动更新未完成，请从发布页手动更新。\r\n{0}", ex.Message), LauncherText.Get("PCL Living Fork 更新失败"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo(ReleasePage) { UseShellExecute = true });
                }
            }
            Environment.Exit(0);
            return true;
        }
    }
}
