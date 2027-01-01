// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private RoomUpdate? roomUpdate;
    private DateTime? roomChecked;

    private void WindowsRoomComponentPage()
    {
        var page = Token;
        var session = vm.Multiplayer;
        ComponentHealth? health = null;
        CancellationTokenSource? inspection = null;
        bool querying = false;
        string? issue = null;
        var version = Text("", 28, true);
        var origin = Text("", 12);
        var healthDot = new Border { Width = 8, Height = 8, CornerRadius = new(4) };
        var status = Text("", 13);
        var healthLine = Leading(healthDot, status, 8);
        var notice = Text("", 13);
        notice.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        var work = Hint("");
        var busy = new ProgressBar { Height = 3 };
        busy.DetachedFromVisualTree += (_, _) => busy.IsIndeterminate = false;
        var cancel = Btn("取消", () =>
        {
            if (inspection != null) inspection.Cancel();
            else if (roomJob is { CanCancel: true } job) vm.JobQueue.Cancel(job);
        });
        Func<bool, Task> inspect = null!;
        var verify = AsyncBtn("校验文件", () => inspect(false));
        var repair = AsyncBtn("修复组件", async () =>
        {
            if (session.ReadSnapshot().Room != null &&
                !await vm.Confirm("重新安装陶瓦联机", "重新安装会停止当前联机服务，是否继续？")) return;
            page.ThrowIfCancellationRequested();
            await InstallRoomComponent();
        }, true);
        var bundled = AsyncBtn(LauncherText.Format("改回 {0}", DesktopTerracotta.Version),
            () => Change(TerracottaOperation.UseBundled, DesktopTerracotta.UseBundledAsync));
        var uninstall = AsyncBtn("卸载组件", async () =>
        {
            if (!await vm.Confirm("卸载陶瓦组件", "卸载组件会退出当前联机房间。")) return;
            page.ThrowIfCancellationRequested();
            await Change(TerracottaOperation.Uninstall, DesktopTerracotta.UninstallAsync);
        });
        var actions = Buttons(repair, verify, bundled, uninstall, Nav("返回联机大厅", Route.Link));
        var check = AsyncBtn("检查更新", () => inspect(true), true);
        var resultTitle = Text("", 18, true);
        var meta = Hint("");
        var notes = Text("", 13);
        notes.MaxHeight = 210;
        notes.LineHeight = 21;
        notes.TextTrimming = TextTrimming.CharacterEllipsis;
        var unavailable = Text("", 12.5);
        unavailable.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        var caution = Surface(Text(LauncherText.Format(
            "这个版本尚未由启动器适配。安装包会按上游提供的 SHA-256 校验；如果安装后无法正常启动，会自动改回 {0}。",
            DesktopTerracotta.Version), 12.5), "GlassSelected", 10);
        caution.Padding = new Thickness(12, 9);
        var install = AsyncBtn("安装并使用", async () =>
        {
            if (roomUpdate is not { } release || !release.CanInstall(DesktopTerracotta.SelectedVersion)) return;
            if (!await vm.Confirm(LauncherText.Format("安装陶瓦联机 {0}", release.Version),
                LauncherText.Format("陶瓦联机 {0} 尚未由启动器适配。安装包会按上游提供的 SHA-256 校验，但新版本的功能或接口可能有变化。", release.Version) +
                LauncherText.Format("\n\n安装后会停用当前的陶瓦联机；如果新版本无法正常启动，会自动改回 {0}。", DesktopTerracotta.Version))) return;
            page.ThrowIfCancellationRequested();
            await InstallRoomComponent(release);
        }, true);
        var newer = Stack(notes, caution, unavailable, Buttons(install, Btn("查看发布页", () =>
        {
            if (roomUpdate != null) Visit(roomUpdate.Page);
        })));
        var result = Stack(resultTitle, meta, newer);
        var checkedAt = Hint("");
        var reveal = new StatusEntrance(healthLine);
        var upstream = new StatusEntrance(result);
        var checking = Hint("正在查询 GitHub…");
        var activity = Pair(work, cancel);
        Add(Card(Caption("陶瓦联机组件", "联机由陶瓦联机组件完成；启动器默认使用经过适配验证的版本。"),
                Row(version, origin), healthLine, notice, busy, activity, actions),
            Card(Pair(Caption("上游更新", "查询陶瓦联机在 GitHub 上的最新发布。"), check), checking, result, checkedAt));

        static WrapPanel Buttons(params Button[] controls)
        {
            var panel = new WrapPanel();
            foreach (var button in controls)
            {
                button.Margin = new Thickness(0, 0, 8, 5);
                panel.Children.Add(button);
            }
            return panel;
        }

        async Task Change(TerracottaOperation operation, Func<CancellationToken, Task> change)
        {
            issue = null;
            await session.ChangeComponentAsync(operation, change, leaveRoom: operation == TerracottaOperation.Uninstall,
                token: vm.Lifetime.Token);
            if (!page.IsCancellationRequested) await inspect(false);
        }

        inspect = async lookup =>
        {
            if (inspection != null || !session.ReadSnapshot().IsIdle || page.IsCancellationRequested) return;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(page);
            inspection = request;
            querying = lookup;
            issue = null;
            if (lookup) roomUpdate = null;
            Refresh(session.ReadSnapshot());
            try
            {
                if (lookup)
                {
                    var current = await DesktopTerracotta.CheckUpdatesAsync(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    roomUpdate = current;
                    roomChecked = DateTime.Now;
                }
                else
                {
                    var verified = await Task.Run(() => DesktopTerracotta.VerifyAsync(request.Token), request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    health = verified;
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { issue = "操作已取消，可以重试。"; }
            catch (Exception error)
            {
                issue = error switch
                {
                    HttpRequestException { StatusCode: null, InnerException: null } own => own.Message,
                    HttpRequestException or System.Text.Json.JsonException or OperationCanceledException =>
                        "无法连接 GitHub，请检查网络后重试。",
                    _ => error.Message
                };
            }
            finally
            {
                inspection = null;
                querying = false;
                if (!page.IsCancellationRequested)
                {
                    Refresh(session.ReadSnapshot());
                    if (lookup) upstream.Play(Data.Motion, resultTitle, meta, newer);
                    else reveal.Play(Data.Motion, healthLine);
                }
            }
        };

        void Refresh(TerracottaSnapshot snapshot)
        {
            string selected = DesktopTerracotta.SelectedVersion;
            bool idle = inspection == null && snapshot.IsIdle;
            bool canChange = idle && snapshot.CanChangeComponent && !vm.Working;
            version.Text = "v" + selected;
            origin.Text = LauncherText.Get(selected == DesktopTerracotta.Version ? "启动器适配版本" : "手动安装的版本");
            status.Text = LauncherText.Get(health switch
            {
                ComponentHealth.Verified => "组件文件完好，SHA-256 校验通过",
                ComponentHealth.Invalid => "组件文件与记录的 SHA-256 不符，建议修复",
                ComponentHealth.Missing => "组件尚未下载，启用联机或点击下载时安装",
                _ => "尚未校验组件文件"
            });
            healthDot.Background = health switch
            {
                ComponentHealth.Verified => Brushes.SeaGreen, ComponentHealth.Invalid => Brushes.IndianRed, _ => Brushes.SlateGray
            };
            repair.Content = LauncherText.Get(health == ComponentHealth.Missing ? "下载组件" : "修复组件");
            repair.IsVisible = health is ComponentHealth.Invalid or ComponentHealth.Missing;
            bundled.IsVisible = selected != DesktopTerracotta.Version;
            uninstall.IsVisible = health is ComponentHealth.Verified or ComponentHealth.Invalid;
            uninstall.IsEnabled = idle && !vm.Working;
            repair.IsEnabled = bundled.IsEnabled = install.IsEnabled = canChange;
            verify.IsEnabled = check.IsEnabled = idle;
            cancel.IsVisible = inspection != null || roomJob is { CanCancel: true };
            work.Text = inspection != null ? LauncherText.Get(querying ? "正在检查陶瓦联机更新…" : "正在校验组件文件…") :
                !snapshot.IsIdle ? RoomDetail(snapshot, false) : "";
            activity.IsVisible = !idle;
            busy.IsIndeterminate = busy.IsVisible = Data.Motion && !idle;
            string? message = issue ?? (snapshot.HasActiveRoom ? "请先退出房间" : snapshot.Failure?.Message);
            notice.Text = message != null ? LauncherText.Get(message) : "";
            notice.IsVisible = !string.IsNullOrEmpty(message);
            checking.IsVisible = querying;
            check.Content = LauncherText.Get(roomUpdate == null ? "检查更新" : "重新检查");
            checkedAt.IsVisible = roomChecked != null && !querying;
            checkedAt.Text = LauncherText.Get("上次检查 · ") + roomChecked?.ToString("HH:mm");
            result.IsVisible = roomUpdate != null && !querying;
            if (roomUpdate == null) return;
            newer.IsVisible = roomUpdate.IsNewerThan(selected);
            resultTitle.Text = newer.IsVisible ? LauncherText.Format("发现新版本 v{0}", roomUpdate.Version) :
                LauncherText.Get(selected == roomUpdate.Version ? "已在使用最新版本" : "当前版本不低于上游最新版");
            string date = roomUpdate.Published is { } published ? LauncherText.Get(" · 发布于 ") + published.LocalDateTime.ToString("yyyy-MM-dd") : "";
            meta.Text = LauncherText.Format("上游最新 v{0}{1} · 当前使用 v{2}", roomUpdate.Version, date, selected);
            notes.Text = roomUpdate.Notes.Length <= 1500 ? roomUpdate.Notes : roomUpdate.Notes[..1500] + "…";
            notes.IsVisible = !string.IsNullOrWhiteSpace(notes.Text);
            unavailable.Text = roomUpdate.Unavailable == null ? "" : LauncherText.Get(roomUpdate.Unavailable);
            unavailable.IsVisible = roomUpdate.Unavailable != null;
            install.IsVisible = roomUpdate.CanInstall(selected);
        }

        ObserveRoom(Refresh);
        _ = Guard(() => inspect(false));
    }
}
