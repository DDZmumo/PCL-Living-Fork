// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text.Json;
using PCLCS;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Agent.Core.Settings;

public enum LauncherSettingValueKind
{
    Boolean = 0,
    Integer = 1,
    String = 2
}

public enum LauncherSettingScope
{
    Global = 0,
    Instance = 1
}

public sealed record LauncherSettingDescriptor(
    string Key,
    string Category,
    string LabelZh,
    string Description,
    LauncherSettingValueKind ValueKind,
    LauncherSettingScope Scope,
    AgentApprovalTier ApprovalTier,
    int? MinInt = null,
    int? MaxInt = null,
    IReadOnlyDictionary<int, string>? EnumChoices = null,
    IReadOnlyList<string>? AllowedStrings = null);

public sealed record SettingsChangeItem(
    string LogicalKey,
    string PhysicalKey,
    string? InstanceId,
    object? OldValue,
    object? NewValue);

public sealed record SettingsChangeBatch(
    string BatchId,
    DateTimeOffset AppliedAt,
    string Reason,
    IReadOnlyList<SettingsChangeItem> Changes);

/// <summary>
/// Declarative safe schema over PCLLF's LegacySettingsDefinitions.
/// Hard-blocks encrypted credentials, retired keys, and internal state flags; distinguishes L1 reversible preferences from L2 high-risk settings.
/// </summary>
public sealed class LauncherSettingsCatalog
{
    public static LauncherSettingsCatalog Default { get; } = CreateDefault();

    private readonly Dictionary<string, LauncherSettingDescriptor> _byKey;

