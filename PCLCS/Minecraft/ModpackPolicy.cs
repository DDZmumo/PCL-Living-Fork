// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PCLCS;

public enum PackFeature {
    Download, Other, Link, Favorites, Personalization,
    Create, Import, Switch, Minecraft, Loader, Mods,
    ResourcePacks, Shaders, Maps, Schematics,
    Java, Memory, Jvm, Arguments, Clone, Export, Delete, Restore,
    OnlineUpdate, LocalUpdate, Theme, Home, Background, Custom
}
public enum PackAccess { Allow, Warn, ReadOnly, Disabled, Hidden, Preview }

public sealed class PackRule {
    public readonly PackFeature Feature;
    public readonly string Group, Title;
    public readonly PackAccess Default;
    public readonly IReadOnlyList<PackAccess> Choices;
    internal PackRule(PackFeature feature, string group, string title, PackAccess preset, params PackAccess[] choices) {
        Feature = feature; Group = group; Title = title; Default = preset;
        Choices = Array.AsReadOnly(choices);
    }
}

public sealed class ModpackPolicy {
    public const string FileName = "ModpackPolicy.json";
    public const int Schema = 1;
    private static readonly PackAccess[] Navigation = { PackAccess.Allow, PackAccess.Hidden };
    private static readonly PackAccess[] Action = { PackAccess.Allow, PackAccess.Disabled };
    private static readonly PackAccess[] Editable = { PackAccess.Allow, PackAccess.ReadOnly };
    private static readonly PackAccess[] Update = { PackAccess.Allow, PackAccess.Preview, PackAccess.Disabled };
    public static readonly IReadOnlyList<PackRule> Rules = Array.AsReadOnly(new PackRule[] {
        new(PackFeature.Download, "界面导航", "下载", PackAccess.Hidden, Navigation),
        new(PackFeature.Other, "界面导航", "更多", PackAccess.Hidden, Navigation),
        new(PackFeature.Link, "界面导航", "联机", PackAccess.Hidden, Navigation),
        new(PackFeature.Favorites, "界面导航", "收藏", PackAccess.Hidden, Navigation),
        new(PackFeature.Personalization, "界面导航", "个性化", PackAccess.Hidden, Navigation),
        new(PackFeature.Create, "游戏版本", "新建实例", PackAccess.Disabled, Action),
        new(PackFeature.Import, "游戏版本", "导入实例", PackAccess.Disabled, Action),
        new(PackFeature.Switch, "游戏版本", "切换实例", PackAccess.Allow, Action),
        new(PackFeature.Minecraft, "游戏版本", "Minecraft 版本", PackAccess.ReadOnly, Editable),
        new(PackFeature.Loader, "组件管理", "加载器与组件", PackAccess.ReadOnly, Editable),
        new(PackFeature.Mods, "模组管理", "安装、移除、启停与更新", PackAccess.Warn, PackAccess.Allow, PackAccess.Warn, PackAccess.ReadOnly),
        new(PackFeature.ResourcePacks, "游戏资源", "资源包", PackAccess.Allow, Editable),
        new(PackFeature.Shaders, "游戏资源", "光影包", PackAccess.Allow, Editable),
        new(PackFeature.Maps, "游戏资源", "地图与存档", PackAccess.Allow, Editable),
        new(PackFeature.Schematics, "游戏资源", "投影与原理图", PackAccess.Allow, Editable),
        new(PackFeature.Java, "启动设置", "Java", PackAccess.Allow, Editable),
        new(PackFeature.Memory, "启动设置", "内存", PackAccess.Allow, Editable),
        new(PackFeature.Jvm, "启动设置", "JVM 参数", PackAccess.Allow, Editable),
        new(PackFeature.Arguments, "启动设置", "游戏参数", PackAccess.Allow, Editable),
        new(PackFeature.Clone, "实例管理", "克隆", PackAccess.Allow, Action),
        new(PackFeature.Export, "实例管理", "导出", PackAccess.Disabled, Action),
        new(PackFeature.Delete, "实例管理", "删除", PackAccess.Disabled, Action),
        new(PackFeature.Restore, "实例管理", "从还原点恢复", PackAccess.Allow, Action),
        new(PackFeature.OnlineUpdate, "整包更新", "在线更新", PackAccess.Preview, Update),
        new(PackFeature.LocalUpdate, "整包更新", "从文件更新", PackAccess.Preview, Update),
        new(PackFeature.Theme, "启动器设置", "主题", PackAccess.Allow, Editable),
        new(PackFeature.Home, "启动器设置", "主页", PackAccess.Allow, Editable),
        new(PackFeature.Background, "启动器设置", "背景", PackAccess.Allow, Editable),
        new(PackFeature.Custom, "启动器设置", "其他个性化设置", PackAccess.Allow, Editable)
    });

