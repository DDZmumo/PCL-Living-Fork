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
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class MultiplayerPages : WorkspacePage
{
    internal MultiplayerPages(WorkspacePages pages) : base(pages) { }

    private void ObserveRoom(Action<TerracottaSnapshot> refresh)
    {
        var model = vm;
        var session = model.Multiplayer;
        var lifetime = Token;
        int pending = 0;
        void Changed()
        {
            if (lifetime.IsCancellationRequested || Interlocked.Exchange(ref pending, 1) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref pending, 0);
                if (!lifetime.IsCancellationRequested) refresh(session.ReadSnapshot());
            });
        }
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

    private DesktopJobItem? roomJob;

    private async Task<bool> InstallRoomComponent(RoomUpdate? update = null, bool enable = false)
    {
        var session = vm.Multiplayer;
        if (vm.Working || !session.ReadSnapshot().CanChangeComponent)
            throw new IOException("请先等待当前任务结束并退出联机房间。");
        var job = roomJob = vm.JobQueue.Enqueue(vm.Rooms.ComponentJob(session, update, enable));
        try { await job.Completion; }
        finally { if (roomJob == job) roomJob = null; }
        return job.State == DesktopJobState.Succeeded;
    }

    private void RoomComponentPage()
    {
        if (vm.Rooms.SupportsUpdates) { RoomComponentUpdates(); return; }
        var ct = Token;
        var status = Hint("");
        var healthDot = new Border { Width = 8, Height = 8, CornerRadius = new(4), Background = Brushes.SlateGray };
        var healthLine = Leading(healthDot, status, 8);
        var reveal = new StatusEntrance(healthLine);
        var progress = new ProgressBar { Height = 3, IsVisible = false };
        progress.DetachedFromVisualTree += (_, _) => progress.IsIndeterminate = false;
        bool checking = false;
        var notice = Hint("");
        Button verify = null!, install = null!;
        verify = AsyncBtn("校验组件", Check);
        install = AsyncBtn(vm.Rooms.Cached ? "重新安装" : "下载并安装", async () =>
        {
            if (vm.Multiplayer.ReadSnapshot().Room != null &&
                !await vm.Confirm("重新安装陶瓦联机", "重新安装会停止当前联机服务，是否继续？")) return;
            ct.ThrowIfCancellationRequested();
            if (await InstallRoomComponent() && !ct.IsCancellationRequested) await Check();
        }, true);
        var actions = new WrapPanel { Children = { install, verify, Btn("项目主页", () => Visit(DesktopTerracotta.ProjectUrl)) } };
        foreach (var child in actions.Children) child.Margin = new Thickness(0, 0, 7, 5);
        Add(Card(Pair(Caption("陶瓦联机", vm.Rooms.Supported ? "启动器适配版本 · Linux x86_64" : vm.Services.Capabilities.Session), Chip(vm.Rooms.Version, 13, true)),
            healthLine, progress, actions, notice,
            Hint("安装时从 Terracotta 项目发布页下载固定版本，并核验安装包和可执行文件的 SHA-256。")));
        void RefreshComponent(TerracottaSnapshot snapshot)
        {
            install.IsVisible = verify.IsVisible = vm.Rooms.Supported;
            install.IsEnabled = !checking && snapshot.CanChangeComponent && !vm.Working;
            verify.IsEnabled = !checking && snapshot.IsIdle;
            progress.IsVisible = progress.IsIndeterminate = Data.Motion && (checking || !snapshot.IsIdle);
            if (!vm.Rooms.Supported) status.Text = LauncherText.Get("当前平台暂不支持此版本。");
            notice.Text = !vm.Rooms.Supported ? $"当前平台为 {vm.Services.Capabilities.Session}，暂未提供适配的联机组件。仍可在联机大厅检测网络。" :
                snapshot.HasActiveRoom ? "请先退出房间或取消连接，再更换组件。" :
                !snapshot.IsIdle ? "正在处理联机组件…" : snapshot.Failure?.Message;
            notice.IsVisible = !string.IsNullOrEmpty(notice.Text);
        }
        async Task Check()
        {
            if (checking || !vm.Rooms.Supported) return;
            checking = true;
            RefreshComponent(vm.Multiplayer.ReadSnapshot());
            status.Text = LauncherText.Get("正在校验组件…");
            healthDot.Background = Brushes.SlateGray;
            try
            {
                var health = await Task.Run(() => vm.Rooms.VerifyAsync(ct), ct);
                ct.ThrowIfCancellationRequested();
                healthDot.Background = health switch
                {
                    ComponentHealth.Verified => Brushes.SeaGreen,
                    ComponentHealth.Missing => Brushes.DarkGoldenrod,
                    _ => Brushes.IndianRed
                };
                status.Text = LauncherText.Get(health switch
                {
                    ComponentHealth.Verified => "组件完整，可以启用。",
                    ComponentHealth.Missing => "尚未安装联机组件。",
                    _ => "本机组件校验失败，请重新安装。"
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!ct.IsCancellationRequested)
                {
                    healthDot.Background = Brushes.IndianRed;
                    status.Text = "无法读取组件，请检查目录权限。";
                }
            }
            finally
            {
                checking = false;
                if (!ct.IsCancellationRequested)
                {
                    RefreshComponent(vm.Multiplayer.ReadSnapshot());
                    reveal.Play(Data.Motion, healthLine);
                }
            }
        }
        ObserveRoom(RefreshComponent);
        _ = Guard(Check);
    }

    internal void RoomPage()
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
        var status = SingleLine("", 12, true);
        var lamp = new Border { Width = 7, Height = 7, CornerRadius = new(4) };
        var chip = Surface(Row(lamp, status), "GlassSelected", 14, false);
        chip.Padding = new(12, 5);
        foreach (var label in new[] { heading, detail, error }) label.TextAlignment = TextAlignment.Center;
        foreach (var item in new Control[] { halo, heading, detail, chip, error })
            item.HorizontalAlignment = HorizontalAlignment.Center;

        bool offerDownload = !vm.Rooms.Cached;
        var enable = AsyncBtn(offerDownload ? "下载并启用" : "启用陶瓦联机", async () =>
        {
            if (vm.Working || !session.ReadSnapshot().IsIdle) return;
            if (vm.Rooms.SupportsUpdates)
            {
                await InstallRoomComponent(enable: true);
                return;
            }
            if (!vm.Rooms.Cached)
            {
                if (!offerDownload && !await vm.Confirm("下载并启用", "本地陶瓦联机组件已移除。是否重新下载并启用？")) return;
                if (ct.IsCancellationRequested || !await InstallRoomComponent()) return;
            }
            if (!ct.IsCancellationRequested) await session.EnableAsync(vm.Rooms.StartAsync, vm.Lifetime.Token);
        }, true);
        var cancel = Btn("取消", () =>
        {
            if (roomJob is { CanCancel: true } job) vm.JobQueue.Cancel(job);
        });
        var create = AsyncBtn("创建房间", () => session.CreateAsync(vm.Player, vm.Lifetime.Token), true);
        var code = Edit("粘贴房主分享的 U/ 房间码");
        code.MaxLength = 512;
        code.Height = 44;
        code.FontSize = 15;
        AutomationProperties.SetName(code, "房间码");
        var paste = AsyncBtn("粘贴", async () =>
        {
            var clipboard = TopLevel.GetTopLevel(deck)?.Clipboard ?? throw new IOException("剪贴板不可用。");
            var text = await clipboard.TryGetTextAsync();
            ct.ThrowIfCancellationRequested();
            if (!DesktopTerracotta.ValidCode(text)) throw new IOException("剪贴板中没有有效的房间码。");
            code.Text = text!.Trim();
            code.CaretIndex = code.Text.Length;
        });
        var field = Pair(code, paste);
        paste.MinWidth = 80;
        paste.Height = 44;
        field.MaxWidth = 500;
        async Task Join()
        {
            if (!session.ReadSnapshot().IsIdle || ct.IsCancellationRequested) return;
            if (!DesktopTerracotta.ValidCode(code.Text)) throw new IOException("请输入有效的联机房间码。");
            await session.JoinAsync(code.Text!.Trim(), vm.Player, vm.Lifetime.Token);
        }
        Enter(code, Join);
        var join = AsyncBtn("加入房间", Join, true);
        var leave = AsyncBtn("离开房间", () => session.LeaveAsync(vm.Lifetime.Token));
        var stop = AsyncBtn("停止服务", async () =>
        {
            if (!await vm.Confirm("停止联机服务", "当前联机连接将断开。") || ct.IsCancellationRequested) return;
            await session.DisableAsync(vm.Lifetime.Token);
        });
        var shareCaption = Hint("");
        var shareValue = Text("", 15, true);
        int copyRevision = 0;
        Button copy = null!;
        var copyMotion = new StatusEntrance(shareValue);
        copy = AsyncBtn("复制", async () =>
        {
            if (Share(session.ReadSnapshot()) is not { } value || value != shareValue.Text)
                throw new IOException("当前房间信息已变化。");
            await Copy(value);
            if (ct.IsCancellationRequested || value != shareValue.Text) return;
            int revision = ++copyRevision;
            copy.Content = LauncherText.Get("已复制");
            copyMotion.Play(Data.Motion, shareValue);
            await Task.Delay(1600, ct);
            if (revision == copyRevision) copy.Content = LauncherText.Get("复制");
        });
        copy.MinWidth = 80;
        var ticket = Surface(Pair(Stack(shareCaption, shareValue), copy), "GlassSelected", 14);
        ticket.MaxWidth = 500;
        ticket.Padding = new Thickness(20, 12, 12, 12);
        var quick = AsyncBtn("启动并加入", () =>
        {
            var snapshot = session.ReadSnapshot();
            if (snapshot.Room?.State != "guest-ok" || Share(snapshot) is not { } address || address != shareValue.Text)
                throw new IOException("当前房间地址已变化，请重新确认。");
            return vm.StartAsync(server: address);
        }, true);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var action in new[] { enable, cancel, create, join, quick, leave, stop })
        {
            action.Margin = new Thickness(3, 4);
            actions.Children.Add(action);
        }
        foreach (var primary in new[] { enable, create, join, quick })
        {
            primary.MinWidth = 172;
            primary.Height = 42;
            primary.FontSize = 15;
            primary.CornerRadius = new(21);
        }
        var hero = Stack(halo, chip, heading, detail, error, ticket, field, actions);
        bool diagnosing = false;
        bool? diagnosis = null;
        void UpdateHalo(TerracottaSnapshot snapshot)
        {
            var state = snapshot.Room?.State;
            bool online = state is "host-ok" or "guest-ok";
            bool busy = !snapshot.IsIdle || diagnosing || state is not (null or "waiting" or "exception" or "host-ok" or "guest-ok");
            halo.SetState(busy, state == "exception" || snapshot.Failure != null ? false : online ? true : diagnosis);
        }
        var diagnostics = RoomDiagnostics((active, outcome) =>
        {
            diagnosing = active;
            diagnosis = outcome;
            UpdateHalo(session.ReadSnapshot());
        });
        var guide = Stack();
        var members = Stack();
        var entrance = new StatusEntrance(hero);
        var memberEntrance = new StatusEntrance(members);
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
        bool? guideHost = null;
        Action<bool, bool, bool, string>? updateGuide = null;
        string? lastScene = null;
        bool? lastCode = null;
        code.TextChanged += (_, _) =>
        {
            bool valid = DesktopTerracotta.ValidCode(code.Text);
            join.IsEnabled = session.ReadSnapshot().IsIdle && valid;
            if (valid == lastCode || ct.IsCancellationRequested) return;
            lastCode = valid;
            Refresh(session.ReadSnapshot());
        };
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
            lamp.Background = failed ? Brushes.IndianRed : connecting ? Brushes.SlateGray : Brushes.SeaGreen;
            status.Text = online && room?.Players is { Count: > 0 } list ? LauncherText.Format("在线 · {0} 人", list.Count) :
                LauncherText.Get(online ? "在线" : failed ? "已中断" : waiting ? "陶瓦联机已就绪" : "连接中");
            string title = LauncherText.Get(setup ? idle ? "和好友一起联机" : "正在准备陶瓦联机" :
                waiting ? host ? "邀请好友来你的世界" : "加入好友的世界" : online ? host ? "房间已就绪" : "已加入房间" :
                failed ? "联机已中断" : host ? "正在开设房间" : "正在连接房主");
            if (heading.Text != title)
            {
                heading.Text = title;
                heading.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(failed ? "DangerInk" : "Ink"));
                motion.To(0, true);
                motion.To(1, !Data.Motion);
            }
            detail.Text = RoomDetail(snapshot, joining);
            error.Text = snapshot.Failure is { } problem ? LauncherText.Get(problem.Message) : (online && share == null
                ? host ? "尚未收到有效房间码，请稍后重试。" : "陶瓦没有返回可用的本机转发地址，请重新加入房间。" : null);
            error.IsVisible = !string.IsNullOrEmpty(error.Text);
            cancel.IsVisible = setup && !idle && roomJob is { CanCancel: true };
            enable.IsVisible = setup && vm.Rooms.Supported && !cancel.IsVisible;
            if (setup) offerDownload = !vm.Rooms.Cached;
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
            if (shareValue.Text != share)
            {
                ++copyRevision;
                copy.Content = LauncherText.Get("复制");
            }
            shareValue.Text = share;
            shareCaption.Text = LauncherText.Get(host ? "房间码" : "直连地址");
            quick.IsVisible = state == "guest-ok" && share != null && !vm.Running && vm.Account != null &&
                vm.Selected is { Problem: null } game && !game.Version.StartsWith("1.19");
            quick.IsEnabled = idle && !vm.Working && !vm.Scanning;
            guide.IsVisible = waiting || connecting;
            if (guide.IsVisible && guideHost != host)
            {
                guideHost = host;
                guide.Children.Clear();
                var next = RoomGuide(host);
                updateGuide = next.Update;
                guide.Children.Add(next.View);
            }
            if (guide.IsVisible) updateGuide?.Invoke(connecting, !idle || vm.Working || vm.Scanning,
                DesktopTerracotta.ValidCode(code.Text), detail.Text ?? "");
            var current = online && room?.Players != null ? room.Players : Array.Empty<TerracottaPlayer>();
            members.IsVisible = current.Count != 0;
            if (!players.SequenceEqual(current))
            {
                players = current;
                members.Children.Clear();
                if (current.Count != 0) members.Children.Add(RoomMembers(current));
                if (current.Count != 0) memberEntrance.Play(Data.Motion, members.Children[0]);
            }
            string scene = $"{state}:{host}:{snapshot.Operation}";
            if (lastScene != null && scene != lastScene)
                entrance.Play(Data.Motion, chip, detail, error, ticket, field, actions, guide);
            lastScene = scene;
        }
        ObserveRoom(Refresh);
    }
}
