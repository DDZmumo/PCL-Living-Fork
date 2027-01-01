// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, you can obtain one at https://mozilla.org/MPL/2.0/.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MeloongCore;
using PCLCS;
using PCLCS.Applications;
using Instance = PCL.ModMinecraft.McInstance;
using Plan = PCLCS.ModDownloadDependencyPlan<PCL.ResourceVersion>;

namespace PCL;

internal sealed class ModDownloadProgressView : ModDownloadDependencyView, IDownloadCheckDialog
{
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock heading;
    private readonly CancellationTokenSource cancel = new(), skip = new();
    private readonly bool full;
    private readonly bool dependencies;
    private readonly Func<ModDownloadProgressView, Task> inspect;
    private bool started;
    public Action? CompleteDialog { get; set; }
    internal CancellationToken Cancellation => cancel.Token;
    internal CancellationToken Compatibility => skip.Token;
    internal bool Completed { get; private set; }
    internal Exception? Failure { get; private set; }
    internal Plan? Plan { get; set; }
    internal ModDownloadInstaller.Review? Primary { get; set; }
    internal ModDownloadInstaller.Review? Combined { get; set; }
    /// <summary>True when the compatibility review ran to the end. After Skip the download is not reviewed again.</summary>
    internal bool Reviewed => full && !skip.IsCancellationRequested;
    /// <summary>Set by a shell that shows the outcome inside the check dialog. The user has already chosen there.</summary>
    internal ModDependencyDownloadChoice? Decision { get; set; }
    internal string Heading { set => heading.Text = value; }

    internal ModDownloadProgressView(string name, bool full, bool dependencies, Func<ModDownloadProgressView, Task> inspect)
    {
        this.full = full;
        this.dependencies = dependencies;
        this.inspect = inspect;
        var loader = CreateCheckLoader();
        loader.HorizontalAlignment = HorizontalAlignment.Center;
        loader.Margin = new Thickness(0, 4, 0, 12);
        Children.Add(loader);
        Children.Add(heading = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 6) });
        status.TextAlignment = TextAlignment.Center;
        status.Text = "正在核对 Minecraft 版本和模组加载器……";
        Children.Add(status);
        if (full) Children.Add(new TextBlock {
            Text = dependencies ? "跳过兼容性检测后，仍会核对版本、加载器并查找必需前置。" : "跳过兼容性检测后，仍会核对版本和加载器。",
            Opacity = .8, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 4)
        });
        Loaded += Run;
    }

    internal void Report(string message) => status.Text = message;

    /// <summary>The review that applies to the user's choice: dependencies are only reviewed when they are installed too.</summary>
    internal ModDownloadInstaller.Review? ReviewFor(ModDependencyDownloadChoice choice) =>
        choice == ModDependencyDownloadChoice.WithDependencies ? Combined : Primary;

    public bool SkipCompatibility()
    {
        if (!full) return false;
        if (!skip.IsCancellationRequested) {
            skip.Cancel();
            Report(dependencies ? "已跳过兼容性检测，正在完成版本和必需前置检查……" : "已跳过兼容性检测，正在完成版本检查……");
        }
        return true;
    }

    private async void Run(object sender, RoutedEventArgs args)
    {
        if (started) return;
        started = true;
        try {
            await Dispatcher.Yield(DispatcherPriority.Background);
            Cancellation.ThrowIfCancellationRequested();
            await inspect(this);
        } catch (Exception error) { Failure = error; }
        if (cancel.IsCancellationRequested) return;
        Completed = true;
        CompleteDialog?.Invoke();
    }

    internal void Detach()
    {
        CompleteDialog = null;
        if (!Completed) { cancel.Cancel(); skip.Cancel(); }
    }
}

internal static partial class ModDownloadInstaller
{
    internal static void Start(ResourceProjectModelData project, ResourceVersion version, string fileName,
        ResourceDownloadReason reason, Instance? owner)
    {
        // The resource detail controller already obtained the player’s confirmation.
        if (ModModpackMode.Locked(PackFeature.Mods)) return;
        if (owner is null) { ModMain.Hint("请先选择游戏实例。", ModMain.HintType.Red); return; }
        // Each shell presents the check in its own modal (ShowCheck).
        PrepareAndStart(project, version, fileName, reason, owner, (panel, full) => ShowCheck(panel, full, project, version, owner));
    }

