// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private (Control View, Action<TerracottaRoom?> SetRoom) RoomDiagnostics(Action<bool>? activity = null)
    {
        var lifetime = Token;
        var title = Text("", 14, true);
        var hint = Hint("");
        var rows = Stack();
        var inset = Surface(rows, "Field", 10, false);
        inset.Padding = new Thickness(12, 10);
        var check = new Button { Classes = { "slim" }, MinWidth = 88 };
        var icon = Glyph("M1,12 H6 L9,3 L14,21 L17,12 H23");
        var heading = Leading(icon, Text("网络诊断", 16, true), 4);
        var panel = Stack(Pair(heading, check), title, hint, inset);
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
            activity?.Invoke(false);
            Clear();
        }

        void Show(PCL.NetworkDiagnosis report)
        {
            title.Text = LauncherText.Get(report.Title);
            hint.Text = LauncherText.Get(report.Advice);
            title.IsVisible = true;
            inset.IsVisible = report.Checks.Length != 0;
            int delay = 0;
            void Reveal(Control row)
            {
                if (Data.Motion) InformationRise(row, delay);
                delay += 36;
            }
            Reveal(title);
            Reveal(hint);
            foreach (var line in report.Checks)
            {
                var mark = Text(line.Passed switch { true => "✓", false => "!", _ => "—" }, 12, true);
                mark.HorizontalAlignment = HorizontalAlignment.Center;
                mark.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(line.Passed switch
                {
                    true => "Good", false => "WarningInk", _ => "Muted"
                }));
                var dot = Surface(mark, "Picked", 10, false);
                dot.Width = dot.Height = 19;
                dot.VerticalAlignment = VerticalAlignment.Center;
                AutomationProperties.SetName(dot, LauncherText.Get(line.Passed switch
                    { true => "通过", false => "注意", _ => "暂无法判断" }));
                var name = Hint(line.Label);
                var value = Text(line.Value, 12.5);
                value.TextAlignment = TextAlignment.Right;
                var row = new Grid { ColumnDefinitions = new("Auto,2*,3*"), ColumnSpacing = 7, MinHeight = 20 };
                Grid.SetColumn(name, 1);
                Grid.SetColumn(value, 2);
                row.Children.AddRange([dot, name, value]);
                rows.Children.Add(row);
                Reveal(row);
            }
        }

        check.Click += async (_, _) =>
        {
            if (lifetime.IsCancellationRequested) return;
            if (request != null) { request.Cancel(); return; }
            Clear();
            using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            request = run;
            var address = target.Address;
            bool testGame = guest;
            Label("取消检测");
            hint.Text = LauncherText.Get(testGame ? "正在通过本机转发查询 Minecraft 状态…" : "正在检测 IPv4、IPv6、UDP 和公共节点…");
            activity?.Invoke(true);
            try
            {
                var report = await Task.Run(() => testGame
                    ? PCL.TerracottaDiagnostics.CheckGameAsync(address, run.Token)
                    : PCL.TerracottaDiagnostics.AssessAsync(run.Token), run.Token);
                if (request == run && !run.IsCancellationRequested) Show(report);
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { }
            catch (Exception)
            {
                if (request == run && !run.IsCancellationRequested)
                    Show(new("暂无法判断", "无法完成网络检测，请检查网络连接后重试。"));
            }
            finally
            {
                if (request == run && !lifetime.IsCancellationRequested)
                {
                    request = null;
                    activity?.Invoke(false);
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
        var divider = Divider();
        var grid = new Grid { RowSpacing = 18, ColumnSpacing = 18 };
        grid.Children.AddRange([hero, divider, diagnostics]);
        bool? wide = null;
        void Arrange(double width)
        {
            bool next = width >= 640;
            if (next == wide) return;
            wide = next;
            grid.ColumnDefinitions = new(next ? "53*,1,47*" : "*");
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
