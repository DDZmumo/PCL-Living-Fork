// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using System.Text.RegularExpressions;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{

    private async Task SignIn()
    {
        RequireIdle();
        var accepting = true;
        MicrosoftSession? account = null;
        var progress = new Progress<DevicePrompt>(value =>
        {
            if (!accepting || !vm.Working) return;
            vm.Prompt = value;
            if (vm.Page == Route.Login) vm.Redraw();
        });
        await vm.Job("Microsoft 登录", async (_, ct) => account = await MicrosoftSession.SignIn(progress, ct), () =>
        {
            signedAccounts.RemoveAll(entry => entry.Id == account!.Id);
            signedAccounts.Add(account!);
            focusedAccount = null;
            vm.Account = account;
            vm.Player = account!.Name;
            Data.HintBuy = true;
            vm.Save();
            vm.LoadAvatar(null);
            if (vm.Page == Route.Login) Go(Route.Accounts);
            return Task.CompletedTask;
        }, false);
        accepting = false;
        vm.Prompt = null;
        if (vm.Page == Route.Login) vm.Redraw();
    }

    private StackPanel Diagnostics(Action<bool, bool?>? activity = null)
    {
        var ct = Token;
        var output = Stack();
        var check = new Button { Content = "开始检测", Classes = { "slim" }, MinWidth = 88 };
        CancellationTokenSource? request = null;
        check.Click += async (_, _) =>
        {
            if (request != null) { request.Cancel(); return; }
            using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
            request = run;
            check.Content = "取消检测";
            output.Children.Clear();
            activity?.Invoke(true, null);
            bool? completed = null;
            try
            {
                var report = await PCL.TerracottaDiagnostics.AssessAsync(run.Token);
                run.Token.ThrowIfCancellationRequested();
                output.Children.Add(Caption(report.Title, report.Advice));
                completed = true;
                foreach (var line in report.Checks) output.Children.Add(Pair(Hint(line.Label), Text(line.Value, 13)));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { completed = false; if (!ct.IsCancellationRequested) vm.Notify(ex.Message); }
            finally
            {
                request = null;
                check.Content = "重新检测";
                if (!ct.IsCancellationRequested) activity?.Invoke(false, completed);
            }
        };
        var icon = Glyph("M1,12 H6 L9,3 15,21 18,12 H23");
        var section = Stack(Pair(Row(icon, Text("网络诊断", 16, true)), check),
            Hint("点击后访问陶瓦公共节点和多个公共 STUN 服务，使用 NatTypeTester 检测 NAT 类型。不修改网络设置。"), output);
        section.Spacing = 7;
        return section;
    }

    private Action<string> LobbyTitle(TextBlock title)
    {
        var pose = new Pose(title);
        var motion = new Motion(title, 1, .48, .74, t => pose.Apply(t, 14 * (1 - t)));
        return text =>
        {
            if (title.Text == text) return;
            title.Text = text;
            motion.To(0, true);
            motion.To(1, !Data.Motion);
        };
    }

    private Control Lobby(bool installed)
    {
        var ct = Token;
        var ring = new LobbyHalo(Data.Motion) { Margin = new Thickness(0, 9, 0, 5) };
        var header = Text("", 22, true);
        var title = LobbyTitle(header);
        title("和好友一起联机");
        var subtitle = Text(installed ? "启动本地联机组件后，即可创建或加入房间。" : "陶瓦联机为可选组件，下载启用后即可创建或加入房间。", 13);
        var ready = subtitle.Text;
        bool starting = false, testing = false;
        var enable = AsyncBtn(installed ? "启动联机服务" : "下载并启用", async () =>
        {
            if (vm.Working) { vm.Notify("请先等待当前任务结束。"); return; }
            starting = true;
            ring.SetState(true);
            title("正在准备陶瓦联机");
            subtitle.Text = installed ? "正在启动本地联机组件…" : "正在下载并校验陶瓦联机组件…";
            bool? outcome = null;
            try
            {
                if (!installed) await vm.Job("安装陶瓦联机", (_, token) => TerracottaConnection.InstallAsync(token));
                if (ct.IsCancellationRequested || vm.Connection != null) return;
                if (!TerracottaConnection.Installed)
                {
                    if (vm.JobDetail != "已取消") outcome = false;
                    return;
                }
                vm.Connection = await TerracottaConnection.StartAsync(ct);
                outcome = true;
                if (!ct.IsCancellationRequested) vm.Redraw();
            }
            catch (OperationCanceledException) { throw; }
            catch { outcome = false; throw; }
            finally
            {
                starting = false;
                if (!ct.IsCancellationRequested)
                {
                    ring.SetState(testing, outcome);
                    title(outcome == false ? "联机组件启动失败" : "和好友一起联机");
                    subtitle.Text = outcome == false ? "请检查组件或网络后重试。" : ready;
                }
            }
        }, true);
        if (!TerracottaConnection.Supported)
        {
            subtitle.Text = "此平台尚无对应的联机组件。仍可进行网络诊断。";
            enable.IsVisible = false;
        }
        enable.Width = 170; enable.Height = 42;
        enable.FontSize = 15;
        enable.CornerRadius = new(21);
        enable.Margin = new Thickness(0, 17, 0, 21);
        foreach (var control in new Control[] { ring, header, subtitle, enable }) control.HorizontalAlignment = HorizontalAlignment.Center;
        var diagnostics = Diagnostics((working, completed) =>
        {
            testing = working;
            if (!starting) ring.SetState(working, completed);
        });
        diagnostics.Margin = new Thickness(0, 13, 0, 0);
        var stack = Stack(ring, header, subtitle, enable, Divider(), diagnostics);
        stack.Spacing = 6;
        return new GlassPanel { Child = stack, CornerRadius = new(20), Padding = new Thickness(25, 26, 25, 19) };
    }

    private void RoomPage()
    {
        if (vm.Page == Route.Component)
        {
            if (!TerracottaConnection.Supported)
            {
                Add(Card(Caption("陶瓦联机", $"当前预览版尚未接入 {DesktopTarget.Current.Session} 的联机组件。"),
                    Btn("项目主页", () => Visit("https://github.com/burningtnt/Terracotta"))));
                return;
            }
            var installed = TerracottaConnection.Installed;
            Add(Card(Caption("陶瓦联机  0.4.2", "Linux x86_64  ·  " + (installed ? "已安装" : "未安装")),
                Hint("组件由 Terracotta 提供。安装时将从项目发布页获取程序并核验 SHA-256。"),
                Row(AsyncBtn(installed ? "重新安装" : "下载并安装", () =>
                {
                    if (vm.Connection != null) throw new IOException("请先停止联机服务。");
                    return vm.Job("安装陶瓦联机", (_, ct) => TerracottaConnection.InstallAsync(ct));
                }, true), Btn("项目主页", () => Visit("https://github.com/burningtnt/Terracotta")))));
            return;
        }
        if (vm.Connection is not { } service)
        {
            var attribution = Hint("Terracotta | 陶瓦联机  © Burning TNT 与贡献者");
            var links = Row(Btn("联机帮助", () => Go(Route.Help)), Hint("·"), Btn("项目与许可", () => Visit("https://github.com/burningtnt/Terracotta")));
            links.Spacing = 0;
            foreach (var b in links.Children.OfType<Button>())
            {
                b.Classes.Clear(); b.Classes.Add("segment");
                b.Padding = new Thickness(6, 4);
                b.FontSize = 12.5;
            }
            links.HorizontalAlignment = attribution.HorizontalAlignment = HorizontalAlignment.Center;
            var credits = Stack(attribution, links);
            credits.Spacing = 2;
            credits.Margin = new Thickness(0, 6, 0, 0);
            Add(Lobby(TerracottaConnection.Installed), credits);
            return;
        }
        var ct = Token;
        var state = Hint("正在读取联机状态…");
        var halo = new LobbyHalo(Data.Motion);
        var headline = Text("", 22, true);
        var setTitle = LobbyTitle(headline);
        var chip = Chip("陶瓦联机已就绪");
        foreach (var item in new Control[] { halo, state, headline, chip }) item.HorizontalAlignment = HorizontalAlignment.Center;
        state.TextAlignment = Avalonia.Media.TextAlignment.Center;
        var statusLabel = (TextBlock)chip.Child!;
        var details = Stack();
        var code = Edit("粘贴好友分享的房间码");
        Task Join() => service.JoinAsync(code.Text ?? "", vm.Player, ct);
        Enter(code, Join);
        var create = Card(Pair(Caption("创建房间", "进入游戏并将单人世界开放至局域网。"),
            AsyncBtn("创建房间", () => service.CreateAsync(vm.Player, ct), true)));
        var join = Card(Caption("加入好友", "请确认房间码的分享者可信。"), Pair(code, AsyncBtn("加入", Join, true)));
        var leave = AsyncBtn("离开房间", () => service.LeaveAsync(ct));
        create.IsVisible = join.IsVisible = leave.IsVisible = false;
        var commands = Row(leave, AsyncBtn("停止服务", async () =>
        {
            if (!await vm.Confirm("停止联机服务", "当前联机连接将断开。")) return;
            vm.Connection = null;
            await service.StopAsync();
            vm.Redraw();
        }));
        commands.HorizontalAlignment = HorizontalAlignment.Center;
        Add(Card(halo, chip, headline, state, details, commands), create, join, Card(Diagnostics()));
        async Task<TerracottaRoom> ReadRoom()
        {
            try { return await service.ReadAsync(ct); }
            catch when (!ct.IsCancellationRequested)
            {
                halo.SetState(false, false);
                setTitle("联机已中断");
                state.Text = "无法读取联机状态，请重新启动联机服务。";
                statusLabel.Text = "已中断";
                details.Children.Clear();
                create.IsVisible = join.IsVisible = leave.IsVisible = false;
                throw;
            }
        }
        _ = Guard(async () =>
        {
            while (!ct.IsCancellationRequested && vm.Connection == service)
            {
                var room = await ReadRoom();
                ct.ThrowIfCancellationRequested();
                var idle = room.State == "waiting";
                bool online = room.State is "guest-ok" or "host-ok";
                bool failed = room.State == "exception";
                halo.SetState(!idle && !online && !failed, online ? true : failed ? false : null);
                statusLabel.Text = idle ? "陶瓦联机已就绪" : online ? "在线" : failed ? "已中断" : "连接中";
                setTitle(room.State switch
                {
                    "waiting" => vm.Page == Route.Join ? "加入好友的世界" : "邀请好友来你的世界",
                    "host-scanning" or "host-starting" => "正在开设房间",
                    "guest-connecting" or "guest-starting" => "正在连接房主",
                    "host-ok" => "房间已就绪",
                    "guest-ok" => "已加入房间",
                    _ => "联机已中断"
                });
                state.Text = room.State switch
                {
                    "waiting" => vm.Page == Route.Join ? "粘贴房主分享的房间码，即可加入对方的世界。" :
                        "在游戏中对局域网开放存档后创建房间，再把房间码发给好友。",
                    "host-scanning" => "正在查找已对局域网开放的 Minecraft 存档…",
                    "host-starting" => "已找到存档，正在创建房间…",
                    "host-ok" => "把房间码发给好友，对方在陶瓦、HMCL 或 PCL CE 中输入即可加入。",
                    "guest-connecting" => "正在联系房主，等待房间响应…",
                    "guest-starting" => "正在建立联机通道…",
                    "guest-ok" => "在 Minecraft 的多人游戏中添加下面的地址，或直接从列表进入。",
                    "exception" => room.Error switch
                    {
                        0 => "无法联系房主，请确认房间码和房间状态。",
                        1 => "与房主的连接已中断。",
                        2 or 3 => "联机组网进程已退出。请校验组件后重试。",
                        4 => "房主的游戏端口已断开。请重新对局域网开放存档。",
                        5 => "请双方核对陶瓦版本后重试。",
                        _ => "联机会话异常。"
                    },
                    _ => $"联机状态  ·  {room.State}"
                };
                create.IsVisible = idle && vm.Page == Route.Link;
                join.IsVisible = idle && vm.Page == Route.Join;
                leave.IsVisible = !idle;
                details.Children.Clear();
                if (room.Error is not null and not 0) details.Children.Add(Hint("错误码 " + room.Error));
                if (room.State == "host-ok" && !string.IsNullOrWhiteSpace(room.Code))
                    details.Children.Add(Pair(Text(room.Code), AsyncBtn("复制房间码", () => Copy(room.Code))));
                if (room.State == "guest-ok" && !string.IsNullOrWhiteSpace(room.Address))
                {
                    details.Children.Add(Pair(Text(room.Address), AsyncBtn("复制地址", () => Copy(room.Address))));
                    if (vm.Account != null && vm.Selected != null && !vm.Selected.Version.StartsWith("1.19"))
                        details.Children.Add(AsyncBtn("启动并加入", () => vm.StartAsync(server: room.Address)));
                }
                if (room.Players is { Length: > 0 }) details.Children.Add(Hint("成员  ·  " + string.Join("、", room.Players.Select(p => p.Name))));
                await Task.Delay(1600, ct);
            }
        });
    }
}
