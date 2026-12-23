// SPDX-License-Identifier: MPL-2.0
using System.Windows;

namespace PCLCS;

// The two shells share the persisted policy, while UI handles stay local to their controller.
public sealed partial class ModpackModeController<TPage, TFolder, TInstance> {
    private readonly object policyLock = new();
    private string? loadedPath, loadedJson;
    private bool reportedReadError;
    private ModpackPolicy? loaded;
    public bool Enabled => !host.Session.TemporarilyUnlocked && CanEnable && host.Setting(SettingKey);
    public ModpackPolicy? Policy {
        get {
            if (!Enabled) return null;
            string path = ModpackPolicy.PathIn(host.BaseFolder());
            lock (policyLock) {
                // Compare the file itself, including replacements that preserve length and timestamp.
                // Only reuse a parsed policy while its source still matches.
                string? json = null;
                try {
                    if (File.Exists(path)) json = File.ReadAllText(path);
                    if (path == loadedPath && json == loadedJson && (!reportedReadError || json is not null)) return loaded;
                    loaded = json is null ? null : ModpackPolicy.Parse(json);
                    loadedPath = path;
                    loadedJson = json;
                    reportedReadError = false;
                } catch (Exception error) {
                    loaded = null;
                    if (reportedReadError && loadedPath == path && loadedJson == json) return null;
                    loadedPath = path;
                    loadedJson = json;
                    reportedReadError = true;
                    Logger.Warn(error, "读取整合包限制失败");
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        Message("无法读取 PCL\\ModpackPolicy.json，已沿用旧版整合包限制。仍可在设置中关闭整合包模式。", "整合包配置无效")));
                }
                return loaded;
            }
        }
    }
    private bool Restricted(PackFeature feature) => Enabled && (Policy?.Locked(feature) ?? true);
    private bool HideModDownload => Restricted(PackFeature.Mods);

    public int NormalizeSetupPage(int page) {
        var routes = host.Routes;
        if (!Enabled || page == routes.SetupLaunch || page == routes.SetupSystem ||
            page == routes.Java || page == routes.Personal || page == routes.LauncherUpdate ||
            (page == routes.SetupUi && Policy is not null)) return page;
        return routes.SetupSystem;
    }
    public bool BlocksPage(int page) =>
        page == host.Routes.Download && (Restricted(PackFeature.Download) || Policy?.FirstDownloadRoute() == -1) ||
        page == host.Routes.Other && Restricted(PackFeature.Other) ||
        page == host.Routes.Link && Restricted(PackFeature.Link) ||
        page == host.Routes.Favorites && Restricted(PackFeature.Favorites);

    // Both shells persist the same download page IDs. Hiding the navigation tab does
    // not remove context actions for individually allowed installs.
    public bool BlocksRoute(int page, int subPage) {
        // Legacy packs have no separate navigation and action rules.
        if (Policy is not { } policy) return BlocksPage(page);
        if (page != host.Routes.Download) return false;
        return subPage == -1 ? policy.FirstDownloadRoute() < 0 : !policy.AllowsDownload(subPage);
    }

    public void ConfirmUnlock(bool remember) {
        if (!Enabled) return;
        if (remember) host.SetSetting(SettingKey, false);
        else {
            host.Session.TemporarilyUnlocked = true;
            OnChanged(false);
        }
    }

    public void Toggle(Func<bool> readChecked, Action<bool> writeChecked, bool user) {
        if (!user) return;
        if (readChecked() && !CanEnable) {
            writeChecked(false);
            Message("只有导出并附带 PCL Living Fork 启动器的整合包才能开启此模式。\r\n\r\n当前目录的 PCL\\Setup.ini 中没有整合包导出标记。请先导出整合包，再运行解压后的启动器。", "无法开启整合包模式");
            return;
        }
        // Only the inline risk confirmation may disable an active policy.
        if (readChecked() && !Enabled &&
            Message("要为此启动器中的所有实例重新开启限制吗？已经完成的修改会保留。", "开启整合包模式", "开启", "取消", true) == 1) {
            lock (host.Session) {
                host.Session.TemporarilyUnlocked = false;
                if (host.Setting(SettingKey)) OnChanged(true);
                else host.SetSetting(SettingKey, true);
            }
            PackGuard.CancelRestrictedWriters();
        }
        writeChecked(Enabled);
    }

    public int NormalizeInstancePage(int page) {
        if (page == host.Routes.InstanceBackups) return host.Routes.InstanceSaves;
        bool isMmc = host.Instance().IsMmcContext?.Invoke() == true;
        if (Policy is { } policy) {
            if (page == host.Routes.InstanceExport && policy.Locked(PackFeature.Export) ||
                page == host.Routes.Clone && policy.Locked(PackFeature.Clone) ||
                page == host.Routes.Update && policy.Locked(PackFeature.OnlineUpdate) && policy.Locked(PackFeature.LocalUpdate))
                return host.Routes.InstanceOverall;
            return page;
        }
        return !isMmc && Enabled && page == host.Routes.InstanceExport ? host.Routes.InstanceOverall : page;
    }
    public bool CanChangeMinecraft(string? current, string? requested) => !Restricted(PackFeature.Minecraft) || (!string.IsNullOrWhiteSpace(current) && string.Equals(current, requested, StringComparison.Ordinal));
    public bool ConfirmModAction(string actionName, Func<string, bool>? confirm = null) {
        if (!Enabled) return true;
        if (Policy is { } policy) {
            if (policy.Locked(PackFeature.Mods)) {
                Message("模组为只读。请先前往 设置 → 启动器 解除限制。", "整合包模式");
                return false;
            }
            if (policy[PackFeature.Mods] == PackAccess.Allow) return true;
        }
        if (confirm is not null) return confirm(actionName);
        string detail = "修改整合包的 Mod 可能导致依赖缺失、版本不兼容或整合包无法启动。操作前建议备份存档，并确认整合包允许这项改动。";
        if (actionName.Contains("删除")) detail += "\r\n按住 Shift 删除会永久移除文件。";
        return Message("即将" + actionName + "。\r\n\r\n" + detail, "整合包 Mod 操作警告", "继续", "取消", true) == 1;
    }
}
