// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class MultiplayerPages : WorkspacePage
{
    // One frame subscription per reveal. A replaced result must not keep moving
    // its former summary or recreate rows in a subsequent check.
    internal sealed class StatusEntrance(Control owner)
    {
        private Motion? sequence;

        internal void Finish()
        {
            sequence?.To(1, true);
            sequence = null;
        }

        internal void Play(bool animate, params Control[] parts)
        {
            Finish();
            if (!animate || TopLevel.GetTopLevel(owner) is not { IsVisible: true }) return;
            var poses = parts.Where(c => c.IsVisible).Select(c => new Pose(c)).ToArray();
            if (poses.Length == 0) return;
            double step = Math.Min(.095, .42 / poses.Length);
            double duration = 1 - step * (poses.Length - 1);
            sequence = new Motion(owner, 0, .42 + .026 * Math.Min(8, poses.Length), 1, t =>
            {
                for (int i = 0; i < poses.Length; ++i)
                {
                    var p = Motion.Smooth((t - i * step) / duration);
                    poses[i].Apply(p, 14 * (1 - p), .975 + .025 * p);
                }
                if (t >= 1) sequence = null;
            });
            sequence.To(0, true);
            sequence.To(1);
        }
    }

    private (Control View, Action<TerracottaRoom?> SetRoom) RoomDiagnostics(Action<bool, bool?> activity)
    {
        var lifetime = Token;
        var title = Text("", 14, true);
        var hint = Hint("");
        var rows = Stack();
        var inset = Surface(rows, "Field", 10, false);
        inset.Padding = new Thickness(12, 9);
        rows.Spacing = 10;
        var check = new Button { Classes = { "slim" }, MinWidth = 88 };
        var icon = Glyph("M1,12 H6 L9,3 L14,21 L17,12 H23");
        icon.Width = 20;
        icon.Height = 18;
        icon.StrokeThickness = 2;
        icon.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("GlassAccent"));
        hint.FontSize = 12.5;
        var heading = Leading(icon, Text("网络诊断", 16, true), 4);
        var busy = new ProgressBar { Height = 3, IsVisible = false };
        var panel = Stack(Pair(heading, check), busy, title, hint, inset);
        var reveal = new StatusEntrance(panel);
        panel.DetachedFromVisualTree += (_, _) => busy.IsIndeterminate = false;
        panel.Spacing = 7;
        CancellationTokenSource? request = null;
        (string? State, string? Code, string? Address) target = default;
        bool guest = false;

        void Label(string caption)
        {
            check.Content = LauncherText.Get(caption);
            AutomationProperties.SetName(check, (string)check.Content);
        }

        void Clear()
        {
            reveal.Finish();
            busy.IsIndeterminate = busy.IsVisible = false;
            rows.Children.Clear();
            title.IsVisible = inset.IsVisible = false;
            Label(guest ? "检测游戏端口" : "开始检测");
            hint.Text = LauncherText.Get(guest
                ? "通过陶瓦的本机转发地址查询游戏状态，不会登录游戏。"
                : "点击后访问陶瓦公共节点、Cloudflare 和多个公共 STUN 服务，使用 NatTypeTester 推测 NAT 类型。不会修改网络设置。");
            check.IsEnabled = !guest || PCL.TerracottaDiagnostics.GamePort(target.Address) != null;
            if (!check.IsEnabled) hint.Text = LauncherText.Get("陶瓦没有返回可用的本机转发地址，请重新加入房间。");
        }

        void SetRoom(TerracottaRoom? room)
        {
            var next = (room?.State, room?.Code, room?.Address);
            if (target == next) return;
            target = next;
            guest = target.State == "guest-ok";
            request?.Cancel();
            request = null;
            activity(false, null);
            Clear();
        }

        void Show(PCL.NetworkDiagnosis report)
        {
            reveal.Finish();
            busy.IsIndeterminate = busy.IsVisible = false;
            title.Text = LauncherText.Get(report.Title);
            hint.Text = LauncherText.Get(report.Advice);
            title.IsVisible = true;
            inset.IsVisible = report.Checks.Length != 0;
            var parts = new List<Control> { title, hint };
            foreach (var line in report.Checks)
            {
                var mark = Glyph(line.Passed switch
                {
                    true => "M2,8 L6,12 L14,4", false => "M8,2 V9 M8,13 V14", _ => "M2,8 H14"
                });
                mark.Margin = default;
                mark.Width = mark.Height = 10;
                mark.Stroke = Brushes.White;
                mark.HorizontalAlignment = HorizontalAlignment.Center;
                var dot = new Border { Child = mark, Width = 17, Height = 17, CornerRadius = new(9),
                    VerticalAlignment = VerticalAlignment.Center, Background = line.Passed switch
                    {
                        true => Brushes.SeaGreen, false => Brushes.DarkGoldenrod, _ => Brushes.SlateGray
                    } };
                AutomationProperties.SetName(dot, LauncherText.Get(line.Passed switch
                    { true => "通过", false => "注意", _ => "暂无法判断" }));
                var name = Hint(line.Label);
                name.FontSize = 12.5;
                var value = Text(line.Value, 12.5);
                value.FontWeight = FontWeight.Medium;
                value.TextAlignment = TextAlignment.Right;
                var row = new Grid { ColumnDefinitions = new("Auto,2*,3*"), ColumnSpacing = 7, MinHeight = 20 };
                Grid.SetColumn(name, 1);
                Grid.SetColumn(value, 2);
                row.Children.AddRange([dot, name, value]);
                rows.Children.Add(row);
                parts.Add(row);
            }
            reveal.Play(Data.Motion, parts.ToArray());
        }

        check.Click += async (_, _) =>
        {
            if (lifetime.IsCancellationRequested) return;
            if (request != null)
            {
                request.Cancel();
                Label("取消中");
                check.IsEnabled = false;
                return;
            }
            Clear();
            using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            request = run;
            var address = target.Address;
            bool testGame = guest;
            bool? outcome = null;
            Label("取消检测");
            hint.Text = LauncherText.Get(testGame ? "正在通过本机转发查询 Minecraft 状态…" : "正在检测 IPv4、IPv6、UDP 和公共节点…");
            busy.IsVisible = busy.IsIndeterminate = Data.Motion;
            reveal.Play(Data.Motion, hint);
            activity(true, null);
            try
            {
                var report = await Task.Run(() => testGame
                    ? PCL.TerracottaDiagnostics.CheckGameAsync(address, run.Token)
                    : PCL.TerracottaDiagnostics.AssessAsync(run.Token), run.Token);
                if (request == run && !run.IsCancellationRequested)
                {
                    // An individual unavailable protocol (e.g. IPv6) need not
                    // make the overall assessment fail. Respect the service verdict.
                    outcome = report.Title switch
                    {
                        "直连条件良好" or "游戏端口可达" => true,
                        "直连可能困难" => false,
                        _ => null
                    };
                    Show(report);
                }
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { }
            catch (Exception)
            {
                if (request == run && !run.IsCancellationRequested)
                {
                    outcome = false;
                    Show(new("暂无法判断", "无法完成网络检测，请检查网络连接后重试。"));
                }
            }
            finally
            {
                if (request == run && !lifetime.IsCancellationRequested)
                {
                    request = null;
                    activity(false, run.IsCancellationRequested ? null : outcome);
                    if (run.IsCancellationRequested) Clear();
                    else Label(guest ? "检测游戏端口" : "重新检测");
                }
            }
        };
        Clear();
        return (panel, SetRoom);
    }

    // Switch between the wide WPF lobby and its compact layout without replacing a focused code field.
    private static Control RoomLayout(Control hero, Control diagnostics)
    {
        var divider = new Border { IsHitTestVisible = false };
        divider.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassSeparator"));
        var grid = new Grid { RowSpacing = 19.5, ColumnSpacing = 19.5 };
        grid.Children.AddRange([hero, divider, diagnostics]);
        bool? wide = null;
        void Arrange(double width)
        {
            bool next = width >= 640;
            if (next == wide) return;
            wide = next;
            grid.ColumnDefinitions = new(next ? "53*,1,47*" : "*");
            if (next) grid.ColumnDefinitions[2].MaxWidth = 390;
            grid.RowDefinitions = new(next ? "Auto" : "Auto,1,Auto");
            Grid.SetRow(divider, next ? 0 : 1);
            Grid.SetColumn(divider, next ? 1 : 0);
            Grid.SetRow(diagnostics, next ? 0 : 2);
            Grid.SetColumn(diagnostics, next ? 2 : 0);
        }
        Arrange(0);
        grid.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        return new GlassPanel { Child = grid, CornerRadius = new(20), Padding = new Thickness(24, 20) };
    }
}