    internal sealed record Review(string? Conflict, bool Unverified);

    internal static bool MatchesEnvironment(ResourceVersion version, string minecraft, ModLoaders loaders,
        ModLoaders projectLoaders = ModLoaders.None) => ModDownloadTarget.MatchesEnvironment(version, minecraft, loaders, projectLoaders);

    internal static string ModTarget(string folder, string fileName) => ModDownloadTarget.FileName(folder, fileName);

    internal static void PrepareAndStart(ResourceProjectModelData project, ResourceVersion version, string fileName,
        ResourceDownloadReason reason, Instance owner, Action<ModDownloadProgressView, bool> showCheck)
    {
        bool dependencies = Settings.Get<bool>("ToolDownloadModDependencies");
        bool full = ModDownloadCompatibility.Enabled;
        string target = "";
        var selection = new ModDownloadSelection(version);
        ModDownloadTarget? binding = null;
        var panel = new ModDownloadProgressView(project.TranslatedName ?? fileName, full, dependencies, async view => {
            var token = view.Cancellation;
            target = await Task.Run(() => {
                if (!owner.IsLoaded) owner.Load();
                token.ThrowIfCancellationRequested();
                if (!owner.Version.Reliable || !Directory.Exists(owner.PathVersion))
                    throw new IOException("无法确认所选实例的版本，请重新选择实例或使用另存为。");
                if (!MatchesEnvironment(version, owner.Version.VanillaName, owner.Version.ModLoaders, project.ModLoaders))
                    throw new IOException($"这个文件不支持 {owner.Name} 的 Minecraft {owner.Version.VanillaName} 或模组加载器。");
                string game = owner.PathIndie;
                binding = new ModDownloadTarget(Path.Combine(game, "mods"), owner.PathVersion, game);
                return ModTarget(binding.Folder, fileName);
            }, token);
            token.ThrowIfCancellationRequested();
            if (dependencies) {
                view.Report("正在查找并核对必需前置……");
                view.Plan = await Task.Run(() => ModDownloadDependencies.Prepare(project, version, target, owner, token), token);
            }
            token.ThrowIfCancellationRequested();
            var compatibility = view.Compatibility;
            if (!full || compatibility.IsCancellationRequested) return;
            view.Report("正在检查与实例中已启用 Mod 的兼容性……");
            // The worker is read-only. Skip can finish the dialog without waiting for
            // a slow range request. Only the UI continuation can submit a download.
            var proposal = view.Plan;
            try {
                (view.Primary, view.Combined) = await Task.Run(() => ReviewDownloads(project, version, target, owner, proposal, compatibility),
                    compatibility).WaitAsync(compatibility);
            } catch (OperationCanceledException) when (compatibility.IsCancellationRequested) { }
        });
        try { showCheck(panel, full); } finally { panel.Detach(); }
        if (!panel.Completed) return;
        if (panel.Failure is { } error) {
            // A shell that shows the outcome inside the check dialog has reported the error there.
            if (panel.Decision is null) ModMain.MyMsgBox(error.Message, "无法安装 Mod", "确定", IsWarn: true);
            return;
        }
        full = panel.Reviewed;

        // Without a decision from the check dialog, ask in follow-up dialogs.
        var plan = panel.Plan;
        var choice = panel.Decision ?? (plan is null ? ModDependencyDownloadChoice.PrimaryOnly : ModDownloadDependencies.Confirm(plan));
        if (choice == ModDependencyDownloadChoice.Cancel) return;
        if (choice == ModDependencyDownloadChoice.PrimaryOnly) plan = null;
        else if (choice != ModDependencyDownloadChoice.WithDependencies || plan is not { CanInstall: true })
            throw new IOException("未确认有效的前置安装计划。");
        if (full && panel.Decision is null) {
            var review = panel.ReviewFor(choice) ?? throw new IOException("未完成 Mod 兼容性检测。");
            if (review.Conflict is not null) {
                ModMain.MyMsgBox(review.Conflict, "模组安装会引入冲突", "确定", IsWarn: true);
                return;
            }
            if (review.Unverified && ModMain.MyMsgBox(
                "部分 Mod 的声明只能在下载后核对。可以继续下载，已确认有冲突的文件会在写入实例前拦下。",
                "模组兼容性待复核", "继续下载", "取消") != 1) return;
        }
        string folder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        if (binding is null || !MatchesEnvironment(version, owner.Version.VanillaName, owner.Version.ModLoaders, project.ModLoaders))
            throw new IOException("所选实例环境已变化，请重新检查模组。");
        selection.Validate(version);
        binding.Validate(owner.PathIndie);
        var items = PrepareFiles(project, version, target, plan);
        IReadOnlySet<string> Verify(IReadOnlyList<StagedFile> staged, CancellationToken token) {
            var current = new ModDownloadCompatibility(folder, owner, token);
            if (current.FindConflict(items, current.ReadDownloaded(staged, token), token, downloaded: true, allowMissingForNew: plan is null) is { } problem)
                throw new IOException("未安装 Mod，下载后复核发现冲突：" + problem.Message);
            return items.Select(item => item.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        StartPreparedFiles("Mod 下载：" + project.TranslatedName + " ", items,
            plan?.Dependencies.Where(item => item.Installed).ToArray() ?? [], reason, owner,
            plan?.MinecraftVersion, plan?.Loader ?? ModLoaders.None, full ? Verify : null, binding);
    }

    private static void TrackDownload(ModLoader.LoaderCombo<string> loader, Action refresh, int count, string fileName)
    {
        // The worker starts asynchronously. The taskbar retires Waiting entries on every refresh.
        loader.OnStateChangedUi += (current, state, previous) => {
            if (state == ModBase.LoadState.Loading && previous == ModBase.LoadState.Waiting && current.State == state) {
                ModLoader.LoaderTaskbarAdd(loader);
                refresh();
                ModMain.Hint(count == 1 ? LauncherText.Format("开始下载 Mod：{0}", fileName) : LauncherText.Format("开始下载 {0} 个 Mod 文件。", count));
            } else if (state == current.State) {
                ModDownloadLib.LoaderStateChangedHintOnly(current);
            }
        };
    }

    private static (Review Primary, Review Combined) ReviewDownloads(ResourceProjectModelData project, ResourceVersion version,
        string target, Instance owner, Plan? plan, CancellationToken token)
    {
        var items = PrepareFiles(project, version, target, plan?.CanInstall == true ? plan : null);
        var check = new ModDownloadCompatibility(Path.GetDirectoryName(target)!, owner, token);
        var declarations = check.ReadOnline(items, token);
        Review Evaluate(IReadOnlyList<PreparedFile> files, bool primaryOnly) =>
            new(check.FindConflict(files, declarations, token, allowMissingForNew: primaryOnly)?.Message,
                check.InstalledMetadataIncomplete || files.Any(item => ModDownloadCompatibility.IsUnverified(declarations[ModDownloadCompatibility.ProjectKey(item)])));
        var primary = Evaluate([items[^1]], true);
        return (primary, plan?.CanInstall == true ? Evaluate(items, false) : primary);
    }

    internal sealed record PreparedFile(ResourceProjectModelData Project, ResourceVersion Version, string Target, bool Dependency) {
        internal bool RequiredForBatch { get; init; }
    }
    internal sealed record StagedFile(PreparedFile Item, string Payload);

    internal static Func<string> DownloadCache = () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCLLivingFork", "Cache", "ModDownloads");
    private static string Key(string path) => Path.GetFullPath(PathUtils.RemoveExtendedPrefix(path)).TrimEnd('\\','/');
    internal static bool MatchesVerifiedProject(string path, ResourceProjectModelData project, CancellationToken token) {
        var entry = LocalResourceLoaders.LocalResourceLoader.Output?.ToArray().FirstOrDefault(mod => mod is not null &&
            string.Equals(Key(mod.StorageKey),Key(path),StringComparison.OrdinalIgnoreCase));
        var cached = entry?.Project; string? expected = entry?.ProjectVersion?.Hash;
        if (cached is null || cached.Platform != project.Platform || string.IsNullOrWhiteSpace(cached.Id) || string.IsNullOrWhiteSpace(project.Id) ||
            ResourceProjectKey.Get(cached.Platform,cached.Id) != ResourceProjectKey.Get(project.Platform,project.Id) || string.IsNullOrWhiteSpace(expected)) return false;
        return InstalledModHashes.Matches(path, expected, token);
    }
    internal static IReadOnlyCollection<string>? ReadIds(string path, ModDependencyInspector.InspectionContext context, CancellationToken token) {
        var report = ModDependencyInspector.ReadSingleArchive(path, context, token);
        if (report.MetadataIncomplete || report.Mods.Any(mod => mod.IncompatibleLoader)) return null;
        return report.Mods.Where(mod => !mod.IsNested && !mod.IsBuiltin && !mod.IsMetadataOnly && !string.IsNullOrWhiteSpace(mod.Id))
            .Select(mod => mod.Id).Distinct(StringComparer.Ordinal).ToArray();
    }
    private static ModDependencyInspector.InspectionContext Context(ModMinecraft.McInstance? owner, ResourceVersion version) {
        if (owner is not null) return ModDependencyInspector.ContextForInstance(owner);
        var context = new ModDependencyInspector.InspectionContext { MinecraftVersion = version.GameVersions?.FirstOrDefault(), IgnoreJavaRequirements = true };
        if (version.ModLoaders.HasFlag(ModLoaders.Fabric)) context.LoaderVersions["fabricloader"] = "";
        if (version.ModLoaders.HasFlag(ModLoaders.Forge)) context.LoaderVersions["forge"] = "";
        if (version.ModLoaders.HasFlag(ModLoaders.NeoForge)) context.LoaderVersions["neoforge"] = "";
        context.LoaderKnown = context.LoaderVersions.Count > 0;
        return context;
    }

    internal static ModLoader.LoaderTask<string, string> CreateInstallTask(ResourceProjectModelData project, ResourceVersion version,
        string payload, string target, Instance? owner, bool enableDependency = false) =>
        CreateCheckedInstallTask(project, version, payload, target, owner, enableDependency, null, null);

    private static ModLoader.LoaderTask<string, string> CreateCheckedInstallTask(ResourceProjectModelData project, ResourceVersion version,
        string payload, string target, Instance? owner, bool enable, Func<bool>? approved, ModDownloadTarget? batch) {
        var file = new ModDownloadFile(target, version.Hash, version.Size, enable);
        var destination = batch ?? new ModDownloadTarget(Path.GetDirectoryName(Path.GetFullPath(target))!, owner?.PathVersion, owner?.PathIndie);
        return new ModLoader.LoaderTask<string, string>("检查并替换已有模组", task => {
            if (approved is not null && !approved()) { task.Output = target; return; }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(task.CreateCancellationToken());
            using var writer = PackGuard.TrackWriter(PackFeature.Mods, linked.Cancel);
            using var lease = batch is null ? LauncherApplicationServices.Session.Instances.TryReserve(InstanceOperation.Install,
                destination.ReservationPaths) ?? throw new IOException("目标实例正在使用。") : null;
            destination.Validate(owner?.PathIndie);
            var context = Context(owner, version);
            var installer = new ModFileInstall((path, ct) => ReadIds(path, context, ct), (path, ct) => MatchesVerifiedProject(path, project, ct)) {
                CleanupWarning = error => Logger.Warn(error, "清理已完成的 Mod 安装事务副本失败")
            };
            var result = destination.Install(owner?.Config, installer, payload, file, linked.Token,
                (done, total) => task.Progress = total == 0 ? 0 : Math.Min(0.99, (double)done / total));
            task.Output = result.Destination;
            LauncherApplicationServices.Session.RecordInstalledMod(result);
        }) { ProgressWeight = 1, InterruptOnCancel = false, Block = true };
    }

    private static List<PreparedFile> PrepareFiles(ResourceProjectModelData project, ResourceVersion version, string target, Plan? plan) =>
        ModDownloadProposal.Prepare(project, version, target, plan).Select(file =>
            new PreparedFile(file.Project, file.Version, file.Target, file.Dependency)).ToList();

    internal static ModLoader.LoaderCombo<string> StartPrepared(ResourceProjectModelData project, ResourceVersion version, string target,
        ResourceDownloadReason reason, Instance? owner, Plan? plan = null) =>
        StartPreparedFiles("Mod 下载：" + project.TranslatedName + " ", PrepareFiles(project, version, target, plan),
            plan?.Dependencies.Where(item => item.Installed).ToArray() ?? [], reason, owner, plan?.MinecraftVersion, plan?.Loader ?? ModLoaders.None);

    internal static ModLoader.LoaderCombo<string> StartPreparedFiles(string title, IReadOnlyList<PreparedFile> items,
        IReadOnlyList<ModDownloadDependency<ResourceVersion>> installed, ResourceDownloadReason reason,
        Instance? owner, string? minecraft, ModLoaders loaderKind,
        Func<IReadOnlyList<StagedFile>, CancellationToken, IReadOnlySet<string>>? verify = null, ModDownloadTarget? binding = null) {
        if (items.Count == 0) throw new IOException("没有待安装的模组。");
        var destination = binding ?? new ModDownloadTarget(Path.GetDirectoryName(Path.GetFullPath(items[0].Target))!, owner?.PathVersion, owner?.PathIndie);
        destination.Validate(owner?.PathIndie);
        destination.ValidateFiles(items.Select(item => item.Target));
        var required = installed.Select(item => (item.Name, item.Version?.Hash)).ToArray();
        var stage = new ModDownloadStage(DownloadCache());
        ModLoader.LoaderCombo<string>? operation = null;
        void Cleanup() {
            try { stage.Dispose(); }
            catch (Exception error) { Logger.Warn(error, "清理 Mod 下载暂存失败"); }
        }
        try {
            var files = new List<ModNet.NetFile>();
            var tasks = new List<ModLoader.LoaderBase>();
            var staged = new List<StagedFile>();
            IReadOnlySet<string>? approved = null;
            for (int index = 0; index < items.Count; index++) {
                var item = items[index];
                string payload = stage.Payload(index, item.Target);
                files.Add(item.Version.ToNetFile(payload, item.Dependency ? ResourceVersion.DownloadReason.Dependency :
                    (ResourceVersion.DownloadReason)(int)reason, minecraft, loaderKind));
                if (verify is not null) staged.Add(new(item, payload));
                tasks.Add(CreateCheckedInstallTask(item.Project, item.Version, payload, item.Target, owner,
                    item.Dependency || item.RequiredForBatch, verify is null ? null : () => approved!.Contains(item.Target), destination));
            }
            if (required.Length > 0) tasks.Insert(0, new ModLoader.LoaderTask<string, string>("复核已安装前置", task => {
                destination.Validate(owner?.PathIndie);
                var hashes = new InstalledModHashes(destination.Folder);
                foreach (var item in required)
                    if (!hashes.Contains(item.Hash, task.CreateCancellationToken()))
                        throw new IOException("前置 " + item.Name + " 在确认后发生变化，请重新下载。");
            }) { InterruptOnCancel = false, Block = true });
            if (verify is not null) tasks.Insert(0, new ModLoader.LoaderTask<string, string>("复核 Mod 兼容性", task => {
                destination.Validate(owner?.PathIndie);
                approved = verify(staged, task.CreateCancellationToken()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (approved.Except(staged.Select(file => file.Item.Target), StringComparer.OrdinalIgnoreCase).Any())
                    throw new IOException("复核结果包含未确认的模组。");
            }) { InterruptOnCancel = false, Block = true });
            var download = new ModNet.LoaderDownload("下载模组及必需前置", files) { ProgressWeight = 6, Block = true };
            tasks.Insert(0, download);
            var loader = operation = new ModLoader.LoaderCombo<string>(title, tasks) { TaskTargetPath = owner?.PathVersion ?? destination.Folder };
            TrackDownload(loader, RefreshModButton, items.Count, Path.GetFileName(items[^1].Target));

            // The session owns one lease for the entire batch. The actual worker
            // and network drain, not a dispatcher event, retire that lease.
            var worker = new RedoableWorker(LoaderFileOperation.CreateWorkload(loader, ""));
            worker.Failed += error => {
                if (loader.State is ModBase.LoadState.Waiting or ModBase.LoadState.Loading) loader.Failed(error);
            };
            LauncherApplicationServices.Session.StartInstallationBatch(LauncherApplicationServices.TaskOwner,
                loader, destination.ReservationPaths, () => {
                    destination.PrepareDirectory(owner?.Config);
                    loader.OnWorkCompletion(() => {
                        if (download.State != ModBase.LoadState.Waiting) MmcDownloads.DrainAsync(download).GetAwaiter().GetResult();
                        Cleanup();
                    });
                    loader.ScheduleTaskbarWork(finished => {
                        worker.Stopped += () => finished();
                        worker.Start();
                    }, () => { });
                });
            return loader;
        } catch {
            if (operation is null || operation.State == ModBase.LoadState.Waiting) Cleanup();
            else if (operation.State == ModBase.LoadState.Loading) operation.Cancel();
            throw;
        }
    }
}
