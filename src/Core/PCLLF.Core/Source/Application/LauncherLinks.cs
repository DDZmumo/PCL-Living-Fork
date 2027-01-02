// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;

namespace PCLCS.Applications;

/// <summary>Bundled sites and the external action used by both the links directory and the about page.</summary>
public static class LauncherLinks
{
    public sealed record Site(string Name, string Description, string Url, string? Icon = null);
    public sealed record Category(string Tab, string Heading, ImmutableArray<Site> Sites);

    public static readonly ImmutableArray<Category> Categories = [
        new("启动器", "游戏启动器", [
            new("PCL", "Plain Craft Launcher", "https://github.com/Meloong-Git/PCL", "pcl.png"),
            new("PCLSE", "Java 版与基岩版", SymbioLauncherSwitch.Repository, "pclse.png"),
            new("BedrockBoot", "基岩版启动器", "https://github.com/Round-Studio/BedrockBoot", "bedrockboot.png"),
            new("HMCL", "跨平台启动器", "https://hmcl.huangyuhui.net/", "hmcl.ico"),
            new("BakaXL", "Windows 启动器", "https://www.bakaxl.com/", "bakaxl.ico"),
            new("Prism Launcher", "多实例与整合包管理", "https://prismlauncher.org/", "prism.png"),
            new("PCL-CE", "PCL 社区版", "https://github.com/PCL-Community/PCL-CE", "pclce.png"),
            new("MultiMC", "独立管理多个实例", "https://multimc.org/"),
            new("Fold Craft Launcher", "在安卓上玩 Java 版", "https://fcl-team.github.io/", "fcl.png")
        ]),
        new("资源", "资源与社区", [
            new("Modrinth", "模组、光影与整合包", "https://modrinth.com/"),
            new("CurseForge", "模组与整合包下载", "https://www.curseforge.com/minecraft", "curseforge.ico"),
            new("MC 百科", "中文模组资料库", "https://www.mcmod.cn/", "mcmod.ico"),
            new("Minecraft", "游戏官网与最新资讯", "https://www.minecraft.net/zh-hans", "minecraft.png"),
            new("Minecraft Wiki", "游戏资料与教程", "https://zh.minecraft.wiki/", "wiki.png"),
            new("NameMC", "皮肤与披风", "https://namemc.com/")
        ]),
        new("工具", "实用工具", [
            new("mclo.gs", "分享与分析游戏日志", "https://mclo.gs/", "mclogs.ico"),
            new("Chunk Base", "种子地图与结构定位", "https://www.chunkbase.com/apps/seed-map"),
            new("Blockbench", "模型与动画编辑", "https://blockbench.net/", "blockbench.png"),
            new("MCreator", "可视化模组开发", "https://mcreator.net/", "mcreator.png"),
            new("Misode", "数据包生成器", "https://misode.github.io/", "misode.png"),
            new("MCStacker", "游戏指令生成器", "https://mcstacker.net/", "mcstacker.ico")
        ]),
        new("游戏核心", "加载器与服务端", [
            new("Forge", "模组加载器", "https://files.minecraftforge.net/net/minecraftforge/forge/", "forge.png"),
            new("NeoForge", "模组加载器", "https://neoforged.net/", "neoforge.png"),
            new("Fabric", "轻量模组加载器", "https://fabricmc.net/", "fabric.png"),
            new("Quilt", "模组加载器", "https://quiltmc.org/", "quilt.png"),
            new("PaperMC", "高性能插件服务端", "https://papermc.io/", "paper.png"),
            new("Purpur", "可定制的服务端", "https://purpurmc.org/", "purpur.ico")
        ])
    ];

    // Preserve the registered address verbatim, including fragments and trailing slashes.
    public static bool TryOpen(string? address, Action<string> openWebsite)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || !uri.IsWellFormedOriginalString()) return false;

        openWebsite(address);
        return true;
    }
}
