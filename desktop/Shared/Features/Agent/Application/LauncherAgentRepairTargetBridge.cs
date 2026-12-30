// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Diagnostics;
using System.IO;
using System.Windows;
using MeloongCore;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using Instance = PCL.ModMinecraft.McInstance;
using Inspector = PCL.ModDependencyInspector;
using Report = PCL.ModDependencyInspector.InspectionReport;
using Plan = PCL.ModDependencyAutoFill.Plan;

namespace PCL;

internal static partial class LauncherRepairService
{
    // Files are resolved by the launcher's inspector. Neither the model nor a report
    // supplies paths, URLs, operations, hashes or permission to start a download.
    internal sealed record Edit(DependencyRepairChange Change, string? LocalSource = null, int DownloadIndex = -1);
    internal sealed record Work(Plan? Plan, IReadOnlyList<Edit> Edits, IReadOnlyList<string> Description);

    internal sealed class Target(Instance instance, string version, string game)
    {
        private readonly string _mods = Path.Combine(game, "mods");

        internal static bool SameFolder(string left, string right) =>
            Inspector.SameFilePath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)));

        internal void CheckIdentity(bool write)
        {
            if (!Directory.Exists(version) || !Directory.Exists(_mods) ||
                !SameFolder(instance.PathVersion, version) ||
                !SameFolder(instance.PathIndie, game))
                throw new IOException(LauncherText.Get("实例目录或隔离设置已变化，请从新的启动报告重新检查。"));
            InstanceCloner.EnsureNoLinks(version);
            InstanceCloner.EnsureNoLinks(_mods);
            MmcInstanceCapabilities.RequireLegacy(version, LauncherText.Get("修复模组依赖"));
            if (write) LauncherAgentRuntimeHost.Current.RepairHost.RequireWritable(version, game, instance.Name);
        }

        // This launcher may have restarted while the previous JVM kept running.
        // Check the persistent game journals on the worker, including after downloads.
        private void CheckGameSessions()
        {
            if (WorldBackups.Service.ModUpdateBlockReason(game) != null)
                throw new IOException(LauncherText.Get("此目录仍有游戏运行或正在写入日志，请退出游戏后重试。"));
        }

        private Report Inspect(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CheckIdentity(false);
            var context = Inspector.ContextForInstance(instance);
            var report = Inspector.ScanRaw(_mods, context, token, true);
            report.PackOrigin = PackDependencyOrigin.Read(version, game, ModModpackMode.Enabled,
                ModpackUpdate.ReadManifest, ModpackUpdate.DigestForInspection, token);
            return report;
        }

        private string Stamp(Report report, CancellationToken token)
        {
            var file = Path.Combine(version, Path.GetFileName(version) + ".json");
            InstanceCloner.EnsureNoLinks(file);
            return ModDependencyAutoFill.Service.Fingerprint(report) + "|" + FileTaskProgress.Digest(file, token, null);
        }

        private static string Evidence(Report report)
        {
            string loaders = string.Join(", ", report.Context.LoaderVersions.Select(v => v.Key + " " + v.Value));
            var lines = report.Issues.Where(i => i.IsError).Take(5).Select(i =>
                (i.Owner?.Id ?? "?") + " → " + (i.Requirement?.Display ?? i.KindValue.ToString()));
            return LauncherText.Get("本地模组声明") + " · Minecraft " + report.Context.MinecraftVersion + " · " + loaders +
                "\n" + string.Join("\n", lines.Select(s => s.Length > 180 ? s[..180] + "…" : s));
        }

        internal Task<Offer> PreviewAsync(CancellationToken token) => Task.Run(async () => {
            var report = Inspect(token);
            string stamp = Stamp(report, token);
            string evidence = Evidence(report);
            Offer Stop(string message) => new(evidence, LauncherText.Get(message), []);
            if (report.MetadataIncomplete || !report.Context.LoaderKnown || string.IsNullOrWhiteSpace(report.Context.MinecraftVersion))
                return Stop("缺少可验证的加载器或模组声明。请检查 latest.log 中的加载器版本和最早的报错。");
            if (report.PackOrigin is { IsPack: true, Complete: false })
                return Stop("整合包基线不完整，请先在整合包更新页核对来源。");
            if (PackGuard.Locked(PackFeature.Mods)) return new Offer(evidence, PackGuard.Reason(PackFeature.Mods), []);
            if (!report.HasErrors)
                return Stop("本地声明未发现确定的必需依赖错误。请查看本次 latest.log 或崩溃报告中最早的 Caused by，未建议改动。");

            var local = ModDependencyActivation.Prepare(_mods, report, token);
            Work? work = local.Enables.Count > 0 ? DescribePlan(local) : Replacement(report, _mods, token);
            bool needsDownload = report.Issues.Any(i => i.IsError &&
                i.KindValue == ModDependencyIssueKind.MissingRequired && i.Requirement is { IsUnknown: false } &&
                i.Requirement.KindValue == ModDependencyKind.Required && !Inspector.IsInternalLoaderId(i.Requirement.Id) &&
                !local.Enables.Any(e => e.ResolvedIssues.Contains(ModDependencyActivation.IssueKey(i))));
            if (needsDownload) {
                token.ThrowIfCancellationRequested();
                bool approved = await LauncherAgentRuntimeHost.Current.RepairHost.ConfirmDownloadSearchAsync(token);
                if (!approved && work == null) return Stop("已保留本地检查结果，未联网或修改文件。");
                if (approved) {
                    token.ThrowIfCancellationRequested();
                    var online = ModDependencyAutoFill.BuildPlan(_mods, report, token);
                    var shown = Inspector.ProjectLaunchReport(report, token);
                    if (Inspector.CanOfferLaunchRepair(report, shown, online) && online.DisableOptions.Count == 0 &&
                        online.Restores.Count == 0 && online.Items.All(i => i.Replacement == null))
                        work = DescribePlan(online) ?? work;
                }
            }
            if (work == null || work.Edits.Count == 0)
                return Stop("没有证据充分的最小修复方案。请核对 latest.log 中要求的模组 ID、版本范围和加载器。");
            VerifyScope(work.Edits);
            string note = LauncherText.Get("确认后会创建环境还原点。可在本次对话中单独撤销列出的文件，其他配置和存档不受影响。");
            if (!SameFolder(game, version)) note += "\n" + LauncherText.Get("此实例使用共享游戏目录。使用该目录的其他实例也会看到这些模组变化。");
            return new Offer(evidence, note, work.Description, ct => ApplyAsync(work, stamp, ct));
        }, token);

        private void VerifyScope(IReadOnlyList<Edit> edits)
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var edit in edits) {
                string name = edit.Change.FileName;
                if (!Leaf(name) || !files.Add(name)) throw new IOException(LauncherText.Get("修复方案存在无效或重复文件，请重新检查。"));
                var path = Path.Combine(_mods, name);
                InstanceCloner.EnsureNoLinks(path);
                if (ResourceUpdateLocks.IsLocked(path))
                    throw new IOException(LauncherText.Format("模组已锁定，请先解锁：{0}", name));
            }
        }

        private static bool Leaf(string? file) =>
            !string.IsNullOrWhiteSpace(file) && Path.GetFileName(file) == file &&
            file.IndexOfAny(['/', '\\', ':']) < 0 &&
            (file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
             file.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase) ||
             file.EndsWith(".jar.old", StringComparison.OrdinalIgnoreCase));

        internal static Work? DescribePlan(Plan plan)
        {
            if (plan.Items.Count == 0 && plan.Enables.Count == 0) return null;
            if (plan.Items.Any(item => item.Replacement != null) || plan.Restores.Count > 0 || plan.DisableOptions.Count > 0)
                return null;
            var edits = new List<Edit>();
            var labels = new List<string>();
            foreach (var enable in plan.Enables) {
                if (!Under(plan.Root, enable.Source) || !Under(plan.Root, enable.Destination)) return null;
                string from = Path.GetFileName(enable.Source), to = Path.GetFileName(enable.Destination);
                if (!to.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || !Leaf(from)) return null;
                edits.Add(new(new(to, null, enable.Sha1), enable.Source));
                edits.Add(new(new(from, enable.Sha1, null)));
                labels.Add(LauncherText.Format("启用 {0} → {1}", from, to));
            }
            for (int i = 0; i < plan.Items.Count; i++) {
                var entry = plan.Items[i];
                string? file = entry.Version.FileName;
                var hash = entry.Version.Hash;
                if (!Leaf(file) || !file!.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
                    hash is not { Length: 40 } || !hash.All(Uri.IsHexDigit)) return null;
                edits.Add(new(new(file, null, hash), DownloadIndex: i));
                labels.Add(LauncherText.Format("下载 {0} · {1}", file, entry.Platform));
            }
            return new Work(plan, edits, labels);
        }

        private static bool Under(string root, string path) =>
            SameFolder(Path.GetDirectoryName(Path.GetFullPath(path))!, root);

        // Replacement is allowed only for one unambiguous local provider. Its disabled
        // successor must satisfy the exact range and the full simulated graph must pass.
        internal static Work? Replacement(Report report, string root, CancellationToken token)
        {
            if (report.PackOrigin?.IsPack == true || report.MetadataIncomplete) return null;
            var problems = report.Issues.Where(i => i.IsError).ToArray();
            if (problems.Length != 1 || problems[0].KindValue != ModDependencyIssueKind.VersionMismatch ||
                problems[0].Requirement is not { IsUnknown: false, KindValue: ModDependencyKind.Required } requirement ||
                Inspector.IsInternalLoaderId(requirement.Id) || requirement.Children.Count != 0) return null;
            var current = report.Mods.Where(m => m.Id == requirement.Id && !m.IsNested && !m.IsBuiltin && m.Enabled).ToList();
            if (current.Count != 1) return null;
            var old = current[0];
            var alternatives = report.Mods.Where(m => m.Id == requirement.Id && !m.IsNested && !m.IsBuiltin && !m.Enabled &&
                !m.IncompatibleLoader && m.RootPath.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase) &&
                Inspector.FileSatisfiesDependency(report, m.RootPath, requirement)).ToArray();
            if (alternatives.Length != 1 || !Under(root, old.RootPath) || !Under(root, alternatives[0].RootPath)) return null;
            string source = alternatives[0].RootPath;
            // A second primary mod in either archive would widen the proposed change.
            if (report.Mods.Any(m => !m.IsNested && !m.IsBuiltin && !m.IsMetadataOnly && m.Id != requirement.Id &&
                (Inspector.SameFilePath(m.RootPath, old.RootPath) || Inspector.SameFilePath(m.RootPath, source)))) return null;
            string target = Path.GetFileNameWithoutExtension(source);
            if (!Inspector.SameFilePath(Path.Combine(root, target), old.RootPath) && File.Exists(Path.Combine(root, target))) return null;
            var after = new Report { Context = report.Context, Builtins = report.Builtins };
            foreach (var item in report.Mods) {
                if (Inspector.SameFilePath(item.RootPath, old.RootPath)) continue;
                after.Mods.Add(item.CopyWithEnabled(item.Enabled || Inspector.SameFilePath(item.RootPath, source)));
            }
            Inspector.BuildReport(after, token);
            if (!Passed(after)) return null;
            string oldHash = Digest(old.RootPath, token), nextHash = Digest(source, token);
            if (oldHash == nextHash) return null;
            var edits = new List<Edit>();
            bool same = Inspector.SameFilePath(old.RootPath, Path.Combine(root, target));
            edits.Add(new(new(target, same ? oldHash : null, nextHash), source));
            edits.Add(new(new(Path.GetFileName(source), nextHash, null)));
            if (!same) edits.Add(new(new(Path.GetFileName(old.RootPath), oldHash, null)));
            return new Work(null, edits, [LauncherText.Format("用 {0} 替换 {1}，启用为 {2}", Path.GetFileName(source), Path.GetFileName(old.RootPath), target)]);
        }

        private static string Digest(string path, CancellationToken token) =>
            FileTaskProgress.Digest(path, token, null)?[5..] ?? throw new IOException(LauncherText.Get("文件已变化，请重新检查。"));

        internal static bool Passed(Report report) => !report.HasErrors && !report.MetadataIncomplete &&
            !report.Edges.Any(e => e.Evaluated && !e.ConditionBypassed && e.Requirement.KindValue == ModDependencyKind.Required &&
                e.StateValue != ModDependencyMatchState.Satisfied);

        private Task<Receipt> ApplyAsync(Work work, string stamp, CancellationToken token) => Task.Run(() => {
            Receipt? receipt = null;
            UnderLock(work.Edits, token, ct => {
                if (Stamp(Inspect(ct), ct) != stamp) throw Changed();
                using var cleanup = new TemporaryJournal();
                var journal = cleanup.Value = DependencyRepairJournal.Prepare(_mods, Path.Combine(ModBase.PathTemp, "AgentRepair"),
                    work.Edits.Select(e => e.Change).ToArray(), ct);
                string point = EnvironmentHistory.Service.CaptureAutomaticInstance(instance, LauncherText.Get("LivingAgent 修复模组依赖前"), ct);
                if (string.IsNullOrWhiteSpace(point))
                    throw new IOException(LauncherText.Get("未能创建还原点，未更改模组。"));

                void Commit(IReadOnlyList<string> downloads) {
                    CheckIdentity(true);
                    VerifyScope(work.Edits);
                    if (Stamp(Inspect(ct), ct) != stamp) throw Changed();
                    journal.VerifyBefore(ct);
                    var operations = new List<Tuple<string, string?, string?>>();
                    foreach (var edit in work.Edits) {
                        ct.ThrowIfCancellationRequested();
                        var change = edit.Change;
                        string? source = edit.DownloadIndex >= 0 ? downloads[edit.DownloadIndex] : edit.LocalSource;
                        if (source != null) {
                            InstanceCloner.EnsureNoLinks(source);
                            if (!StringComparer.OrdinalIgnoreCase.Equals(Digest(source, ct), change.AfterSha1))
                                throw Changed();
                        }
                        operations.Add(Tuple.Create(Path.Combine(_mods, change.FileName), source,
                            change.BeforeSha1 == null ? null : "sha1:" + change.BeforeSha1.ToLowerInvariant()));
                    }
                    Transaction(operations, ct);
                }
                if (work.Plan != null) ModDependencyAutoFill.Service.InstallReviewed(work.Plan, Commit, ct);
                else Commit([]);

                // The transaction has committed. Cancellation now must not discard undo.
                journal.Seal(CancellationToken.None);
                string? checkedStamp = null;
                string message;
                try {
                    var after = Inspect(CancellationToken.None);
                    if (Passed(after)) checkedStamp = Stamp(after, CancellationToken.None);
                    message = checkedStamp != null
                        ? LauncherText.Get("本地依赖复查通过。游戏尚未启动。")
                        : LauncherText.Get("文件已修改，但仍有未解决的依赖，未重新启动游戏。") + "\n" + Evidence(after);
                } catch (Exception error) {
                    Logger.Warn(error, "修复后依赖复查未完成", LogBehavior.None);
                    message = LauncherText.Get("文件已修改，复查未完成。可以撤销本次修复。");
                }
                message += "\n" + LauncherText.Format("还原点 {0}", point);
                receipt = new Receipt(checkedStamp != null, message,
                    undo => Task.Run(() => UnderLock(work.Edits, undo, t => journal.Undo(Transaction, t)), undo),
                    (session, retry) => RelaunchAsync(session, journal, checkedStamp!, retry), journal);
                cleanup.Value = null;
            });
            return receipt ?? throw new InvalidOperationException();
        }, token);

        private sealed class TemporaryJournal : IDisposable {
            internal DependencyRepairJournal? Value;
            public void Dispose() => Value?.Dispose();
        }

        private void UnderLock(IReadOnlyList<Edit> edits, CancellationToken token, Action<CancellationToken> action)
        {
            token.ThrowIfCancellationRequested();
            CheckIdentity(true);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var writer = PackGuard.TrackWriter(PackFeature.Mods, cancel.Cancel);
            Inspector.WithUpdateLock(instance, () => {
                CheckIdentity(true);
                CheckGameSessions();
                VerifyScope(edits);
                action(cancel.Token);
            });
            LauncherAgentRuntimeHost.Current.RepairHost.RefreshWarnings();
        }

        private static IOException Changed() => new(LauncherText.Get("实例或模组文件已变化，请重新生成修复方案。"));

        private void Transaction(List<Tuple<string, string?, string?>> operations, CancellationToken token)
        {
            void Validate(int _) {
                CheckIdentity(true);
                foreach (var op in operations)
                    if (!Under(_mods, op.Item1) || ResourceUpdateLocks.IsLocked(op.Item1)) throw Changed();
            }
            CheckGameSessions();
            ModpackUpdate.ApplyTransaction(game, version, operations!, token, Validate);
        }

        private async Task<bool> RelaunchAsync(Session session, DependencyRepairJournal journal, string expected, CancellationToken token)
        {
            await Task.Run(() => {
                CheckIdentity(true);
                CheckGameSessions();
                journal.VerifyAfter(token);
                var report = Inspect(token);
                if (!Passed(report) || Stamp(report, token) != expected) throw Changed();
            }, token);
            return await LauncherAgentRuntimeHost.Current.RepairHost.RelaunchAsync(session, version, game, token);
        }
    }

    // A repair holds the original instance identity and undo journal, never the original window.
    // Only the active factory may prompt, validate the current selection or start a new game.
    internal sealed class LocalHost : ILauncherRepairHost
    {
        public void RequireWritable(string version, string game, string name)
        {
            if (ModMinecraft.McInstanceSelected is not { } selected ||
                !Target.SameFolder(selected.PathVersion, version) || !Target.SameFolder(selected.PathIndie, game))
                throw new IOException(LauncherText.Format("请先切回出错的实例「{0}」，没有修改其他实例。", name));
            if (ModWatcher.IsGameActive || ModWatcher.HasRunningMinecraft || MmcLaunch.HasActiveSessions ||
                LauncherApplicationServices.IsLaunchActive() || EnvironmentHistoryUi.IsBusy || BackupStorage.IsChanging)
                throw new IOException(LauncherText.Get("游戏、启动或备份任务正在运行，请结束后再操作。"));
            if (PackGuard.Locked(PackFeature.Mods)) throw new IOException(PackGuard.Reason(PackFeature.Mods));
        }

        public async Task<bool> ConfirmDownloadSearchAsync(CancellationToken token)
        {
            var service = LauncherAgentRuntimeHost.Current;
            using var prompt = service.Conversation.BeginInteraction();
            return await Application.Current.Dispatcher.InvokeAsync(() => !token.IsCancellationRequested &&
                ReferenceEquals(service.RepairHost, this) && AgentUi.HasModalHost &&
                AgentUi.MyMsgBox(LauncherText.Get("仍有必需前置无法在本地解决。是否向下载平台提交模组文件指纹，查询兼容版本？不会发送崩溃报告或下载文件。"),
                    LauncherText.Get("查询缺少的前置"), LauncherText.Get("联网查询"), LauncherText.Get("取消")) == 1);
        }

        public void RefreshWarnings() => ModBase.RunInUi(() => ModMain.FrmInstanceMod?.ApplyLoaderWarnings());

        public async Task<bool> RelaunchAsync(ITrackedLauncherRepair session, string version, string game, CancellationToken token)
        {
            var dispatcher = Application.Current.Dispatcher;
            ModLaunch.McLaunchOptions? options = null;
            var attempt = new Attempt(session, session.Snapshot.PlanId!, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            try {
                if (!await dispatcher.InvokeAsync(() => {
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(LauncherAgentRuntimeHost.Current.RepairHost, this) ||
                        ModMinecraft.McInstanceSelected is not { } selected) return false;
                    new Target(selected, version, game).CheckIdentity(true);
                    options = new ModLaunch.McLaunchOptions { Instance = selected, KeepLauncherVisible = true };
                    Launches.Add(options, attempt);
                    return LauncherApplicationServices.Launch.Start(options);
                })) return false;
                // Launch.Start only accepts the request. StoreProcess confirms the exact
                // JVM created by these options. Another launch must never satisfy this wait.
                while (!attempt.Started.Task.IsCompleted) {
                    await Task.Delay(250, token).ConfigureAwait(false);
                    if (!await dispatcher.InvokeAsync(() => ReferenceEquals(ModLaunch.CurrentLaunchOptions, options) &&
                        LauncherApplicationServices.IsLaunchActive())) break;
                }
                return attempt.Started.Task.IsCompletedSuccessfully;
            } finally { if (options != null) Launches.Remove(options); }
        }
    }
}
