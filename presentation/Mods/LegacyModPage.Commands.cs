// Shared behavior of the two LF PageInstanceMod.xaml.vb adapters.
// Original PCL baseline 5ef81e490ae46b1100d61e33d0183094c7a80ca8, under the repository LICENCE.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MeloongCore;
using PCLCS;

namespace PCLLF.Presentation.Mods;

public sealed partial class LegacyModPage<TMod,TProject,TVersion,TItem,TInstance,TDownload,TButton,TImpact> {
    public void ApplyLoaderWarnings() {
        if (host.Instance() is not { } target) return;
        foreach (TItem item in host.Items().Values) host.RefreshLoaderWarning(item, target);
    }
    public void RebuildDependencyIndex() {
        if (host.Instance() is not { } target) return;
        if (Interlocked.CompareExchange(ref dependencyChecking, 1, 0) != 0) {
            host.Hint(LauncherText.Get("正在检查模组依赖，请稍候。"), 0, true);
            return;
        }
        void Finish() {
            Interlocked.Exchange(ref dependencyChecking, 0);
            view.EnableIndex(true);
            view.IndexText(LauncherText.Get("更新依赖索引"));
        }
        try {
            view.EnableIndex(false);
            view.IndexText(LauncherText.Get("正在更新索引"));
            host.Hint(LauncherText.Get("正在更新依赖索引并获取模组依赖声明……"), 0, true);
            host.Background(Work, "Rebuild Mod Dependency Index", ThreadPriority.BelowNormal);
        } catch (Exception error) {
            Finish();
            Logger.Error(error, LauncherText.Get("更新模组依赖树索引失败"), LogBehavior.Toast);
        }

        void Work() {
            try {
                host.ResetIndexLookups();
                var report = host.RebuildIndex(target, (done, total) => {
                    if (done % 10 != 0 && done != total) return;
                    host.Dispatch(() => view.IndexText(done == total ? LauncherText.Get("正在获取声明") :
                        LauncherText.Format("读取声明 {0}/{1}", done, total)));
                });
                host.Dispatch(() => {
                    if (ReferenceEquals(host.Instance(), target)) ApplyLoaderWarnings();
                    if (report.IndexReadFailed())
                        host.Hint(LauncherText.Get("部分模组暂时无法读取，请解除文件占用后重新更新索引。"), 1, true);
                    else if (!report.IndexPersisted())
                        host.Hint(LauncherText.Get("依赖索引已更新，但未能保存到磁盘。"), 1, true);
                    else if (report.OnlineIncomplete())
                        host.Hint(LauncherText.Get("依赖索引已更新，部分平台声明未能获取；已保留本地声明。"), 0, true);
                    else host.Hint(LauncherText.Get("模组依赖索引与声明已更新。"), 2, true);
                });
            } catch (Exception error) {
                Logger.Error(error, LauncherText.Get("更新模组依赖树索引失败"), LogBehavior.Toast);
            } finally { host.Dispatch(Finish); }
        }
    }

    public void ShowDependencyDetails(TMod? entry) {
        if (host.Instance() is not { } target || entry is null) return;
        host.Hint(LauncherText.Get("正在读取模组依赖关系……"), 0, true);
        host.Background(() => {
            try {
                var result = host.InspectDetails(target, entry);
                host.Dispatch(() => {
                    if (!ReferenceEquals(host.Instance(), target)) return;
                    ApplyLoaderWarnings();
                    string title = LauncherText.Get("模组依赖关系");
                    if (result.HasMod()) host.ContentMessage(result.Caption, title, result.CreateView);
                    else host.Message(result.Caption, title, "确定", "", false);
                });
            } catch (Exception error) {
                Logger.Error(error, LauncherText.Get("读取模组依赖关系失败"), LogBehavior.Toast);
            }
        }, "Mod Dependency Details", ThreadPriority.Normal);
    }

    // The classic list wires events here. The paged list already bound them when
    // it created the row, before the hover buttons were needed.
    partial void PrepareRowActions(TItem item);
    public void ItemContent(TItem item) {
        PrepareRowActions(item);
        bool enabled = host.Entry(item).IsEnabled;
        var info = host.CreateButton(1, host.InfoLogo(), LauncherText.Get("详情"), item, Info);
        var dependencies = host.CreateButton(1, host.ListLogo(), LauncherText.Get("查看模组依赖关系"), null,
            _ => ShowDependencyDetails(host.Entry(item)));
        var open = host.CreateButton(1.05, host.OpenLogo(), LauncherText.Get("打开文件位置"), item, OpenSender);
        var toggle = host.CreateButton(1, enabled ? host.StopLogo() : host.CheckLogo(),
            LauncherText.Get(enabled ? "禁用" : "启用"), item, sender => ToggleItem(host.ResolveItem(sender)));
        var delete = host.CreateButton(1, host.DeleteLogo(), LauncherText.Get("删除"), item, sender => DeleteItem(host.ResolveItem(sender)));
        host.SetButtons(item, [info, dependencies, open, toggle, delete]);
    }

    public bool RunLoader(int type) => host.LoaderRun(type);
    public void OpenFolder() {
        if (host.Instance() is not { } target) return;
        try {
            string path = Path.Combine(host.GameFolder(target), "mods") + Path.DirectorySeparatorChar;
            DirectoryUtils.Create(path);
            host.Explorer(path);
        } catch (Exception error) { Logger.Error(error, LauncherText.Get("打开 Mods 文件夹失败"), LogBehavior.Alert); }
    }

    public void OpenSender(object sender) {
        try { Open(host.ResolveItem(sender)); }
        catch (Exception error) { Logger.Error(error, LauncherText.Get("打开 Mod 文件位置失败")); }
    }

    public void Open(TItem item) {
        try { host.Explorer(host.Entry(item).File.FullName); }
        catch (Exception error) { Logger.Error(error, LauncherText.Get("打开 Mod 文件位置失败")); }
    }

    public void Info(object sender) {
        try {
            TMod mod = host.Entry(host.ResolveItem(sender));
            if (mod.Project is { } project) { host.NavigateDetails(project); return; }
            var lines = new List<string>(3);
            if (mod.Description is not null) lines.Add(mod.Description + "\r\n");
            lines.Add(LauncherText.Format("文件：{0}（{1}）", mod.File.Name, host.FormatSize(mod.File.Length)));
            if (mod.Version is not null) lines.Add(LauncherText.Format("版本：{0}", mod.Version));
            if (host.Message(string.Join("\r\n", lines), mod.Display, LauncherText.Get("百科搜索"),
                LauncherText.Get("返回"), false) == 1)
                host.Website("https://www.mcmod.cn/s?key=" + WikiQuery(mod.Display) + "&site=all&filter=0");
        } catch (Exception error) { Logger.Error(error, LauncherText.Get("获取 Mod 详情失败")); }
    }

    private static string WikiQuery(string display) {
        var search = new StringBuilder(display.Length);
        bool separate = false;
        for (int i = 0; i < display.Length; i++) {
            char current = display[i];
            if (current is ' ' or '+') { separate = search.Length > 0; continue; }
            if (separate || (i > 0 && char.ToLowerInvariant(display[i - 1]) == display[i - 1] &&
                char.ToLowerInvariant(current) != current)) search.Append(' ');
            search.Append(current);
            separate = false;
        }
        string query = search.Replace("pti Fine", "ptiFine").ToString();
        return Uri.EscapeDataString(query).Replace("%20", "+", StringComparison.Ordinal);
    }
}
