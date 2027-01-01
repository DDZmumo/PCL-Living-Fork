// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.Modern;

public enum Route
{
    Home, Install, Mod, Modpack, Map, ResourcePack, Shader, Datapack, Tasks, Favorites, Link, Join, Component,
    Launch, Java, Sync, DownloadSettings, BackupSettings, Appearance, System, Language, Experiments, Updates,
    Agent, Schematics, Worlds, Tools, Help, Logs, Links, About,
    Instances, Overview, GameOptions, GameJava, GameModify, Mods, Saves, Packs, Shaders, Screenshots, Backups, Keybindings, GamePersonal, GameAccount, InstanceSchematics, PackUpdate, Export, Clone,
    Accounts, Skins, Login, Detail, JavaDownload
}

public sealed record Destination(Route Page, string Label);
public sealed record Group(string Title, int Row, params Destination[] Pages)
{
    public static readonly Group[] All =
    [
        new("资源中心", 1, new(Route.Install,"原版游戏"), new(Route.Mod,"Mod"), new(Route.Modpack,"整合包"),
            new(Route.Map, "地图"), new(Route.Datapack,"数据包"), new(Route.ResourcePack,"资源包"), new(Route.Shader,"光影包")),
        new("收藏", 2, new Destination(Route.Favorites,"我的收藏")),
        new("联机", 3, new(Route.Link,"创建房间"), new(Route.Join,"加入房间"), new(Route.Component,"组件更新")),
        new("设置", 4, new(Route.Launch,"启动选项"), new(Route.Java,"Java"), new(Route.Sync,"游戏设置同步"),
            new(Route.DownloadSettings,"下载与资源"),new(Route.BackupSettings,"备份与还原"),new(Route.Appearance,"个性化"),
            new(Route.System,"通用"),new(Route.Language,"语言"),new(Route.Experiments,"实验功能"),new(Route.Updates,"更新")),
        new("更多", 5, new(Route.Agent,"LivingAgent"), new(Route.Schematics,"投影管理"), new(Route.Worlds,"种子探索器"),
            new(Route.Tools,"工具百宝箱"),new(Route.Help,"帮助"),new(Route.Logs,"日志"),new(Route.Links,"友情链接"), new(Route.About,"关于与鸣谢")),
        new("任务管理", 0, new Destination(Route.Tasks,"任务管理")),
        new("选择实例", 0, new Destination(Route.Instances,"游戏目录")),
        new("实例管理", 0, new(Route.Overview,"概览"), new(Route.GameOptions,"设置"), new(Route.GameAccount,"登录方式"),
            new(Route.GameJava,"Java"), new(Route.GameModify,"修改"), new(Route.Keybindings,"按键管理"), new(Route.GamePersonal,"基础设置同步"),
            new(Route.PackUpdate,"整合包更新"), new(Route.Export,"导出"), new(Route.Backups,"还原点"), new(Route.Clone,"克隆"), new(Route.Saves,"存档"), new(Route.Screenshots,"截图"),
            new(Route.Mods,"模组"), new(Route.Packs,"资源包"), new(Route.Shaders,"光影包"),
            new(Route.InstanceSchematics,"投影/原理图")),
        new("账号", 0, new(Route.Accounts,"切换账号"),new(Route.Login,"添加账号"),new(Route.Skins,"皮肤库"))
    ];

    public static Group For(Route page) => All.First(g => g.Pages.Any(p =>
        p.Page == (page == Route.JavaDownload ? Route.Java : page)));
}


// WPF FormMain.Navigate records nested pages only. Subtabs are part of the parent page.
internal sealed class ShellNavigation
{
    private readonly List<Route> history = [];
    private Route download = Route.Install;
    public Route Current { get; private set; }
    public Route Previous => history.Count == 0 ? Route.Home : history[^1];
    public static bool IsAccount(Route route) => route is Route.Accounts or Route.Login or Route.Skins;
    private static Route Parent(Route route) => route switch
    {
        >= Route.Overview and <= Route.Clone => Route.Overview,
        Route.Login or Route.Skins => Route.Accounts,
        _ => route
    };
    public static bool HasBack(Route route) => Parent(route) is Route.Overview or Route.Instances or Route.Detail or Route.Tasks or Route.JavaDownload;
    public Route ForRail(int row) => row switch
    {
        1 => download, 2 => Route.Favorites, 3 => Route.Link, 4 => Route.Launch, 5 => Route.Help, _ => Route.Home
    };

    public Route Visit(Route target)
    {
        if (target == Current) return target;
        if (target is >= Route.Install and <= Route.Datapack) download = target;
        if (!HasBack(target) && !IsAccount(target)) history.Clear();
        else if (Parent(Current) != Parent(target))
        {
            int index = history.FindLastIndex(p => Parent(p) == Parent(target));
            if (index < 0) history.Add(Current);
            else history.RemoveRange(index, history.Count - index);
        }
        return Current = target;
    }
}

/// <summary>Cancel the outgoing document before its controls are reused or replaced.</summary>
internal sealed class PageLifetime : IDisposable
{
    private CancellationTokenSource? active;
    internal CancellationToken Token { get; private set; } = new(true);

    internal void Begin(CancellationToken parent)
    {
        Dispose();
        active = CancellationTokenSource.CreateLinkedTokenSource(parent);
        Token = active.Token;
    }

    public void Dispose()
    {
        var current = Interlocked.Exchange(ref active, null);
        if (current == null) return;
        try { current.Cancel(); }
        finally { current.Dispose(); }
    }
}
