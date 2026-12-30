// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using MeloongCore;
using MeloongCore.Extensions;
using MeloongCore.Wpf;
using PCLCS;
using PCLCS.Applications;

namespace PCL;

/// <summary>The active window consumes completed installation results. A switch never replays a producer.</summary>
internal sealed class InstallationPresenter(FormMain window) {
#if PCLLF_CLASSIC
    private const ShellKind Shell = ShellKind.Classic;
#else
    private const ShellKind Shell = ShellKind.Modern;
#endif
    private static LauncherSession Session => LauncherApplicationServices.Session;
    private int scheduled;
    private bool presenting;
    private volatile bool closed;

    internal static void Attach(FormMain window) {
        var observer = new InstallationPresenter(window);
        window.Closed += observer.Close;
        Session.InstallationCompleted += observer.Refresh;
        Session.InstallationInputRequired += observer.Refresh;
        Session.ActiveShellChanged += observer.Activated;
        observer.Refresh();
    }

    private void Close(object? sender, EventArgs args) {
        closed = true;
        window.Closed -= Close;
        Session.InstallationCompleted -= Refresh;
        Session.InstallationInputRequired -= Refresh;
        Session.ActiveShellChanged -= Activated;
        Session.DetachInstallationInput(Shell);
    }
    private void Activated(ShellKind shell) { if (shell == Shell) Refresh(); }
    private void Refresh() {
        if (closed || window.Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref scheduled, 1) != 0) return;
        window.Dispatcher.InvokeAsync(Drain, DispatcherPriority.Normal);
    }
    private void Drain() {
        Interlocked.Exchange(ref scheduled, 0);
        if (presenting) return;
        presenting = true;
        try { PresentPending(); }
        finally { presenting = false; }
    }
    private void PresentPending() {
        while (!closed && ReferenceEquals(window, ModMain.FrmMain)) {
            var request = Session.TakeInstallationInput(Shell);
            if (request != null) {
                if (request.Question.Kind == InstallationQuestionKind.PackPreview) {
                    _ = ShowPreviewAsync(request);
                    return;
                }
                using (request) {
                    try { request.Answer(Choose(request.Question)); }
                    catch (Exception error) {
                        request.Answer(new());
                        Logger.Warn(error, "无法显示安装确认，已取消此选择");
                    }
                }
                continue;
            }
            if (Session.TakeInstallation(Shell) is not { } result) break;
            try { Apply(result); }
            catch (Exception error) { Logger.Warn(error, "无法刷新已结束的安装任务"); }
        }
    }

    internal static int Preview(string summary, PackUpdatePlan plan, McVersion current, CancellationToken token) {
        if (ModBase.RunInUi()) throw new InvalidOperationException("请从安装任务发起整合包预览。");
        var review = PackInstallationPreview.Capture<PackUpdateFile, PackUpdatePackage, PackUpdateChange>(plan, current);
        var answer = Request(new(InstallationQuestionKind.PackPreview, "整合包更新预览") { Text = summary, Preview = review }, token);
        token.ThrowIfCancellationRequested();
        if (answer.Button != 1 || plan.PolicyPreviewOnly || answer.Choices is null) return 0;
        review.ApplyChoices<PackUpdateFile, PackUpdatePackage, PackUpdateChange>(plan, answer.Choices);
        return 1;
    }

    private async Task ShowPreviewAsync(LauncherSession.InstallationInput request) {
        using (request) {
            try {
                var question = request.Question;
                var review = question.Preview ?? throw new InvalidOperationException("缺少整合包预览计划。");
                var local = review.Open<PackUpdateFile, PackUpdatePackage, PackUpdateChange, PackUpdatePlan>();
                ModpackUpdatePreviewView? preview = null;
                int choice;
                try {
                    choice = ModMain.MyMsgBoxConfirmContent(question.Text, question.Title,
                        local.PolicyPreviewOnly ? "关闭预览" : "按以上选择更新",
                        () => preview = new ModpackUpdatePreviewView(local, review.Minecraft, new(review.Loaders), true),
                        IsWarn: false);
                } finally {
                    if (preview != null) await preview.CloseAndDrainAsync().ConfigureAwait(false);
                }
                var decisions = choice == 1 && !local.PolicyPreviewOnly
                    ? review.ReadChoices<PackUpdateFile, PackUpdatePackage, PackUpdateChange>(local) : null;
                request.Answer(new(choice, Choices: decisions));
            } catch (Exception error) {
                request.Answer(new());
                Logger.Warn(error, "无法显示或核验整合包更新预览");
            }
        }
        Refresh();
    }

    private void Apply(InstallationReport report) {
        if (report.InstalledMod is { } mod) {
            ModDownloadInstaller.PresentInstall(mod);
            return;
        }
        if (report.Operation is InstallationOperation.AddFolder or InstallationOperation.ImportFolder) {
#if PCLLF_CLASSIC
            PageSelectLeft.AddFolder(report.Path, report.Name, false);
#else
            LauncherGameFolders.Add(report.Path, report.Name, false);
#endif
            if (report.Operation == InstallationOperation.ImportFolder) window.PageChange((FormMain.PageStackData)FormMain.PageType.InstanceSelect);
            return;
        }

        var presentation = ModDownloadLib.Presentation;
        if (report.Operation == InstallationOperation.Save) {
            ShowDownload(report.Name, report.State, report.Failure);
            return;
        }
        if (report.Operation is InstallationOperation.Install or InstallationOperation.Modify) {
            switch (report.State) {
                case InstallationState.Succeeded:
                    presentation.Hint(LauncherText.Format(report.RenameFailed ? "{0}成功，但重命名失败！" : "{0}成功！", report.Name), 2);
                    break;
                case InstallationState.Canceled:
                    presentation.Hint(LauncherText.Format("{0}已取消！", report.Name), 0);
                    break;
                case InstallationState.Failed:
                    presentation.Message(new ModpackMessage {
                        Title = LauncherText.Format("{0}失败", report.Name), Text = report.Failure ?? LauncherText.Get("未知错误！"), IsWarn = true
                    });
                    break;
            }
        }
        if (report.State == InstallationState.Succeeded && report.PreviousPath != null) RefreshInstance(report);
        if (report.GameRoot != null && PathUtils.IsSame(report.GameRoot, ModMinecraft.McFolderSelected))
            ModDownloadLib.Desktop.RefreshInstanceList();
    }

    private void RefreshInstance(InstallationReport report) {
#if PCLLF_CLASSIC
        var editor = PageInstanceLeft.Instance;
#else
        var editor = LauncherInstanceContext.Instance;
#endif
        bool editing = editor != null && PathUtils.IsSame(editor.PathVersion, report.PreviousPath);
        var selected = report.SelectionRefreshed ? ModMinecraft.McInstanceSelected : null;
        if (selected != null && !PathUtils.IsSame(selected.PathVersion, report.Path)) selected = null;
        if (!editing && selected == null) return;
        var instance = selected ?? new ModMinecraft.McInstance(report.Path);
        if (!instance.IsLoaded) instance.Load();
        if (selected != null) {
#if PCLLF_CLASSIC
            InstanceLogin.Selected(instance);
            ModMain.FrmLaunchRight?.RefreshRecentWorlds();
#else
            LauncherAccountSession.OnInstanceChanged();
            GlassSkinSites.OnInstanceChanged();
            InstanceLogin.Selected(instance);
            FormMain.RefreshRecentWorlds();
#endif
        }
        if (!editing) return;
#if PCLLF_CLASSIC
        if (!ReferenceEquals(PageInstanceLeft.Instance, editor)) return;
        PageInstanceLeft.Instance = instance;
        ModMain.FrmInstanceLeft?.RefreshPackUpdatePage();
#else
        if (!ReferenceEquals(LauncherInstanceContext.Instance, editor)) return;
        LauncherInstanceContext.Instance = instance;
        window.RefreshGlassPackUpdate();
#endif
    }

    internal static void ShowDownload(ModLoader.LoaderBase loader) {
        if (loader.State is ModBase.LoadState.Loading or ModBase.LoadState.Waiting) return;
        var state = loader.State == ModBase.LoadState.Finished ? InstallationState.Succeeded :
            loader.State == ModBase.LoadState.Canceled ? InstallationState.Canceled : InstallationState.Failed;
        ShowDownload(loader.Name, state, loader.Error?.GetDisplay(false));
    }

    internal static ModLoader.LoaderCombo<string> UpdateTask(string name, ModLoader.LoaderTask<string, string> step) {
        var combo = new ModLoader.LoaderCombo<string>(name, [step]);
        combo.OnWorkCompletion(() => ShowDownload(combo));
        return combo;
    }

    private static void ShowDownload(string name, InstallationState state, string? failure) {
        var show = ModDownloadLib.Presentation.Hint;
        if (state == InstallationState.Succeeded) show(LauncherText.Format("{0}成功！", name), 2);
        else if (state == InstallationState.Failed) show(LauncherText.Format("{0}失败：{1}", name, failure ?? ""), 1);
        else show(LauncherText.Format("{0}已取消！", name), 0);
    }

    // An interactive command on the dispatcher can collect its own input.
    // A producer running after a switch always asks the active presenter.
    private static InstallationAnswer Request(InstallationQuestion question, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        if (ModBase.RunInUi()) {
            if (Session.IsSwitching || Session.ActiveShell != Shell) throw new OperationCanceledException();
            var answer = Choose(question);
            if (Session.IsSwitching || Session.ActiveShell != Shell) throw new OperationCanceledException();
            return answer;
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try { return Session.RequestInstallationInputAsync(question, stop.Token).GetAwaiter().GetResult(); }
        finally { stop.Cancel(); }
    }

    internal static int Confirm(ModpackMessage message) => Request(new(InstallationQuestionKind.Confirmation, message.Title) {
        Text = message.Text, Accept = message.Button1, Decline = message.Button2,
        IsWarning = message.IsWarn, Wait = message.ForceWait
    }, message.Cancellation).Button;
    internal static string? Name(string parent) => Request(new(InstallationQuestionKind.Name, "输入版本名称") { Text = parent }).Value;
    internal static DirectoryBinding? ConfirmDestination() =>
        Request(new(InstallationQuestionKind.Destination, "选择安装目标（必须是一个空文件夹）")).Folder;
    internal static string? SelectArchive(string title, CancellationToken token) =>
        Request(new(InstallationQuestionKind.Archive, title), token).Value;
    internal static string? ProjectAddress(CancellationToken token) =>
        Request(new(InstallationQuestionKind.ProjectAddress, "整合包项目地址"), token).Value;
    internal static string? SelectVersionId(List<ResourceVersion> versions, string name, string? current, CancellationToken token) =>
        Request(new(InstallationQuestionKind.Version, name) {
            Text = current ?? "",
            Versions = versions.Select(item => new InstallationVersion(item.Id!, item.Display, item.ReleaseDate,
                item.ReleaseTypeCode, item.GameVersions?.ToArray() ?? [], item.ModLoaders)).ToArray()
        }, token).Value;

    private static InstallationAnswer Choose(InstallationQuestion question) {
        switch (question.Kind) {
            case InstallationQuestionKind.Confirmation:
                return new(ModMain.MyMsgBox(question.Text, question.Title, question.Accept, question.Decline,
                    IsWarn: question.IsWarning, ForceWait: question.Wait));
            case InstallationQuestionKind.Name:
                return new(Value: ModMain.MyMsgBoxInput(question.Title, "", "", new Collection<Validate> { new ValidateFolderName(question.Text) }));
            case InstallationQuestionKind.Destination:
                ModMain.MyMsgBox("接下来请选择一个空文件夹，它会被安装到这个文件夹里。", "安装", "继续", ForceWait: true);
                var path = Dialogs.SelectFolder(question.Title, false).FirstOrDefault();
                return new(Folder: string.IsNullOrEmpty(path) ? null : DirectoryBinding.Capture(path));
            case InstallationQuestionKind.Archive:
                return new(Value: Dialogs.SelectFile(question.Title, false, filter: new[] { (new[] { "zip", "mrpack" }, "整合包文件") }).FirstOrDefault());
            case InstallationQuestionKind.ProjectAddress:
                return new(Value: ModMain.MyMsgBoxInput(question.Title, "CurseForge 或 Modrinth 整合包项目地址", "", Button2: "取消"));
            case InstallationQuestionKind.Version:
                var versions = question.Versions.Select(row => new ResourceVersion {
                    Id = row.Id, Display = row.Display, ReleaseDate = row.Released, ReleaseTypeCode = row.Channel,
                    GameVersions = row.Games.ToList(), ModLoaders = row.Loaders
                }).ToList();
                return new(Value: ModpackUpdateFlow.SelectOnlineVersion(versions, question.Title, question.Text)?.Id);
            default: throw new InvalidOperationException("未知安装选择。");
        }
    }

    internal static bool OfferLauncher(string folder, string? launcher, CancellationToken cancellation) {
        ModBase.OpenExplorer(folder);
        if (launcher == null || Confirm(new ModpackMessage {
            Title = "换用整合包启动器？", Text = "整合包里似乎自带了启动器，是否换用它继续安装？\r\n即将打开：" + launcher,
            Button1 = "换用", Button2 = "不换用", Cancellation = cancellation
        }) != 1) return false;
        return ModBase.RunInUiWait(() => {
            cancellation.ThrowIfCancellationRequested();
            if (Session.IsSwitching || Session.ActiveShell != Shell || ModMain.FrmMain is not { } current)
                throw new OperationCanceledException();
            ModBase.StartProcess(launcher, "--wait");
            current.EndProgram(false);
            return true;
        });
    }
}

internal sealed class InstallationView {
    internal Action RefreshInstanceList = () => ModLoader.LoaderFolderRun(ModMinecraft.McInstanceListLoader,
        ModMinecraft.McFolderSelected, ModLoader.LoaderFolderRunType.ForceRun, MaxDepth: 1, ExtraPath: @"versions\");
    internal Action<bool> RefreshTask = pulse => {
        try {
#if PCLLF_CLASSIC
            ModMain.FrmMain?.BtnExtraDownload.ShowRefresh();
            if (pulse) ModMain.FrmMain?.BtnExtraDownload.Ribble();
#else
            ModMain.FrmMain?.RefreshTaskButton(pulse: pulse);
#endif
        } catch (Exception error) { Logger.Warn(error, "安装任务已启动，刷新下载提示失败"); }
    };
}