    private static readonly HashSet<string> HardBlockedPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CacheMs",
        "CacheNide",
        "CacheAuth",
        "LoginMs",
        "LoginNide",
        "LoginAuth",
        "LoginLegacy",
        "LoginRemember",
        "LoginType",
        "LfSkinSite",
        "SystemEula",
        "SystemCount",
        "SystemLaunchCount",
        "SystemLastVersion",
        "SystemHighest",
        "UiOnboarding",
        "UiLauncherThemeHide",
        "LivingModpack"
    };

    private static readonly HashSet<string> HardBlockedExactKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Identify",
        "AprilYear",
        "Potatoes",
        "UiHiddenSetupLink",
        "LoginPageType"
    };

    public LauncherSettingsCatalog(IEnumerable<LauncherSettingDescriptor> descriptors)
    {
        _byKey = descriptors.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<LauncherSettingDescriptor> All => _byKey.Values;

    public bool IsHardBlocked(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return true;
        if (HardBlockedExactKeys.Contains(key)) return true;
        return HardBlockedPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public bool TryGetDescriptor(string key, out LauncherSettingDescriptor? descriptor)
    {
        descriptor = null;
        if (string.IsNullOrWhiteSpace(key) || IsHardBlocked(key)) return false;

        // Allow looking up either logical key ("UiBackgroundBlur") or Glass-scoped key ("GlassUiBackgroundBlur").
        string logicalKey = key.StartsWith(ShellScopedSettings.WorkbenchPrefix, StringComparison.Ordinal)
            && ShellScopedSettings.IsScoped(key[ShellScopedSettings.WorkbenchPrefix.Length..])
            ? key[ShellScopedSettings.WorkbenchPrefix.Length..]
            : key;

        return _byKey.TryGetValue(logicalKey, out descriptor);
    }

    /// <summary>
    /// Resolves the physical key to read/write in PCLLF Settings, honoring ShellScopedSettings for the Glass workbench.
    /// </summary>
    public static string ResolvePhysicalKey(string logicalKey, LauncherShellKind activeShell)
    {
        if (activeShell == LauncherShellKind.GlassWorkbench && ShellScopedSettings.IsScoped(logicalKey))
        {
            return ShellScopedSettings.WorkbenchKey(logicalKey);
        }

        return logicalKey;
    }

    public IReadOnlyList<LauncherSettingDescriptor> Search(string? query, LauncherSettingScope? scope = null, int limit = 25)
    {
        IEnumerable<LauncherSettingDescriptor> items = _byKey.Values;
        if (scope.HasValue)
        {
            items = items.Where(d => d.Scope == scope.Value);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            string[] tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            items = items.Where(d => tokens.All(t =>
                d.Key.Contains(t, StringComparison.OrdinalIgnoreCase)
                || d.Category.Contains(t, StringComparison.OrdinalIgnoreCase)
                || d.LabelZh.Contains(t, StringComparison.OrdinalIgnoreCase)
                || d.Description.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }

        return items.Take(Math.Clamp(limit, 1, 60)).ToList();
    }

    public bool TryCoerceAndValidate(
        LauncherSettingDescriptor descriptor,
        JsonElement rawValue,
        out object? typedValue,
        out string? error)
    {
        typedValue = null;
        error = null;

        switch (descriptor.ValueKind)
        {
            case LauncherSettingValueKind.Boolean:
                if (rawValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    typedValue = rawValue.GetBoolean();
                    return true;
                }

                if (rawValue.ValueKind == JsonValueKind.String && bool.TryParse(rawValue.GetString(), out bool parsedBool))
                {
                    typedValue = parsedBool;
                    return true;
                }

                error = $"Setting '{descriptor.Key}' expects a boolean (true/false).";
                return false;

            case LauncherSettingValueKind.Integer:
                int intVal;
                if (rawValue.ValueKind == JsonValueKind.Number && rawValue.TryGetInt32(out intVal))
                {
                    // ok
                }
                else if (rawValue.ValueKind == JsonValueKind.String
                    && int.TryParse(rawValue.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out intVal))
                {
                    // ok
                }
                else
                {
                    error = $"Setting '{descriptor.Key}' expects an integer.";
                    return false;
                }

                if (descriptor.EnumChoices is not null && !descriptor.EnumChoices.ContainsKey(intVal))
                {
                    string allowed = string.Join(", ", descriptor.EnumChoices.Select(kv => $"{kv.Key}={kv.Value}"));
                    error = $"Value {intVal} is invalid for '{descriptor.Key}'. Allowed choices: {allowed}.";
                    return false;
                }

                if (descriptor.MinInt.HasValue && intVal < descriptor.MinInt.Value)
                {
                    error = $"Value {intVal} is below minimum {descriptor.MinInt.Value} for '{descriptor.Key}'.";
                    return false;
                }

                if (descriptor.MaxInt.HasValue && intVal > descriptor.MaxInt.Value)
                {
                    error = $"Value {intVal} exceeds maximum {descriptor.MaxInt.Value} for '{descriptor.Key}'.";
                    return false;
                }

                typedValue = intVal;
                return true;

            case LauncherSettingValueKind.String:
                string strVal = rawValue.ValueKind == JsonValueKind.String
                    ? rawValue.GetString() ?? string.Empty
                    : rawValue.ValueKind == JsonValueKind.Null
                        ? string.Empty
                        : rawValue.GetRawText();

                if (descriptor.AllowedStrings is not null && !descriptor.AllowedStrings.Contains(strVal, StringComparer.OrdinalIgnoreCase))
                {
                    error = $"Value '{strVal}' is invalid for '{descriptor.Key}'. Allowed: {string.Join(", ", descriptor.AllowedStrings)}.";
                    return false;
                }

                typedValue = strVal;
                return true;

            default:
                error = $"Unsupported setting type for '{descriptor.Key}'.";
                return false;
        }
    }

    private static LauncherSettingsCatalog CreateDefault() => new(
    [
        // --- Appearance / Glass Workbench (L1) ---
        new("UiLauncherColorMode", "外观", "深浅色模式", "启动器深色/浅色主题模式（全局共享）", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "跟随系统/浅色", [1] = "浅色/默认", [2] = "深色" }),
        new("UiPerformanceMode", "外观", "性能模式", "关闭模糊、动画、动态壁纸与音频频谱以降低占用", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiSkipWindowAnimations", "外观", "跳过窗口动画", "关闭窗口打开/切换动效", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiPanelOpacity", "外观", "卡片不透明度", "主面板/卡片透明度 (0-1000)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 1000),
        new("UiLauncherTransparent", "外观", "窗口透明度", "主窗口透明度 (0-1000)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 1000),
        new("UiBackgroundBlur", "外观", "背景模糊强度", "背景高斯模糊强度 (0-100)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 100),
        new("UiBackgroundOpacity", "外观", "背景不透明度", "背景图片不透明度 (0-1000)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 1000),
        new("UiBackgroundColorful", "外观", "背景混色", "是否将背景图与主题色混合", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiGlassWallpaperPath", "外观", "工作台壁纸路径", "Glass 工作台自定义壁纸本地路径", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiGlassSidebarColor", "外观", "工作台侧栏配色", "wallpaper 或 #RRGGBB", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiGlassSidebarColorStrength", "外观", "工作台侧栏色强度", "侧栏着色强度 (0-100)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 100),
        new("UiGlassNavigationPlacement", "外观", "工作台主导航位置", "0=左侧边栏, 1=顶部栏", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "左侧边栏", [1] = "顶部栏" }),
        new("UiGlassNavigationIntegration", "外观", "顶部栏与主面板融合", "0=独立卡片, 1=一体融合, 2=一体融合并显示细分隔线", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "独立卡片", [1] = "一体融合", [2] = "融合并显示分隔线" }),
        new("UiShellStyle", "外观", "启动器界面风格", "0=经典界面, 1=Glass 工作台", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "经典界面", [1] = "Glass 工作台" }),
        new("UiShowModUpdateBanner", "外观", "显示 Mod 更新提示条", "实例页面是否显示模组可更新横幅", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiCustomNet", "外观", "自定义联网主页 URL", "自定义主页远程地址（高危：涉及外部加载）", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L2HighRisk),

        // --- Music (L1) ---
        new("UiMusicVolume", "音乐", "背景音乐音量", "音量大小 (0-1000)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 1000),
        new("UiMusicRandom", "音乐", "随机播放", "背景音乐是否随机播放", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiMusicRepeatOne", "音乐", "单曲循环", "背景音乐是否单曲循环", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiMusicAuto", "音乐", "自动播放", "启动后自动播放背景音乐", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiMusicStart", "音乐", "游戏启动时开始音乐", "启动游戏时播放音乐", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiMusicStop", "音乐", "游戏启动时暂停音乐", "进入游戏后暂停背景音乐", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("UiMusicVisualizerEnabled", "音乐", "音频可视化", "开启/关闭音频频谱动画", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),

        // --- Download & Updates (L1, Cert is L2) ---
        new("ToolDownloadThread", "下载", "下载最大线程数", "并发下载线程数 (1-256)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 1, 256),
        new("ToolDownloadSpeed", "下载", "下载限速档位", "下载速度限制档位 (0-42, 42=不限速)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 42),
        new("ToolDownloadSource", "下载", "下载源", "0=优先官方源, 1=优先镜像源(BMCLAPI), 2=自动平衡", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "优先官方源", [1] = "优先国内镜像源", [2] = "自动平衡" }),
        new("ToolDownloadMod", "下载", "Mod 下载源偏好", "0=优先 Modrinth, 1=优先 CurseForge, 2=自动", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "优先 Modrinth", [1] = "优先 CurseForge", [2] = "自动" }),
        new("ToolDownloadModCompatibility", "下载", "下载时检查 Mod 兼容性", "安装 Mod 时启用版本/Loader 兼容检查", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("ToolDownloadModDependencies", "下载", "自动下载 Mod 依赖", "安装 Mod 时自动解析并安装前置依赖", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("ToolDownloadCert", "下载", "忽略 HTTPS 证书验证", "高危：关闭 TLS 证书校验（仅排错用）", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L2HighRisk),
        new("ToolLauncherUpdateAutoCheck", "更新", "自动检查启动器更新", "启动时检查 PCLLF 新版本", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("ToolLauncherUpdateChannel", "更新", "更新通道", "0=正式版, 1=预发布/预览版", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "正式版", [1] = "预发布版" }),

        // --- Global Launch / Backup / Dependencies (L1, Commands/JVM/Folders are L2) ---
        new("LaunchRamType", "启动", "全局内存分配模式", "0=自动动态分配, 1=自定义固定内存", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite,
            EnumChoices: new Dictionary<int, string> { [0] = "自动分配", [1] = "自定义内存" }),
        new("LaunchRamCustom", "启动", "全局自定义内存档位", "自定义内存滑块值 (1-128)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 1, 128),
        new("LaunchAdvanceGC", "启动", "全局 GC 回收器", "0=默认, 1=G1GC, 2=ZGC, 3=ParallelGC, 4=自动选择", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 5),
        new("LaunchArgumentWindowWidth", "启动", "游戏窗口宽度", "默认启动窗口宽度 (320-7680)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 320, 7680),
        new("LaunchArgumentWindowHeight", "启动", "游戏窗口高度", "默认启动窗口高度 (240-4320)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 240, 4320),
        new("LaunchArgumentWindowType", "启动", "游戏窗口模式", "0=全屏, 1=默认窗口, 2=与启动器一致, 3=自定义, 4=最大化", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 4),
        new("LaunchArgumentIndieV2", "启动", "默认版本隔离模式", "0=不隔离, 1=仅隔离 Mod 端, 2=仅隔离非正式版, 3=隔离 Mod 端与非正式版, 4=全部隔离", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 4),
        new("LaunchArgumentPriority", "启动", "游戏进程优先级", "0=高, 1=正常, 2=低", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 0, 2),
        new("LaunchAdvanceGraphicCard", "启动", "优先使用独立显卡", "Windows 图形首选项自动请求高性能独显", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchShowLog", "启动", "启动时显示实时日志窗口", "启动游戏后弹出日志观察窗", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchModDependencyCheck", "启动", "启动前检查 Mod 依赖", "启动游戏前运行 Mod 依赖/冲突检查", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchModDependencyAutoFill", "启动", "自动补全缺失前置", "检查到缺失必需 Mod 时提示/自动补全", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchWorldBackupAutoEnabled", "备份", "自动存档备份", "游戏退出后自动备份存档", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchWorldBackupRetention", "备份", "存档备份保留份数", "单世界保留的自动备份数量 (1-100)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 1, 100),
        new("LaunchEnvironmentHistoryAutoEnabled", "备份", "自动环境还原点", "修改模组/环境时自动记录环境还原点", LauncherSettingValueKind.Boolean, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchEnvironmentHistoryRetention", "备份", "环境还原点保留份数", "单实例保留的环境还原点数量 (1-100)", LauncherSettingValueKind.Integer, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite, 1, 100),
        new("LaunchArgumentJavaSelect", "启动", "全局 Java 选择", "选定的全局 Java 路径 JSON 或空（自动选择）", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L1ScopedWrite),
        new("LaunchAdvanceJvm", "启动", "全局自定义 JVM 参数", "高危：直接修改传递给 Java 的 JVM 启动参数", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L2HighRisk),
        new("LaunchAdvanceGame", "启动", "全局自定义游戏参数", "高危：传递给 Minecraft 主类的额外参数", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L2HighRisk),
        new("LaunchAdvanceRun", "启动", "全局启动前执行命令", "高危：启动游戏前执行的外部命令", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L2HighRisk),
        new("LaunchFolders", "路径", "已登记游戏目录列表", "高危：修改注册表已登记的游戏目录清单", LauncherSettingValueKind.String, LauncherSettingScope.Global, AgentApprovalTier.L2HighRisk),

        // --- Per-Instance Overrides (L1, Commands/JVM are L2) ---
        new("VersionRamType", "实例", "实例内存分配模式", "0=自动, 1=自定义, 2=跟随全局", LauncherSettingValueKind.Integer, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite, 0, 2),
        new("VersionRamCustom", "实例", "实例自定义内存档位", "当前实例自定义内存值 (1-128)", LauncherSettingValueKind.Integer, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite, 1, 128),
        new("VersionAdvanceGC", "实例", "实例 GC 回收器", "0=跟随全局, 1..5=独立指定 GC", LauncherSettingValueKind.Integer, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite, 0, 5),
        new("VersionArgumentJavaSelect", "实例", "实例专用 Java", "当前实例指定 Java（'使用全局设置' 表示跟随全局）", LauncherSettingValueKind.String, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite),
        new("VersionArgumentTitle", "实例", "实例游戏窗口标题", "当前实例自定义游戏窗口标题", LauncherSettingValueKind.String, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite),
        new("VersionServerEnter", "实例", "实例自动进入服务器", "启动后直连的服务器地址 host:port", LauncherSettingValueKind.String, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite),
        new("VersionWorldBackupAutoEnabled", "实例", "实例自动存档备份", "覆盖当前实例的自动存档备份开关", LauncherSettingValueKind.Boolean, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite),
        new("VersionEnvironmentHistoryAutoEnabled", "实例", "实例自动还原点", "覆盖当前实例的自动环境还原点开关", LauncherSettingValueKind.Boolean, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite),
        new("VersionAdvanceJvm", "实例", "实例自定义 JVM 参数", "高危：覆盖当前实例的 JVM 参数", LauncherSettingValueKind.String, LauncherSettingScope.Instance, AgentApprovalTier.L2HighRisk),
        new("VersionAdvanceGame", "实例", "实例自定义游戏参数", "高危：覆盖当前实例的 Minecraft 启动参数", LauncherSettingValueKind.String, LauncherSettingScope.Instance, AgentApprovalTier.L2HighRisk),
        new("VersionAdvanceRun", "实例", "实例启动前执行命令", "高危：当前实例启动前执行的外部命令", LauncherSettingValueKind.String, LauncherSettingScope.Instance, AgentApprovalTier.L2HighRisk),
        new("VersionAdvanceDisableJLW", "实例", "禁用 JavaLaunchWrapper", "排错用：跳过 JLW 包装器", LauncherSettingValueKind.Boolean, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite),
        new("VersionAdvanceDisableLUA", "实例", "禁用 LwjglUnsafeAgent", "排错用：跳过 LWJGL Unsafe Agent", LauncherSettingValueKind.Boolean, LauncherSettingScope.Instance, AgentApprovalTier.L1ScopedWrite)
    ]);
}