    private readonly Dictionary<PackFeature, PackAccess> rules = Rules.ToDictionary(x => x.Feature, x => x.Default);
    public PackAccess this[PackFeature feature] {
        get => rules[feature];
        set {
            if (!Rules.First(x => x.Feature == feature).Choices.Contains(value))
                throw new ArgumentException("该功能不支持此操作", nameof(value));
            rules[feature] = value;
        }
    }
    public bool CanApply => this[PackFeature.OnlineUpdate] == PackAccess.Allow || this[PackFeature.LocalUpdate] == PackAccess.Allow;
    public bool UpdateProtected { get; set; }
    public bool Locked(PackFeature feature) => this[feature] is PackAccess.Disabled or PackAccess.ReadOnly or PackAccess.Hidden;
    // Shared PageSubType values in the classic and modern download browsers.
    private static readonly int[] DownloadRoutes = { 0, 2, 3, 4, 5, 6, 7 };
    public bool AllowsDownload(int route) => route switch {
        0 => !Locked(PackFeature.Create),
        2 => !Locked(PackFeature.Mods),
        3 => !Locked(PackFeature.Import),
        4 or 7 => !Locked(PackFeature.Maps),
        5 => !Locked(PackFeature.ResourcePacks),
        6 => !Locked(PackFeature.Shaders),
        _ => false
    };
    // The shell uses zero for both the default tab and Install. Redirect navigation
    // only, leaving explicit installation checks subject to the Create rule.
    public int ResolveDownloadRoute(int route) => route == 0 && !AllowsDownload(0) ? FirstDownloadRoute() : route;
    public int FirstDownloadRoute() {
        foreach (int route in DownloadRoutes) if (AllowsDownload(route)) return route;
        return -1;
    }

    public static PackFeature? Resource(ResourceTypes type) => type switch {
        ResourceTypes.Mod => PackFeature.Mods, ResourceTypes.ResourcePack => PackFeature.ResourcePacks,
        ResourceTypes.Shader => PackFeature.Shaders, ResourceTypes.Map or ResourceTypes.DataPack => PackFeature.Maps,
        ResourceTypes.ModPack => PackFeature.Import, _ => null
    };

    public static PackFeature? Resource(int kind) => kind switch {
        0 => PackFeature.Maps, 2 => PackFeature.ResourcePacks, 3 => PackFeature.Shaders,
        4 => PackFeature.Schematics, _ => null
    };

