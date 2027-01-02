// SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed partial class MacSettingsImport
{
    private sealed record Field(string Name, Func<WorkspaceData, JsonElement> Read,
        Action<WorkspaceData, JsonElement> Write, Func<JsonElement, JsonElement?> Convert);

    private static Field Map<T>(string name, Func<WorkspaceData, T> read, Action<WorkspaceData, T> write,
        Func<JsonElement, T?> convert) where T : struct => new(name,
            data => JsonSerializer.SerializeToElement(read(data)),
            (data, value) => write(data, value.Deserialize<T>()),
            source => convert(source) is { } v ? JsonSerializer.SerializeToElement(v) : null);

    private static Field Flag(string name, Func<WorkspaceData, bool> read, Action<WorkspaceData, bool> write) =>
        Map(name, read, write, v => v.GetBoolean());

    private static int Integer(JsonElement v, int min, int max)
    {
        var n = v.GetInt32();
        return n >= min && n <= max ? n : throw new FormatException();
    }

    private static double Decimal(JsonElement v, double max)
    {
        var n = v.GetDouble();
        return n >= 0 && n <= max ? n : throw new FormatException();
    }

    // Only values with matching semantics in the preview profile. Credentials,
    // endpoints, installations, command approvals, paths and accounts are never mapped.
    private static readonly Dictionary<string, Field> Fields = new(StringComparer.Ordinal)
    {
        ["language"] = new("界面语言", d => JsonSerializer.SerializeToElement(d.Language),
            (d, v) => d.Language = v.GetString()!, v => v.GetString() switch
            {
                "en" => JsonSerializer.SerializeToElement(LauncherText.English),
                "zh-Hans" => JsonSerializer.SerializeToElement(LauncherText.Chinese),
                "system" => null, _ => throw new FormatException()
            }),
        ["visualPreset"] = Map<int>("视觉效果", d => d.VisualMode, (d, n) => d.VisualMode = n, v => Integer(v, 0, 2)),
        ["effects"] = Flag("界面动画", d => d.Motion, (d, b) => d.Motion = b),
        ["expanded"] = Flag("展开侧栏", d => d.Expanded, (d, b) => d.Expanded = b),
        ["skipWindowMotion"] = Flag("跳过窗口动画", d => d.SkipWindowAnimations, (d, b) => d.SkipWindowAnimations = b),
        ["transparency"] = Map<double>("面板不透明度", d => d.Opacity, (d, n) => d.Opacity = n, v => Decimal(v, 1)),
        ["pictureOpacity"] = Map<int>("背景不透明度", d => d.BackgroundOpacity, (d, n) => d.BackgroundOpacity = n,
            v => (int)Math.Round(Decimal(v, 1) * 1000)),
        ["pictureBlur"] = Map<int>("背景模糊", d => d.BackgroundBlur, (d, n) => d.BackgroundBlur = n,
            v => (int)Math.Round(Decimal(v, 40))),
        ["pictureFit"] = Map<int>("背景布局", d => d.BackgroundSuit, (d, n) => d.BackgroundSuit = n, v => v.GetString() switch
        {
            "自动" => 0, "原始大小" => 1, "居中填充" => 2, "拉伸" => 3, "平铺" => 4, "靠右填充" => 10,
            "完整显示" or "定位填充" => null, _ => throw new FormatException()
        }),
        ["width"] = Map<int>("游戏窗口宽度", d => d.WindowWidth, (d, n) => d.WindowWidth = n, v => Integer(v, 240, 16384)),
        ["height"] = Map<int>("游戏窗口高度", d => d.WindowHeight, (d, n) => d.WindowHeight = n, v => Integer(v, 240, 16384)),
        ["defaultIsolation"] = Map<int>("新建实例隔离", d => d.Isolation, (d, n) => d.Isolation = n, v => v.GetString() switch
        {
            "none" => 0, "modded" => 1, "snapshots" => 2, "moddedOrSnapshots" => 3, "all" => 4, _ => throw new FormatException()
        }),
        ["checkDependencies"] = Flag("模组检查", d => d.CheckMods, (d, b) => d.CheckMods = b),
        ["showModBanner"] = Flag("模组更新提醒", d => d.ShowModUpdateBanner, (d, b) => d.ShowModUpdateBanner = b),
        ["firstChinese"] = Flag("游戏语言自动设为中文", d => d.DefaultChinese, (d, b) => d.DefaultChinese = b),
        ["showRecent"] = Flag("最近存档", d => d.RecentWorlds, (d, b) => d.RecentWorlds = b),
        ["openLog"] = Flag("启动日志", d => d.ShowLog, (d, b) => d.ShowLog = b),
        ["resourcePageSize"] = Map<int>("资源每页数量", d => d.LocalResourcePageSize, (d, n) => d.LocalResourcePageSize = n,
            v => v.GetInt32() switch { 15 or 30 or 40 or 60 or 80 => v.GetInt32(), 100 => null, _ => throw new FormatException() }),
        ["noticeLevel"] = Map<int>("启动器公告", d => d.AnnouncementPreference, (d, n) => d.AnnouncementPreference = n,
            v => v.GetString() switch { "显示所有公告" => 0, "仅显示重要通知" => 1, "关闭所有公告" => 2, _ => throw new FormatException() })
    };
}
