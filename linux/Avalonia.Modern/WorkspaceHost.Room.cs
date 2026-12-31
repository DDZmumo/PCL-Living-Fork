// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private void ObserveRoom(Action<TerracottaSnapshot> refresh)
    {
        var model = vm;
        var session = model.Multiplayer;
        var lifetime = Token;
        void Changed() => Dispatcher.UIThread.Post(() =>
        {
            if (!lifetime.IsCancellationRequested) refresh(session.ReadSnapshot());
        });
        void BusyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(Workbench.Working) or nameof(Workbench.Running) or
                nameof(Workbench.Selected) or nameof(Workbench.Scanning)) Changed();
        }
        session.Changed += Changed;
        model.PropertyChanged += BusyChanged;
        lifetime.Register(() =>
        {
            session.Changed -= Changed;
            model.PropertyChanged -= BusyChanged;
        });
        refresh(session.ReadSnapshot());
    }

    private async Task<bool> InstallRoomComponent()
    {
        var session = vm.Multiplayer;
        if (vm.Working || !session.ReadSnapshot().CanChangeComponent)
            throw new IOException("请先等待当前任务结束并退出联机房间。");
        var operation = DesktopTerracotta.Cached ? TerracottaOperation.Repair : TerracottaOperation.Install;
        var job = vm.JobQueue.Enqueue(new("安装陶瓦联机", async (progress, token) =>
        {
            progress.Report(new(0, 0, "正在下载并校验陶瓦联机组件…"));
            bool committed = false;
            var result = await session.ChangeComponentAsync(operation, async installation =>
            {
                await DesktopTerracotta.InstallAsync(installation);
                committed = true;
            }, token: token);
            if (committed || result == TerracottaResult.Succeeded) return;
            token.ThrowIfCancellationRequested();
            throw new IOException(session.ReadSnapshot().Failure?.Message ?? "组件正在使用，请稍后重试。");
        }, Retryable: false));
        await job.Completion;
        return job.State == DesktopJobState.Succeeded;
    }

    private void RoomComponentPage()
    {
        var ct = Token;
        var status = Hint("");
        bool checking = false;
        var notice = Hint("");
        Button verify = null!, install = null!;
        verify = AsyncBtn("校验组件", Check);
        install = AsyncBtn(DesktopTerracotta.Cached ? "重新安装" : "下载并安装", async () =>
        {
            if (vm.Multiplayer.ReadSnapshot().Room != null &&
                !await vm.Confirm("重新安装陶瓦联机", "重新安装会停止当前联机服务，是否继续？")) return;
            ct.ThrowIfCancellationRequested();
            if (await InstallRoomComponent() && !ct.IsCancellationRequested) await Check();
        }, true);
        var actions = new WrapPanel { Children = { install, verify, Btn("项目主页", () => Visit(DesktopTerracotta.ProjectUrl)) } };
        foreach (var child in actions.Children) child.Margin = new Thickness(0, 0, 7, 5);
        Add(Card(Caption("陶瓦联机  " + DesktopTerracotta.Version, "Linux x86_64"), status, actions, notice,
            Hint("安装时从 Terracotta 项目发布页下载固定版本，并核验安装包和可执行文件的 SHA-256。")));
        void RefreshComponent(TerracottaSnapshot snapshot)
        {
            install.IsVisible = verify.IsVisible = DesktopTerracotta.Supported;
            install.IsEnabled = !checking && snapshot.CanChangeComponent && !vm.Working;
            verify.IsEnabled = !checking && snapshot.IsIdle;
            notice.Text = !DesktopTerracotta.Supported ? $"当前平台为 {DesktopTarget.Current.Session}，暂未提供适配的联机组件。仍可在联机大厅检测网络。" :
                snapshot.HasActiveRoom ? "请先退出房间或取消连接，再更换组件。" :
                !snapshot.IsIdle ? "正在处理联机组件…" : snapshot.Failure?.Message;
            notice.IsVisible = !string.IsNullOrEmpty(notice.Text);
        }
        async Task Check()
        {
            if (checking || !DesktopTerracotta.Supported) return;
            checking = true;
            RefreshComponent(vm.Multiplayer.ReadSnapshot());
            status.Text = LauncherText.Get("正在校验组件…");
            try
            {
                var health = await Task.Run(() => DesktopTerracotta.VerifyAsync(ct), ct);
                ct.ThrowIfCancellationRequested();
                status.Text = LauncherText.Get(health switch
                {
                    ComponentHealth.Verified => "组件完整，可以启用。",
                    ComponentHealth.Missing => "尚未安装联机组件。",
                    _ => "本机组件校验失败，请重新安装。"
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!ct.IsCancellationRequested) status.Text = "无法读取组件，请检查目录权限。";
            }
            finally
            {
                checking = false;
                if (!ct.IsCancellationRequested) RefreshComponent(vm.Multiplayer.ReadSnapshot());
            }
        }
        ObserveRoom(RefreshComponent);
        _ = Guard(Check);
    }

    private void RoomPage()
    {
        if (vm.Page == Route.Component) { RoomComponentPage(); return; }
        var ct = Token;
        var session = vm.Multiplayer;
        bool joining = vm.Page == Route.Join;
        var halo = new LobbyHalo(Data.Motion);
        var heading = Text("", 22, true);
        var pose = new Pose(heading);
        var motion = new Motion(heading, 1, .48, .74, value => pose.Apply(value, 14 * (1 - value)));
        var detail = Text("", 13);
        var error = Text("", 12);
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        var chip = Chip("");
        var status = (TextBlock)chip.Child!;
        foreach (var label in new[] { heading, detail, error }) label.TextAlignment = TextAlignment.Center;
        foreach (var item in new Control[] { halo, heading, detail, chip, error })
            item.HorizontalAlignment = HorizontalAlignment.Center;

        bool offerDownload = !DesktopTerracotta.Cached;
        var enable = AsyncBtn(offerDownload ? "下载并启用" : "启用陶瓦联机", async () =>
        {
            if (vm.Working || !session.ReadSnapshot().IsIdle) return;
            if (!DesktopTerracotta.Cached)
            {
                if (!offerDownload && !await vm.Confirm("下载并启用", "本地陶瓦联机组件已移除。是否重新下载并启用？")) return;
                if (ct.IsCancellationRequested || !await InstallRoomComponent()) return;
            }
            if (!ct.IsCancellationRequested) await session.EnableAsync(DesktopTerracotta.StartAsync, vm.Lifetime.Token);
        }, true);
        var create = AsyncBtn("创建房间", () => session.CreateAsync(vm.Player, vm.Lifetime.Token), true);
        var code = Edit("粘贴房主分享的 U/ 房间码");
        AutomationProperties.SetName(code, "房间码");
        var paste = AsyncBtn("粘贴", async () =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new IOException("剪贴板不可用。");
            var text = await clipboard.TryGetTextAsync();
            ct.ThrowIfCancellationRequested();
            if (!DesktopTerracotta.ValidCode(text)) throw new IOException("剪贴板中没有有效的房间码。");
            code.Text = text!.Trim();
            code.CaretIndex = code.Text.Length;
        });
        var field = Pair(code, paste);
        async Task Join()
        {
            if (!DesktopTerracotta.ValidCode(code.Text)) throw new IOException("请输入有效的联机房间码。");
            await session.JoinAsync(code.Text!.Trim(), vm.Player, vm.Lifetime.Token);
        }
        Enter(code, Join);
        var join = AsyncBtn("加入房间", Join, true);
        code.TextChanged += (_, _) => join.IsEnabled = session.ReadSnapshot().IsIdle && DesktopTerracotta.ValidCode(code.Text);
        var leave = AsyncBtn("离开房间", () => session.LeaveAsync(vm.Lifetime.Token));
        var stop = AsyncBtn("停止服务", async () =>
        {
            if (!await vm.Confirm("停止联机服务", "当前联机连接将断开。") || ct.IsCancellationRequested) return;
            await session.DisableAsync(vm.Lifetime.Token);
        });
        var shareCaption = Hint("");
        var shareValue = Text("", 15, true);
        var copy = AsyncBtn("复制", () =>
        {
            if (Share(session.ReadSnapshot()) is not { } value || value != shareValue.Text)
                throw new IOException("当前房间信息已变化。");
            return Copy(value);
        });
        var ticket = Surface(Pair(Stack(shareCaption, shareValue), copy), "Picked", 12, false);
        ticket.Padding = new Thickness(12, 10);
        var quick = AsyncBtn("启动并加入", () =>
        {
            var snapshot = session.ReadSnapshot();
            if (snapshot.Room?.State != "guest-ok" || Share(snapshot) is not { } address || address != shareValue.Text)
                throw new IOException("当前房间地址已变化，请重新确认。");
            return vm.StartAsync(server: address);
        }, true);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var action in new[] { enable, create, join, quick, leave, stop })
        {
            action.Margin = new Thickness(3, 4);
            actions.Children.Add(action);
        }
        enable.Width = 170;
        enable.Height = 42;
        enable.FontSize = 15;
        enable.CornerRadius = new(21);
        var hero = Stack(halo, chip, heading, detail, error, ticket, field, actions);
        bool diagnosing = false;
        void UpdateHalo(TerracottaSnapshot snapshot)
        {
            var state = snapshot.Room?.State;
            bool online = state is "host-ok" or "guest-ok";
            bool busy = !snapshot.IsIdle || diagnosing || state is not (null or "waiting" or "exception" or "host-ok" or "guest-ok");
            halo.SetState(busy, state == "exception" || snapshot.Failure != null ? false : online ? true : null);
        }
        var diagnostics = RoomDiagnostics(active =>
        {
            diagnosing = active;
            UpdateHalo(session.ReadSnapshot());
        });
        var guide = Stack();
        var members = Stack();
        var footer = Row(Btn("联机帮助", () => Visit("https://docs.hmcl.net/multiplayer/help.html")),
            Btn("项目与许可", () => Visit(DesktopTerracotta.ProjectUrl + "#许可")), Nav("组件更新", Route.Component));
        foreach (var button in footer.Children.OfType<Button>())
        {
            button.Classes.Clear();
            button.Classes.Add("segment");
            button.Padding = new Thickness(5, 4);
        }
        var credit = Hint("Terracotta | 陶瓦联机 © Burning_TNT 与贡献者");
        credit.HorizontalAlignment = footer.HorizontalAlignment = HorizontalAlignment.Center;
        Add(RoomLayout(hero, diagnostics.View), guide, members, Stack(credit, footer));

        static string? Share(TerracottaSnapshot snapshot) => snapshot.Room?.State switch
        {
            "host-ok" when DesktopTerracotta.ValidCode(snapshot.Room.Code) => snapshot.Room.Code,
            "guest-ok" when PCL.TerracottaDiagnostics.GamePort(snapshot.Room.Address) != null => snapshot.Room.Address,
            _ => null
        };

        IReadOnlyList<TerracottaPlayer> players = [];
        (bool Host, bool Connecting, bool Running, bool Busy, string? Instance)? steps = null;
        void Refresh(TerracottaSnapshot snapshot)
        {
            var room = snapshot.Room;
            var state = room?.State;
            bool setup = room == null, waiting = state == "waiting", failed = state == "exception";
            bool online = state is "host-ok" or "guest-ok";
            bool connecting = !setup && !waiting && !failed && !online;
            bool host = waiting ? !joining : snapshot.IsHost;
            bool idle = snapshot.IsIdle;
            string? share = Share(snapshot);
            diagnostics.SetRoom(room);
            UpdateHalo(snapshot);
            chip.IsVisible = !setup;
            status.Text = online && room?.Players is { Count: > 0 } list ? LauncherText.Format("在线 · {0} 人", list.Count) :
                LauncherText.Get(online ? "在线" : failed ? "已中断" : waiting ? "陶瓦联机已就绪" : "连接中");
            string title = LauncherText.Get(setup ? idle ? "和好友一起联机" : "正在准备陶瓦联机" :
                waiting ? host ? "邀请好友来你的世界" : "加入好友的世界" : online ? host ? "房间已就绪" : "已加入房间" :
                failed ? "联机已中断" : host ? "正在开设房间" : "正在连接房主");
            if (heading.Text != title)
            {
                heading.Text = title;
                motion.To(0, true);
                motion.To(1, !Data.Motion);
            }
            detail.Text = RoomDetail(snapshot, joining);
            error.Text = snapshot.Failure?.Message ?? (online && share == null
                ? host ? "尚未收到有效房间码，请稍后重试。" : "陶瓦没有返回可用的本机转发地址，请重新加入房间。" : null);
            error.IsVisible = !string.IsNullOrEmpty(error.Text);
            enable.IsVisible = setup && DesktopTerracotta.Supported;
            if (setup) offerDownload = !DesktopTerracotta.Cached;
            enable.Content = LauncherText.Get(offerDownload ? "下载并启用" : "启用陶瓦联机");
            enable.IsEnabled = idle && !vm.Working;
            create.IsVisible = waiting && host;
            join.IsVisible = field.IsVisible = waiting && !host;
            join.IsEnabled = idle && DesktopTerracotta.ValidCode(code.Text);
            stop.IsVisible = !setup;
            leave.IsVisible = connecting || online || failed;
            leave.Content = LauncherText.Get(failed ? "返回大厅" : connecting ? "取消连接" : "离开房间");
            create.IsEnabled = field.IsEnabled = stop.IsEnabled = leave.IsEnabled = copy.IsEnabled = idle;
            ticket.IsVisible = online && share != null;
            shareValue.Text = share;
            shareCaption.Text = LauncherText.Get(host ? "房间码" : "直连地址");
            quick.IsVisible = state == "guest-ok" && share != null && !vm.Running && vm.Account != null &&
                vm.Selected is { Problem: null } game && !game.Version.StartsWith("1.19");
            quick.IsEnabled = idle && !vm.Working && !vm.Scanning;
            guide.IsVisible = waiting || connecting;
            var next = (host, connecting, vm.Running, !idle || vm.Working || vm.Scanning, vm.Selected?.Id);
            if (guide.IsVisible && steps != next)
            {
                steps = next;
                guide.Children.Clear();
                guide.Children.Add(RoomGuide(host, connecting, next.Item4));
            }
            var current = online && room?.Players != null ? room.Players : Array.Empty<TerracottaPlayer>();
            members.IsVisible = current.Count != 0;
            if (!players.SequenceEqual(current))
            {
                players = current;
                members.Children.Clear();
                if (current.Count != 0) members.Children.Add(RoomMembers(current));
            }
        }
        ObserveRoom(Refresh);
    }
}