    public static PackFeature? Setting(string? key) {
        if (string.IsNullOrEmpty(key)) return null;
        if (key!.StartsWith("GlassUi", StringComparison.Ordinal)) key = key.Substring(5);
        if (key.StartsWith("UiBackground", StringComparison.Ordinal) || key == "UiGlassWallpaperPath") return PackFeature.Background;
        if (key.StartsWith("UiCustom", StringComparison.Ordinal) || key == "LaunchRecentWorlds") return PackFeature.Home;
        if (key is "UiShellStyle" or "UiLauncherTheme" or "UiLauncherColorMode" or "UiLauncherHue" or "UiLauncherSat" or "UiLauncherDelta" or "UiLauncherLight" ||
            key.StartsWith("UiGlassSidebar", StringComparison.Ordinal) || key is "UiGlassNavigationPlacement" or "UiGlassNavigationIntegration") return PackFeature.Theme;
        if (key.StartsWith("UiLogo", StringComparison.Ordinal) || key.StartsWith("UiMusic", StringComparison.Ordinal) ||
            key is "UiPanelOpacity" or "UiSkipWindowAnimations" or "UiLauncherTransparent" or "UiPreviewForceCpu" or "UiGlassPerformanceMode" ||
            key.StartsWith("UiHidden", StringComparison.Ordinal))
            return PackFeature.Custom;
        if (key.StartsWith("Version", StringComparison.Ordinal)) key = key.Substring(7);
        else if (key.StartsWith("Launch", StringComparison.Ordinal)) key = key.Substring(6);
        else return null;
        if (key.StartsWith("ArgumentJava", StringComparison.Ordinal) || key.StartsWith("Java", StringComparison.Ordinal)) return PackFeature.Java;
        if (key.StartsWith("Ram", StringComparison.Ordinal) || key is "ArgumentRam" or "ArgumentRamType") return PackFeature.Memory;
        if (key == "AdvanceDisableJLW") return PackFeature.Java;
        if (key is "AdvanceJvm" or "AdvanceGC") return PackFeature.Jvm;
        if (key.StartsWith("Argument", StringComparison.Ordinal) || key.StartsWith("Advance", StringComparison.Ordinal) ||
            key is "ServerEnter" or "FastPrepare" or "ShowLog") return PackFeature.Arguments;
        return null;
    }

    private static string RelativePath(string relative) {
        var path = relative.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (path.StartsWith(".minecraft/", StringComparison.Ordinal)) return path.Substring(11);
        if (path.StartsWith("minecraft/", StringComparison.Ordinal)) return path.Substring(10);
        return path;
    }

    public static bool ReplacesLaunchSettings(string? relative) => relative is not null &&
        RelativePath(relative) is "pcl/config.json" or "pcl/setup.ini";

    private static PackFeature? FileFeature(string? relative) {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        return RelativePath(relative!).Split('/')[0] switch {
            "mods" => PackFeature.Mods, "resourcepacks" => PackFeature.ResourcePacks,
            "shaderpacks" => PackFeature.Shaders, "saves" => PackFeature.Maps,
            "schematics" => PackFeature.Schematics, _ => null
        };
    }

    public string? UpdateRefusal(bool online, bool minecraft, bool loader, IEnumerable<string?> paths,
                                 bool runtimeSettings = false) =>
        UpdateRefusal(online, UpdateFeatures(minecraft, loader, paths, runtimeSettings));

    internal static HashSet<PackFeature> UpdateFeatures(bool minecraft, bool loader, IEnumerable<string?> paths, bool runtimeSettings) {
        var affected = new HashSet<PackFeature>();
        if (minecraft) affected.Add(PackFeature.Minecraft);
        if (loader) affected.Add(PackFeature.Loader);
        if (runtimeSettings) affected.UnionWith(new[] { PackFeature.Memory, PackFeature.Java, PackFeature.Jvm, PackFeature.Arguments });
        foreach (var path in paths)
            if (FileFeature(path) is { } feature) affected.Add(feature);
        return affected;
    }

    internal string? UpdateRefusal(bool online, HashSet<PackFeature> affected) {
        var source = online ? PackFeature.OnlineUpdate : PackFeature.LocalUpdate;
        if (Locked(source)) return PackGuard.Reason(source);
        if (this[source] == PackAccess.Preview) return "整合包作者仅允许预览本次更新。没有应用更改。";
        if (UpdateProtected || !affected.Any(Locked)) return null;
        var conflicts = Rules.Where(rule => affected.Contains(rule.Feature) && Locked(rule.Feature)).Select(rule => rule.Title).ToList();
        return "更新涉及受保护的内容：" + string.Join("、", conflicts) +
            "。请在 设置 → 启动器 解除限制后重试，未应用任何更改。";
    }

