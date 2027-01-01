// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class MultiplayerPages : WorkspacePage
{
    private string RoomDetail(TerracottaSnapshot snapshot, bool joining)
    {
        string difficulty = LauncherText.Get(DesktopTerracotta.Difficulty(snapshot.Difficulty));
        if (!snapshot.IsIdle) return LauncherText.Get(snapshot.Operation switch
        {
            TerracottaOperation.Enable => "正在准备陶瓦联机组件…",
            TerracottaOperation.Create => "正在发起建房…",
            TerracottaOperation.Join => "正在加入房间…",
            TerracottaOperation.Leave => "正在返回大厅…",
            TerracottaOperation.Disable => "正在停止联机服务…",
            TerracottaOperation.Repair => "正在修复陶瓦联机组件…",
            TerracottaOperation.UseBundled => LauncherText.Format("正在改回陶瓦联机 {0}…", vm.Rooms.Version),
            TerracottaOperation.Uninstall => "正在卸载陶瓦联机组件…",
            _ => "正在下载并校验陶瓦联机组件…"
        });
        return snapshot.Room?.State switch
        {
            null when !vm.Rooms.Supported =>
                $"当前平台为 {vm.Services.Capabilities.Session}，暂未提供适配的联机组件。仍可检测网络。",
            null => LauncherText.Get(vm.Rooms.Cached ?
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

    private (Control View, Action<bool, bool, bool, string> Update) RoomGuide(bool host)
    {
        var choose = Nav("选择实例", Route.Instances);
        var play = AsyncBtn("启动游戏", () => vm.StartAsync());
        var steps = new List<Action<string, bool, bool>>();
        Control Step(string title, Control? action = null)
        {
            var caption = Text(title);
            var note = Hint("");
            var labels = Stack(caption, note);
            labels.Spacing = 2;
            labels.Margin = new(0, 10, 0, 10);
            var number = Text((steps.Count + 1).ToString(), 13, true);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            var tick = Glyph("M6.5,12.5 L10.5,16.5 L17.5,8");
            tick.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("GlassOnAccent"));
            tick.Width = 13;
            tick.Height = 11;
            tick.Margin = default;
            tick.StrokeThickness = 2.4;
            tick.HorizontalAlignment = HorizontalAlignment.Center;
            var fill = new Border { CornerRadius = new(14), Child = tick };
            fill.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassAccent"));
            var ring = new Border { CornerRadius = new(14), BorderThickness = new Thickness(1.5) };
            ring.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("GlassAccent"));
            var marker = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center,
                Children = { ring, number, fill } };
            var scale = new ScaleTransform();
            tick.RenderTransform = scale;
            var motion = new Motion(marker, 0, .42, .6, t =>
            {
                fill.Opacity = Motion.Unit(t);
                number.Opacity = 1 - fill.Opacity;
                scale.ScaleX = scale.ScaleY = .5 + .5 * Math.Clamp(t, 0, 1.15);
            });
            bool? previous = null;
            steps.Add((advice, current, done) =>
            {
                note.Text = LauncherText.Get(advice);
                caption.FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal;
                caption.Opacity = current || done ? 1 : .66;
                ring.Opacity = current || done ? 1 : .25;
                if (previous == done) return;
                motion.To(done ? 1 : 0, previous == null || !Data.Motion);
                previous = done;
            });
            var row = Leading(marker, action == null ? labels : Pair(labels, action), 14);
            row.MinHeight = 62;
            return row;
        }
        var plate = host
            ? Card(Caption("开房准备", "按顺序完成，陶瓦会自动找到你对局域网开放的世界。"),
                Step("选择游戏实例", choose), Divider(), Step("进入存档并对局域网开放", play), Divider(), Step("创建房间并分享房间码"))
            : Card(Caption("加入好友的房间", "支持独立陶瓦、HMCL 与 PCL CE 创建的标准 U/ 房间码。"),
                Step("获取房间码"), Divider(), Step("粘贴并加入"), Divider(), Step("进入多人游戏", play));
        if (plate.Child is StackPanel stack) stack.Spacing = 0;
        void Update(bool connecting, bool busy, bool hasCode, string activity)
        {
            bool chosen = vm.Selected != null, running = vm.Running;
            choose.IsEnabled = !busy && !running;
            play.IsEnabled = !busy && vm.Selected is { Problem: null };
            play.IsVisible = !running;
            if (host)
            {
                steps[0](vm.Selected == null ? "尚未选择游戏实例" : LauncherText.Get("当前实例 · ") + vm.Selected.Id, !chosen, chosen);
                steps[1](running ? "游戏运行中 · 进入存档后按 Esc，选择「对局域网开放」" :
                    "启动游戏，进入存档后按 Esc，选择「对局域网开放」", chosen && !running && !connecting, running);
                steps[2](connecting ? activity : "点击上方“创建房间”，陶瓦会生成房间码", connecting || chosen && running, false);
            }
            else
            {
                steps[0]("向房主索要以 U/ 开头的房间码", !hasCode && !connecting, hasCode || connecting);
                steps[1](connecting ? activity : "粘贴到上方输入框，点击“加入房间”", hasCode || connecting, false);
                steps[2](running ? "游戏运行中 · 加入后在多人游戏列表中进入房间" :
                    "加入后启动游戏，在多人游戏列表中进入房间", false, running);
            }
        }
        return (plate, Update);
    }

    private static Control RoomMembers(IReadOnlyList<TerracottaPlayer> players)
    {
        var list = Stack(Pair(Text("房间成员", 16, true), Chip(LauncherText.Format("{0} 人", players.Count))));
        foreach (var player in players)
        {
            string name = string.IsNullOrWhiteSpace(player.Name) ? LauncherText.Get("玩家") : player.Name.Trim();
            var initial = Text(System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant(), 14, true);
            initial.HorizontalAlignment = HorizontalAlignment.Center;
            var disc = Surface(initial, "Picked", 17, false);
            disc.Width = disc.Height = 34;
            var identity = Stack(SingleLine(name, 14, true));
            if (!string.IsNullOrWhiteSpace(player.Vendor)) identity.Children.Add(SingleLine(player.Vendor, 12));
            identity.Spacing = 2;
            var role = player.Kind switch { "HOST" => "房主", "LOCAL" => "本机", _ => "成员" };
            list.Children.Add(Divider());
            var row = Leading(disc, Pair(identity, Chip(role, 12, player.Kind == "HOST")));
            row.MinHeight = 54;
            list.Children.Add(row);
        }
        return Card(list);
    }
}
