// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static string RoomDetail(TerracottaSnapshot snapshot, bool joining)
    {
        string difficulty = LauncherText.Get(DesktopTerracotta.Difficulty(snapshot.Difficulty));
        if (!snapshot.IsIdle) return LauncherText.Get(snapshot.Operation switch
        {
            TerracottaOperation.Enable => "正在准备陶瓦联机组件…",
            TerracottaOperation.Create => "正在发起建房…",
            TerracottaOperation.Join => "正在加入房间…",
            TerracottaOperation.Leave => "正在返回大厅…",
            TerracottaOperation.Disable => "正在停止联机服务…",
            _ => "正在下载并校验陶瓦联机组件…"
        });
        return snapshot.Room?.State switch
        {
            null when !DesktopTerracotta.Supported =>
                $"当前平台为 {DesktopTarget.Current.Session}，暂未提供适配的联机组件。仍可检测网络。",
            null => LauncherText.Get(DesktopTerracotta.Cached ?
                "组件已在本机，启用后即可创建或加入房间。" : "陶瓦联机为可选组件，下载启用后即可创建或加入房间。"),
            "waiting" => LauncherText.Get(joining ? "粘贴房主分享的房间码，即可加入对方的世界。" :
                "在游戏中对局域网开放存档后创建房间，再把房间码发给好友。"),
            "host-scanning" => LauncherText.Get("正在查找已对局域网开放的 Minecraft 存档…"),
            "host-starting" => LauncherText.Get("已找到存档，正在创建房间…"),
            "host-ok" => LauncherText.Get("把房间码发给好友，对方在陶瓦、HMCL 或 PCL CE 中输入即可加入。"),
            "guest-connecting" => LauncherText.Get("正在联系房主，等待房间响应…"),
            "guest-starting" => LauncherText.Format("正在建立联机通道 · 直连难度：{0}", difficulty) +
                (snapshot.Difficulty == "TOUGH" ? LauncherText.Get("。若连接超时，可尝试交换房主或更换网络。") : ""),
            "guest-ok" => (snapshot.Difficulty == null ? "" : LauncherText.Format("直连难度：{0}。", difficulty)) +
                LauncherText.Get("在 Minecraft 的多人游戏中添加下面的地址，或直接从列表进入。"),
            "exception" => LauncherText.Get(DesktopTerracotta.Failure(snapshot.Room.Error)),
            _ => LauncherText.Get("正在等待陶瓦联机返回状态…")
        };
    }

    private Control RoomGuide(bool host, bool connecting, bool busy)
    {
        var choose = Nav("选择实例", Route.Instances);
        choose.IsEnabled = !busy && !vm.Running;
        var play = AsyncBtn("启动游戏", () => vm.StartAsync());
        play.IsEnabled = !busy && vm.Selected is { Problem: null };
        play.IsVisible = !vm.Running;
        static Control Step(string number, string advice, Control? action = null)
        {
            var text = Text(advice, 13);
            var dot = Text(number, 12, true);
            dot.HorizontalAlignment = HorizontalAlignment.Center;
            var circle = Surface(dot, "Picked", 13, false);
            circle.Width = circle.Height = 26;
            circle.VerticalAlignment = VerticalAlignment.Center;
            return Leading(circle, action == null ? text : Pair(text, action));
        }
        return host ? Card(Caption("开房准备", "按顺序完成，陶瓦会自动找到你对局域网开放的世界。"),
            Step("1", vm.Selected == null ? "尚未选择游戏实例" : LauncherText.Get("当前实例 · ") + vm.Selected.Id, choose),
            Step("2", vm.Running ? "游戏运行中 · 进入存档后按 Esc，选择「对局域网开放」" :
                "启动游戏，进入存档后按 Esc，选择「对局域网开放」", play),
            Step("3", connecting ? "正在等待陶瓦联机返回状态…" : "点击上方“创建房间”，陶瓦会生成房间码")) :
            Card(Caption("加入好友的房间", "支持独立陶瓦、HMCL 与 PCL CE 创建的标准 U/ 房间码。"),
            Step("1", "向房主索要以 U/ 开头的房间码"),
            Step("2", connecting ? "正在连接房主" : "粘贴到上方输入框，点击“加入房间”"),
            Step("3", vm.Running ? "游戏运行中 · 加入后在多人游戏列表中进入房间" :
                "加入后启动游戏，在多人游戏列表中进入房间", play));
    }

    private static Control RoomMembers(IReadOnlyList<TerracottaPlayer> players)
    {
        var list = Stack(Pair(Text("房间成员", 16, true), Chip(LauncherText.Format("{0} 人", players.Count))));
        foreach (var player in players)
        {
            string name = string.IsNullOrWhiteSpace(player.Name) ? LauncherText.Get("玩家") : player.Name.Trim();
            var initial = Text(System.Globalization.StringInfo.GetNextTextElement(name), 14, true);
            initial.HorizontalAlignment = HorizontalAlignment.Center;
            var disc = Surface(initial, "Picked", 17, false);
            disc.Width = disc.Height = 34;
            var identity = Stack(SingleLine(name, 14, true));
            if (!string.IsNullOrWhiteSpace(player.Vendor)) identity.Children.Add(SingleLine(player.Vendor, 12));
            identity.Spacing = 2;
            var role = player.Kind switch { "HOST" => "房主", "LOCAL" => "本机", _ => "成员" };
            list.Children.Add(Divider());
            list.Children.Add(Leading(disc, Pair(identity, Chip(role, 12, player.Kind == "HOST"))));
        }
        return Card(list);
    }
}
