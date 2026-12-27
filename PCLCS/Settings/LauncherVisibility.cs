// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;

namespace PCLCS;

/// <summary>Shared visibility preferences. Route numbers follow the two shells' PageSubType values.</summary>
public static class LauncherVisibility {
    public sealed record Option(string Key, string Label, int Route = -1, string? Hint = null);
    public static IReadOnlyList<Option> Main { get; } = [
        new("UiHiddenPageDownload", "下载"), new("UiHiddenPageFavorites", "收藏"),
        new("UiHiddenPageLink", "联机"), new("UiHiddenPageSetup", "设置"), new("UiHiddenPageOther", "更多")
    ];
    public static IReadOnlyList<Option> Setup { get; } = [
        new("UiHiddenSetupLaunch", "启动选项", 0), new("UiHiddenSetupJava", "Java", 6),
        new("UiHiddenSetupPersonal", "游戏设置同步", 5), new("UiHiddenSetupDownload", "下载与资源", 7),
        new("UiHiddenSetupBackup", "备份与还原", 8), new("UiHiddenSetupUi", "个性化", 2),
        new("UiHiddenSetupSystem", "通用", 3), new("UiHiddenSetupLanguage", "语言", 10),
        new("UiHiddenSetupExperiments", "实验功能", 9), new("UiHiddenSetupUpdate", "更新", 4)
    ];
    public static IReadOnlyList<Option> More { get; } = [
        new("UiHiddenOtherAgent", "LivingAgent", 5), new("UiHiddenOtherSchematics", "投影管理", 3),
        new("UiHiddenOtherWorldExplorer", "种子探索器", 6), new("UiHiddenOtherTest", "工具百宝箱", 2),
        new("UiHiddenOtherHelp", "帮助", 0), new("UiHiddenOtherLogs", "日志", 4),
        new("UiHiddenOtherLinks", "友情链接", 7), new("UiHiddenOtherAbout", "关于与鸣谢", 1)
    ];
    public static IReadOnlyList<Option> Features { get; } = [
        new("UiLauncherEmail", "邮箱隐藏", Hint: "隐藏第三方登录账号的邮箱。"),
        new("UiHiddenFunctionSelect", "实例管理", Hint: "隐藏启动页上的实例列表与实例设置入口。"),
        new("UiHiddenFunctionInstanceModify", "版本修改", Hint: "隐藏实例设置中的版本修改入口。"),
        new("UiHiddenFunctionModUpdate", "Mod 更新", Hint: "禁止在 Mod 管理页面更新 Mod。"),
        new("UiHiddenFunctionHidden", "功能隐藏", Hint: "隐藏本组设置。按 F12 可暂时显示。")
    ];
    public const string Description = "勾选要隐藏的项目。按 F12 暂时显示，再按一次恢复。整合包限制仍然生效。";

    public static bool PageHidden(string key, Func<string, bool> read, bool classic = false) =>
        read(key) || key == "UiHiddenPageSetup" && FirstVisible(Setup, read) < 0 ||
        key == "UiHiddenPageOther" && FirstVisible(More, read, classic) < 0;

    public static bool Hidden(IReadOnlyList<Option> items, int route, Func<string, bool> read) {
        foreach (var item in items)
            if (item.Route == route) return read(item.Key);
        return false;
    }

    public static int FirstVisible(IReadOnlyList<Option> items, Func<string, bool> read, bool classic = false) {
        // In classic, schematic management is a command that opens a separate instance picker.
        foreach (var item in items)
            if (!(classic && items == More && item.Route == 3) && !read(item.Key)) return item.Route;
        return -1;
    }
}
