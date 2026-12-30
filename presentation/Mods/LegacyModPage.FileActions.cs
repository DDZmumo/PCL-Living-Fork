// Enable, disable and remove actions extracted from LegacyModPage.cs.
// LF PageInstanceMod.xaml.vb and original PCL baseline, under the repository LICENCE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using MeloongCore;
using PCLCS;

namespace PCLLF.Presentation.Mods;

public sealed partial class LegacyModPage<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact>
    where TMod : LocalResourceFileData<TProject,TVersion> where TProject : ResourceProjectModelData where TVersion : ResourceVersionModelData
    where TItem : FrameworkElement where TInstance : class where TDownload : class where TButton : FrameworkElement where TImpact : ModDependencyImpactItemData {
    private static bool AllowModWrite(LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host) {
        if (PackGuard.Locked(PackFeature.Mods)) {
            host.Hint(PackGuard.Reason(PackFeature.Mods), 1, true);
            return false;
        }
        if (!host.AnyLocked()) return true;
        host.Hint(LauncherText.Get("文件任务进行中，请稍后再修改 Mod。"), 1, true);
        return false;
    }

    private CancellationTokenSource? pendingFileAction;
    private int fileActionGeneration;

    private void CancelPendingFileAction() {
        fileActionGeneration++;
        pendingFileAction?.Cancel();
    }

    public void SelectED(bool enable) => ChangeSelected(enable ? LocalModAction.Enable : LocalModAction.Disable);

    public void ToggleItem(TItem item) {
        var entry = host.Entry(item);
        ChangeFiles([entry], entry.IsEnabled ? LocalModAction.Disable : LocalModAction.Enable);
    }

    private LocalModAction DeleteAction() => host.ShiftDown() ? LocalModAction.DeletePermanently : LocalModAction.Recycle;
    public void DeleteSelected() => ChangeSelected(DeleteAction());
    public void DeleteItem(TItem item) => ChangeFiles([host.Entry(item)], DeleteAction());

    private void ChangeSelected(LocalModAction action) {
        var selected = host.Selected().ToHashSet(StringComparer.OrdinalIgnoreCase);
        ChangeFiles((host.Output() ?? []).Where(mod => selected.Contains(mod.StorageKey)), action, selected);
    }

    private void ChangeFiles(IEnumerable<TMod> mods, LocalModAction action, HashSet<string>? batch = null) {
        if (pendingFileAction is not null) {
            host.Hint(LauncherText.Get("正在修改 Mod 文件，请稍候。"), 0, true);
            return;
        }
        if (!host.IsCurrentPage() || host.Instance() is not { } instance || host.Output() is not { } output ||
            !AllowModWrite(host)) return;
        // Freeze names and row identity on the dispatcher. No enumeration, hashing or moving of files here.
        var entries = new Dictionary<string, TMod>(StringComparer.OrdinalIgnoreCase);
        foreach (TMod mod in output) entries.TryAdd(mod.StorageKey, mod);
        bool remove = action is LocalModAction.Recycle or LocalModAction.DeletePermanently;
        bool enable = action == LocalModAction.Enable;
        string operation = remove ? "删除" : enable ? "启用" : "禁用";
        string[] paths = mods.Where(mod => (remove || mod.IsEnabled != enable) &&
                entries.TryGetValue(mod.StorageKey, out var entry) && ReferenceEquals(entry, mod))
            .Select(mod => mod.StorageKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) return;
        string folder;
        try { folder = host.GameFolder(instance); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            host.Hint(error.Message, 1, true);
            return;
        }
        int generation = fileActionGeneration;
        if (Interlocked.CompareExchange(ref dependencyChecking, 1, 0) != 0) {
            host.Hint(LauncherText.Get("正在检查模组依赖，请稍候。"), 0, true);
            return;
        }
        var cancellation = pendingFileAction = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        bool SamePage() => generation == fileActionGeneration && host.IsCurrentPage() &&
            ReferenceEquals(host.Instance(), instance) && PathUtils.IsSame(host.GameFolder(instance), folder);
        bool CurrentSnapshot() => SamePage() && ReferenceEquals(host.Output(), output);
        void Finish() {
            pendingFileAction = null;
            cancellation.Dispose();
            Interlocked.Exchange(ref dependencyChecking, 0);
        }

        try {
            if (!host.ConfirmMode(LauncherText.Get(operation + " Mod")) || !CurrentSnapshot()) {
                Finish();
                return;
            }
            host.Hint(LauncherText.Get(enable ? "正在启用 Mod……" : "正在检查本地模组依赖影响……"), 0, true);
            var writer = PackGuard.TrackWriter(PackFeature.Mods, cancellation.Cancel);
            try { host.Background(() => Run(writer), "Change Local Mods", ThreadPriority.Normal); }
            catch { writer.Dispose(); throw; }
        } catch (Exception error) {
            Finish();
            host.Hint(error.Message, 1, true);
        }

        void Run(IDisposable writer) {
            LocalModFileBatch? plan = null;
            string? failure = null;
            try {
                using (writer) {
                    plan = new LocalModFileBatch(folder, paths, action, token);
                    string[] sources = plan.Sources;
                    if (sources.Length == 0) return;
                    var stamp = enable ? null : new LocalModDependencySnapshot(folder, host.GameVersion(instance), token);
                    List<TImpact>? impacts = enable ? null : host.InspectImpacts(instance, sources);
                    string? caption = impacts is { Count: > 0 } ? string.Join("\r\n",
                        impacts.Select(item => item.Name + "：" + string.Join("；", item.Reasons))) : null;
                    token.ThrowIfCancellationRequested();
                    bool approved = false;
                    // A confirmation may pump WPF messages. Never enter it with a file lease held.
                    host.DispatchWait(() => {
                        if (!CurrentSnapshot() || token.IsCancellationRequested || !AllowModWrite(host)) return;
                        if (!enable) ApplyLoaderWarnings();
                        if (caption is not null && host.ImpactConfirm(caption, operation, impacts!) != 1) return;
                        approved = CurrentSnapshot() && !token.IsCancellationRequested && AllowModWrite(host);
                    });
                    if (!approved) return;
                    token.ThrowIfCancellationRequested();
                    host.WithModWriteLock(instance, () => plan.Commit(() => {
                        if (!PathUtils.IsSame(folder, host.GameFolder(instance)) ||
                            stamp is not null && !stamp.Matches(folder, host.GameVersion(instance), token))
                            throw new IOException(LauncherText.Get("Mod 列表已变化，请重新执行操作以检查依赖。"));
                    }, token));
                }
            } catch (OperationCanceledException) {
                failure = LauncherText.Get("已取消修改 Mod 文件。");
            } catch (Exception error) {
                Logger.Warn(error, "修改 Mod 文件失败");
                failure = error.Message;
            } finally {
                host.Dispatch(() => {
                    try {
                        if (!SamePage()) return;
                        if (!ReferenceEquals(host.Output(), output)) {
                            if (plan?.Changed == true) host.LoaderRun(1);
                            return;
                        }
                        if (plan is not null) {
                            if (remove) ApplyRemoval(plan, output);
                            else ApplyModState(plan, output, entries, paths, batch);
                        }
                        if ((failure ?? plan?.Failure) is { } message) host.Hint(message, 1, true);
                    } catch (Exception error) {
                        Logger.Warn(error, "刷新 Mod 状态失败");
                        host.LoaderRun(1);
                    } finally { Finish(); }
                });
            }
        }
    }

    private void ApplyRemoval(LocalModFileBatch plan, List<TMod> output) {
        if (plan.Removed.Count > 0) {
            // Only the exact files successfully removed leave the list and selection.
            // A failed item must remain selected even when another variant shared its enabled name.
            var removed = plan.Removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
            output.RemoveAll(mod => removed.Contains(mod.StorageKey));
            host.Selected().RemoveAll(removed.Contains);
            var items = host.Items();
            foreach (string path in removed) items.TryRemove(path, out _);
            searchResult = null;
            RefreshToggledMods([]);
            host.Hint(removed.Count == 1 ? LauncherText.Format("已删除 {0}！", Path.GetFileName(plan.Removed[0])) :
                LauncherText.Format("已删除 {0} 个文件！", removed.Count), 2, true);
        }
        if (plan.NeedsRescan) host.LoaderRun(1);
        else if (plan.Changed) host.LoaderRun(2);
    }

    private void ApplyModState(LocalModFileBatch plan, List<TMod> output, Dictionary<string, TMod> entries,
        string[] paths, HashSet<string>? batch) {
        var replacements = new Dictionary<string, TMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in plan.Applied) {
            TMod replacement = change.Merged && entries.TryGetValue(change.Target, out var existing)
                ? existing : MovedEntry(entries[change.Source], change.Target);
            entries[change.Target] = replacement;
            replacements[change.Source] = replacements[change.Target] = replacement;
        }
        if (replacements.Count > 0) {
            ReplaceMovedMods(output, replacements);
            foreach (string source in paths) {
                if (replacements.ContainsKey(source)) host.Items().TryRemove(source, out _);
                else batch?.Remove(source);
            }
            // Keep canceled and failed items selected for retry. A single row action follows the new path.
            if (batch is not null) {
                host.Selected().RemoveAll(batch.Contains);
            } else {
                host.SetSelected(host.Selected().Select(key => replacements.TryGetValue(key, out var mod) ? mod.StorageKey : key)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            }
            searchResult = null;
            RefreshToggledMods(replacements.Values.DistinctBy(mod => mod.StorageKey, StringComparer.OrdinalIgnoreCase));
        }
        // Force a read only for an external change. ReloadModList would reset classic search and filters.
        if (plan.NeedsRescan || plan.Conflicts.Any(change => !entries.ContainsKey(change.Target))) host.LoaderRun(1);
        else if (replacements.Count > 0) host.LoaderRun(2);
        if (plan.Conflicts.Count > 0) {
            string names = string.Join("\r\n", plan.Conflicts.Take(10).Select(change =>
                $" - {Path.GetFileName(change.Source)} / {Path.GetFileName(change.Target)}"));
            if (plan.Conflicts.Count > 10) names += "\r\n" + LauncherText.Format("……共 {0} 组", plan.Conflicts.Count);
            host.Message(LauncherText.Format("以下 Mod 同时存在启用和禁用的文件，且内容不同：\r\n{0}\r\n\r\n请先手动删除或重命名其中一个文件，再切换状态。", names),
                LauncherText.Get("存在文件冲突"), "确定", "", false);
        }
    }

    private TMod MovedEntry(TMod mod, string target) {
        TMod replacement = host.NewMod(target);
        replacement.CopyMetadataFrom(mod);
        return replacement;
    }

    private static void ReplaceMovedMods(List<TMod> output, Dictionary<string, TMod> replacements) {
        // Compact once, even when .old and .disabled converge on the same existing row.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int write = 0;
        for (int i = 0; i < output.Count; i++) {
            var mod = output[i];
            if (replacements.TryGetValue(mod.StorageKey, out var replacement)) {
                if (!seen.Add(replacement.StorageKey)) continue;
                mod = replacement;
            }
            if (!ReferenceEquals(output[write], mod)) output[write] = mod;
            write++;
        }
        output.RemoveRange(write, output.Count - write);
    }
}
