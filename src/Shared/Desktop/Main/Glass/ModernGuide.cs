// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Collections.Generic;

namespace PCL;

/// <summary>Where the guide stands. Saved after every step so that a launcher closed half-way resumes there.</summary>
internal enum OnboardingStep
{
    /// <summary>Never offered: after the next startup loading, ask whether to start the guide.</summary>
    NotOffered = 0,
    /// <summary>Step 0: the launcher introduces itself (startup splash pages).</summary>
    Introduction = 1,
    /// <summary>Step 1: signing in (startup splash pages).</summary>
    SignIn = 2,
    /// <summary>Step 2: installing a game version or a modpack, or skipping it (startup splash pages).</summary>
    Install = 3,
    /// <summary>Step 3: a tour of the real pages; <see cref="OnboardingProgress.TourIndex"/> is the stop reached.</summary>
    Tour = 4,
    /// <summary>Step 4: the farewell greeting before the main interface.</summary>
    Farewell = 5,
    /// <summary>Finished: never shown again.</summary>
    Completed = 6,
    /// <summary>Declined at the offer: never shown again.</summary>
    Skipped = 7
}

/// <summary>The guide's saved position.</summary>
internal sealed record OnboardingProgress(OnboardingStep Step, int TourIndex = 0, bool InterfaceTourOnly = false)
{
    /// <summary>The guide still has something to show (it was never offered, or it was left half-way).</summary>
    public bool Pending => Step is not (OnboardingStep.Completed or OnboardingStep.Skipped);
    public OnboardingStep StepAfterIntroduction => InterfaceTourOnly ? OnboardingStep.Tour : OnboardingStep.SignIn;
}

// WPF and Avalonia bind these same stops to their own visible controls.
// Saved indices are stable and independent of display order.
internal static class ModernGuide
{
    internal sealed record Item(int SavedIndex, string Glyph, string Title, string Text);
    internal const string OfflineGlyph = "M12,4 A4,4 0 1 1 11.99,4 M4.5,21 C4.5,16.5 8,14.5 12,14.5 C16,14.5 19.5,16.5 19.5,21";
    internal static IReadOnlyList<Item> Stops { get; } = new Item[] {
        new(0, "M8,5 L19,12 L8,19 Z", "主页", "这里是当前的实例。点「启动游戏」就能开玩，启动的进度也会显示在这里。"),
        new(8, "M12,4 V20 M4,12 H20", "更多启动选项", "游戏启动前，点主页右上角的「＋」展开启动选项。你可以在这里检查模组依赖，也可以开启自动补全依赖。"),
        new(1, "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z", "切换实例", "在这里挑选或管理实例；右边的齿轮是这个实例自己的设置。"),
        new(2, OfflineGlyph, "你的账号", "头像、名字和登录方式都在这里，点它可以管理账号、皮肤和披风。"),
        new(3, "M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19", "下载", "资源中心：游戏版本、模组、整合包、资源包和光影，都在这里搜索和安装。"),
        new(4, "M12,20 C5,15 3,11 3,8 A4.5,4.5 0 0 1 12,6 A4.5,4.5 0 0 1 21,8 C21,11 19,15 12,20 Z", "收藏", "喜欢的模组和资源收藏起来，下次一下就能找到。"),
        new(5, "M10,14 L14,10 M8.5,11.5 L6.5,13.5 A3.2,3.2 0 0 0 11,18 L13,16 M15.5,12.5 L17.5,10.5 A3.2,3.2 0 0 0 13,6 L11,8", "联机", "陶瓦联机：创建或加入房间，和朋友一起玩。"),
        new(6, "M12,9 A3,3 0 1 1 11.99,9 M12,2.5 V5 M12,19 V21.5 M2.5,12 H5 M19,12 H21.5 M5.3,5.3 L7,7 M17,17 L18.7,18.7 M5.3,18.7 L7,17 M17,7 L18.7,5.3", "设置", "启动、Java、个性化和更新，启动器的设置都在这里。"),
        new(7, "M6,12 H6.01 M12,12 H12.01 M18,12 H18.01", "更多", "帮助文档、关于和一些实用小工具。"),
    };

    internal static IReadOnlyList<Item> Features { get; } = new Item[] {
        new(0, "M8,5 L19,12 L8,19 Z", "一键启动", "管理多个实例，选好就能开玩，启动前会自动检查并补全依赖。"),
        new(1, "M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19", "资源中心", "游戏版本、模组、整合包、资源包和光影，在一处搜索与安装。"),
        new(2, "M7,12 A3,3 0 1 1 7,12.01 M17,7 A3,3 0 1 1 17,7.01 M17,17 A3,3 0 1 1 17,17.01 M9.6,10.6 L14.4,8.4 M9.6,13.4 L14.4,15.6", "联机与个性化", "陶瓦联机和朋友同玩；壁纸、配色和主页都能按你的喜好来。"),
    };
}
