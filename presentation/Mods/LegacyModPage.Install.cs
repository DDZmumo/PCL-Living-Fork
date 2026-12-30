// Local file installation extracted from LegacyModPage.cs.
// LF PageInstanceMod.xaml.vb and original PCL baseline, under the repository LICENCE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MeloongCore;
using PCLCS;

namespace PCLLF.Presentation.Mods;

public sealed partial class LegacyModPage<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> {
    public void InstallClick() {
        if (host.ConfirmMode(LauncherText.Get("从文件安装 Mod"))) Install(host, host.SelectInstallFiles(), true);
    }

    public static bool Install(LegacyModPageHost<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> host,
        IEnumerable<string> files, bool modeConfirmed) {
        string[] paths = files.ToArray();
        if (paths.Length == 0 || paths.Any(path => PathUtils.GetExtension(path) is not ("jar" or "litemod" or "disabled" or "old")))
            return false;
        // Explorer already runs on a worker. The picker runs on the UI thread.
        int caller = Environment.CurrentManagedThreadId;
        bool needsWorker = false;
        (TInstance Instance, string GameFolder, string Name)? installation = null;
        host.DispatchWait(() => {
            needsWorker = caller == Environment.CurrentManagedThreadId;
            if (!AllowModWrite(host) || (!modeConfirmed && !host.ConfirmMode(LauncherText.Get("安装 Mod")))) return;
            TInstance? instance = CurrentInstance();
            if (instance is null || !host.Modable(instance)) {
                host.Hint(LauncherText.Get("若要安装 Mod，请先选择一个可以安装 Mod 的版本！"), 0, true);
                return;
            }
            string gameFolder = host.GameFolder(instance), name = host.InstanceName(instance);
            if (!host.IsModPage() && host.Message(LauncherText.Format(paths.Length == 1 ?
                "是否要将这个文件作为 Mod 安装到 {0}？" : "是否要将这些文件作为 Mod 安装到 {0}？", name),
                LauncherText.Get("Mod 安装确认"), "确定", "取消", false) != 1) return;
            installation = (instance, gameFolder, name);
        });
        if (installation is { } accepted) {
            if (needsWorker) host.Background(() => CopyMods(accepted), "Install Local Mods", ThreadPriority.Normal);
            else CopyMods(accepted);
        }
        return true;

        TInstance? CurrentInstance() => host.IsInstanceSelect() ? null : host.IsInstanceSetup() ? host.Instance() : host.GlobalInstance();

        void CopyMods((TInstance Instance, string GameFolder, string Name) target) {
            try {
                using var cancellation = new CancellationTokenSource();
                using var writer = PackGuard.TrackWriter(PackFeature.Mods, cancellation.Cancel);
                if (!Directory.Exists(target.GameFolder)) {
                    EnsureCurrent();
                    host.EnsureModGameFolder(target.Instance, target.GameFolder);
                }
                string[]? installed = LocalModInstall.Install(target.GameFolder, paths, ConfirmOverwrite, WithWriteLock,
                    backup => FileUtils.Delete(backup, true), cancellation.Token);
                if (installed is null) return;
                host.Dispatch(() => {
                    if (installed.Length == 0) {
                        host.Hint(LauncherText.Get("所选文件已在此实例的 Mod 文件夹中。"), 0, true);
                        return;
                    }
                    host.Hint(installed.Length == 1 ? LauncherText.Format("已安装 {0}！", installed[0]) :
                        LauncherText.Format("已安装 {0} 个 Mod！", installed.Length), 2, true);
                    RefreshCurrent();
                });
            } catch (OperationCanceledException) {
                host.Dispatch(() => host.Hint(LauncherText.Get("已取消安装 Mod。"), 0, true));
            } catch (AggregateException error) {
                // The logger treats a nested cancellation as a silent cancel, even when
                // rollback failed. Always show the recovery path after releasing the locks.
                Logger.Error(error.ToString(), LogBehavior.None);
                host.Dispatch(() => {
                    RefreshCurrent();
                    host.Message(error.Message, LauncherText.Get("Mod 安装未完成"), "确定", "", true);
                });
            } catch (Exception error) {
                host.Dispatch(() => Logger.Error(error, LauncherText.Get("复制 Mod 文件失败"), LogBehavior.Alert));
            }

            void RefreshCurrent() {
                if (!host.IsModPage() || !ReferenceEquals(host.Instance(), target.Instance)) return;
                try {
                    if (PathUtils.IsSame(host.GameFolder(target.Instance), target.GameFolder))
                        host.ForceFolderLoader(Path.Combine(target.GameFolder, "mods") + Path.DirectorySeparatorChar);
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                    Logger.Warn(error, "安装后无法重新读取 Mod 目录", LogBehavior.None);
                }
            }

            bool ConfirmOverwrite(IReadOnlyList<string> names) {
                bool confirmed = false;
                string listed = string.Join("\r\n", names.Take(10));
                if (names.Count > 10) listed += "\r\n" + LauncherText.Format("……共 {0} 个文件", names.Count);
                host.DispatchWait(() => confirmed = host.Message(LauncherText.Format("是否覆盖 {0} 中的以下同名 Mod？\r\n\r\n{1}", target.Name, listed),
                    LauncherText.Get("Mod 覆盖确认"), LauncherText.Get("覆盖"), "取消", true) == 1);
                return confirmed;
            }

            void EnsureCurrent() {
                // Never wait on the dispatcher while holding either file lease.
                bool current = false;
                host.DispatchWait(() => current = ReferenceEquals(CurrentInstance(), target.Instance) &&
                    host.Modable(target.Instance) && PathUtils.IsSame(host.GameFolder(target.Instance), target.GameFolder));
                if (!current) throw new OperationCanceledException();
                if (host.AnyLocked()) throw new IOException(LauncherText.Get("文件任务进行中，请稍后再修改 Mod。"));
            }

            void WithWriteLock(Action commit) {
                EnsureCurrent();
                host.WithModWriteLock(target.Instance, () => {
                    if (!PathUtils.IsSame(host.GameFolder(target.Instance), target.GameFolder)) throw new OperationCanceledException();
                    commit();
                });
            }
        }
    }
}