    public string Serialize() => new JObject {
        ["version"] = Schema, ["updateProtected"] = CanApply && UpdateProtected,
        ["rules"] = new JObject(Rules.Select(r => new JProperty(r.Feature.ToString(), this[r.Feature].ToString())))
    }.ToString(Formatting.None);
    public static ModpackPolicy Parse(string json) {
        var root = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (root["version"]?.Type != JTokenType.Integer || (int?)root["version"] != Schema ||
            root["rules"] is not JObject settings || root["updateProtected"]?.Type != JTokenType.Boolean)
            throw new FormatException("无法识别整合包策略版本或内容。");
        var policy = new ModpackPolicy();
        foreach (var item in Rules) {
            var token = settings[item.Feature.ToString()];
            if (token?.Type != JTokenType.String || !Enum.TryParse<PackAccess>((string?)token, out var access) ||
                access.ToString() != (string?)token || !item.Choices.Contains(access))
                throw new FormatException("整合包策略无效：" + item.Title);
            policy[item.Feature] = access;
        }
        policy.UpdateProtected = policy.CanApply && (bool)root["updateProtected"]!;
        return policy;
    }
    public static string PathIn(string root) => Path.Combine(root, "PCL", FileName);
}

// Both front ends install the same policy provider. A missing provider is the ordinary launcher.
public static class PackGuard {
    // Shared by the two WPF assemblies during a live shell switch. Never serialized.
    public static PackSession Session { get; } = new();
    public static Func<ModpackPolicy?> ReadPolicy { get; set; } = () => null;
    // Outside a pack keep the launcher's usual visibility preference. In a configured
    // pack only the Create rule controls installation shortcuts, even if the tab is hidden.
    public static bool CanOfferInstall(bool packMode, bool normallyVisible) =>
        packMode ? ReadPolicy()?.Locked(PackFeature.Create) == false : normallyVisible;
    // Initial discovery uses the loader's selection path. User commands can only
    // reselect the same instance while switching is disabled.
    public static bool CanSelectInstance(string? current, string requested) =>
        !Locked(PackFeature.Switch) || (!string.IsNullOrEmpty(current) && MeloongCore.PathUtils.IsSame(current!, requested));
    public static bool ProtectsSetting(string? key) => ModpackPolicy.Setting(key) is { } feature && Locked(feature);
    public static Func<bool> ModeEnabled { get; set; } = () => false;
    public static bool Locked(PackFeature feature) => ReadPolicy()?.Locked(feature) ??
        (ModeEnabled() && feature is PackFeature.Download or PackFeature.Other or PackFeature.Link or
            PackFeature.Favorites or PackFeature.Personalization or PackFeature.Create or PackFeature.Import or
            PackFeature.Delete or PackFeature.Minecraft or PackFeature.Loader);
    public static void ThrowIfLocked(PackFeature feature) {
        if (Locked(feature)) throw new OperationCanceledException(Reason(feature));
    }
    // Only active writers subscribe. A session unlock may end while their worker is queued.
    private sealed class Writer : IDisposable {
        internal readonly PackFeature Feature;
        internal readonly Action Cancel;
        internal Writer(PackFeature feature, Action cancel) { Feature = feature; Cancel = cancel; }
        public void Dispose() { lock (writers) writers.Remove(this); }
    }
    private static readonly HashSet<Writer> writers = new();
    public static IDisposable TrackWriter(PackFeature feature, Action cancel) {
        var writer = new Writer(feature, cancel);
        lock (writers) writers.Add(writer);
        try {
            ThrowIfLocked(feature);
            return writer;
        } catch { writer.Dispose(); throw; }
    }
    public static void CancelRestrictedWriters() {
        Writer[] active;
        lock (writers) active = writers.ToArray();
        foreach (var writer in active) {
            if (!Locked(writer.Feature)) continue;
            try { writer.Cancel(); }
            catch (ObjectDisposedException) { } // A worker may finish after the snapshot.
            catch (Exception error) { MeloongCore.Logger.Warn(error, "取消受整合包限制的操作失败"); }
        }
    }
    public static string Reason(PackFeature feature) =>
        "整合包作者已限制「" + ModpackPolicy.Rules.First(x => x.Feature == feature).Title + "」。请先在 设置 → 启动器 解除限制。";
}

public sealed class PackSession {
    public volatile bool TemporarilyUnlocked;
}
