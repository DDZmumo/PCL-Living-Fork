// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.LivingPage;

namespace PCLLF.Modern;

internal sealed partial class AccountPages : WorkspacePage
{
    // Keep probes, timeouts, proxy detection and the interpretation of HTTP status
    // codes in the same UI-free implementation as the Windows login dialog.
    private async Task LoginDiagnostics()
    {
        if (columns is not { } page) return;
        var previous = escapeAction;
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var stop = scope.Token;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rows = Stack();
        rows.Spacing = 0;
        var panel = Surface(rows, "Field", 12);
        panel.IsVisible = false;
        var title = Text("登录网络诊断", 20, true);
        var summary = Text("", 14);
        var count = Text("", 13);
        var status = Pair(summary, count);
        var overview = Text("", 18, true);
        var art = new Border();
        var wash = new Border { CornerRadius = new(14), Opacity = .105 };
        var message = Pair(Stack(overview, Text("仅检查网络连通性，不验证账号。", 13)), art);
        message.Margin = new Thickness(17, 12, 16, 12);
        var banner = new Grid { MinHeight = 86, Children = { wash, message } };
        banner.IsVisible = false;
        var check = new Button { Classes = { "primary" } };
        LoginCommand(check, "开始检测", "M1,10 H5 L8,2 12,18 15,10 H19", true);
        AutomationProperties.SetAutomationId(check, "MicrosoftLogin.Diagnose");
        var progress = new ProgressBar { Height = 3, IsIndeterminate = true, IsVisible = false };
        string? report = null;
        var copy = AsyncBtn("复制诊断信息", () => report == null ? Task.CompletedTask : Copy(report));
        LoginCommand(copy, "复制诊断信息", "M7,7 H17 V18 H7 Z M13,4 V2 H2 V13 H4");
        AutomationProperties.SetAutomationId(copy, "MicrosoftLogin.Copy");
        copy.IsEnabled = false;
        var close = Btn("关闭", () => closed.TrySetResult());
        var footer = Pair(Row(check, copy), close);
        var table = Scroll(Stack(banner, progress, status, panel));
        SmoothScroll(table);
        var content = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 14, MaxHeight = 492 };
        Grid.SetRow(table, 1);
        Grid.SetRow(footer, 2);
        content.Children.AddRange([title, table, footer]);
        var dialog = Sheet(content);
        dialog.MaxWidth = 610;
        dialog.VerticalAlignment = VerticalAlignment.Center;
        var layer = new Grid { ZIndex = 100, Children = { dialog } };
        layer.Bind(Grid.BackgroundProperty, new DynamicResourceExtension("TitleShade"));
        Grid.SetColumnSpan(layer, page.ColumnDefinitions.Count);
        Grid.SetRowSpan(layer, page.RowDefinitions.Count);
        var underlying = page.Children.Where(c => c.IsEnabled).ToList();
        foreach (var child in underlying) child.IsEnabled = false;
        page.Children.Add(layer);
        Func<bool> dismiss = () => closed.TrySetResult();
        escapeAction = dismiss;
        close.Focus();
        using var registration = stop.Register(() => closed.TrySetResult());
        async Task Probe()
        {
            if (!check.IsEnabled || stop.IsCancellationRequested) return;
            check.IsEnabled = copy.IsEnabled = panel.IsEnabled = false;
            progress.IsVisible = true;
            panel.Opacity = .48;
            summary.Text = LauncherText.Get("正在检查 Microsoft、Xbox 和 Minecraft 登录服务…");
            count.Text = "";
            try
            {
                var probes = await MicrosoftLoginNetwork.DiagnoseAsync(MicrosoftLoginStage.DeviceCode, stop);
                if (stop.IsCancellationRequested) return;
                int failed = probes.Count(p => p.Failure != null);
                var tone = LoginTone(failed != 0);
                overview.Foreground = wash.Background = tone;
                if (failed == 0) count.Foreground = tone;
                else count.ClearValue(TextBlock.ForegroundProperty);
                art.Child = LoginConnectionArt(tone, failed == 0);
                overview.Text = failed == 0 ? LauncherText.Get("登录站点均有响应") :
                    LauncherText.Format("{0} 个站点连接异常", failed);
                summary.Text = LauncherText.Get("检测结果");
                count.Text = failed == 0 ? LauncherText.Format("{0} 项全部通过", probes.Count) :
                    LauncherText.Format("{0} 项通过 · {1} 项异常", probes.Count - failed, failed);
                banner.IsVisible = panel.IsVisible = true;
                rows.Children.Clear();
                foreach (var probe in probes.OrderByDescending(p => p.Failure.HasValue))
                    rows.Children.Add(LoginProbeRow(probe, rows.Children.Count == 0));
                if (Data.Motion)
                {
                    var items = rows.Children.Select(r => new Pose(r)).ToArray();
                    void Reveal(double t)
                    {
                        for (int i = 0; i < items.Length; i++)
                        {
                            double shown = Motion.Smooth(t * 1.6 - i * .6 / Math.Max(1, items.Length - 1));
                            items[i].Apply(shown, (1 - shown) * 8);
                        }
                    }
                    Reveal(0);
                    new Motion(rows, 0, .55, .84, Reveal).To(1);
                }
                report = string.Join(Environment.NewLine, probes
                    .Select(p => $"{p.Host} · {p.Result} · {p.Details}").Prepend(LauncherText.Get("登录网络诊断")));
                copy.IsEnabled = true;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception)
            {
                summary.Text = LauncherText.Get("网络诊断未完成，请稍后重试。");
                panel.IsVisible = banner.IsVisible = false;
            }
            finally
            {
                progress.IsVisible = false;
                panel.Opacity = 1;
                LoginCommand(check, "重新检测", "M17,8 A7,7 0 1 0 16,14 M17,3 V8 H12", true);
                check.IsEnabled = panel.IsEnabled = true;
            }
        }
        check.Click += async (_, _) => await Probe();
        _ = Probe();
        await closed.Task;
        scope.Cancel();
        if (escapeAction == dismiss) escapeAction = previous;
        page.Children.Remove(layer);
        foreach (var child in underlying) child.IsEnabled = true;
    }

    // Geometry and metrics from src/WPF/Modern/Main/Glass/GlassLoginDiagnostics.cs.
    private static Viewbox LoginConnectionArt(IBrush tone, bool available)
    {
        var canvas = new Canvas { Width = 158, Height = 58, IsHitTestVisible = false };
        void Draw(string path, double thickness, double opacity = 1)
        {
            canvas.Children.Add(new Avalonia.Controls.Shapes.Path {
                Data = Geometry.Parse(path), StrokeThickness = thickness, Stroke = tone,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Opacity = opacity
            });
        }
        Draw("M9,16 H37 Q41,16 41,20 V35 Q41,39 37,39 H9 Q5,39 5,35 V20 Q5,16 9,16 Z M23,39 V45 M15,45 H31 M6,33 H40", 2);
        Draw("M122,39 A9,9 0 0 1 122,21 A13,13 0 0 1 147,24 A7.5,7.5 0 0 1 147,39 Z", 2);
        Draw("M48,28 H50 M55,28 H57 M62,28 H64 M94,28 H96 M101,28 H103 M108,28 H110", 2, .68);
        Draw("M79,10 A18,18 0 1 1 78.99,10 M79,4 A24,24 0 1 1 78.99,4", 1, .21);
        Draw("M79,16.5 A11.5,11.5 0 1 1 78.99,16.5", 2);
        Draw(available ? "M74,28 L77.5,31.5 84,24.5" : "M75,24 L83,32 M83,24 L75,32", 2);
        Draw("M46,8 V14 M43,11 H49 M112,42 V48 M109,45 H115 M135,5 H136 M38,51 H39", 1.5, .55);
        return new Viewbox { Child = canvas, Stretch = Stretch.Uniform, MaxHeight = 58, MaxWidth = 160 };
    }

    private IBrush LoginTone(bool failed) => new SolidColorBrush(Color.Parse(failed
        ? (vm.Dark ? "#FF766A" : "#AF2626") : (vm.Dark ? "#69D8AF" : "#117454")));

    private static void LoginCommand(Button button, string text, string geometry, bool primary = false)
    {
        var glyph = AgentIcon(geometry, 15, 1.55);
        glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension(primary ? "Contrast" : "Ink"));
        button.Content = Row(glyph, Text(text, 13, true));
        AutomationProperties.SetName(button, LauncherText.Get(text));
    }

    private Control LoginProbeRow(MicrosoftLoginProbe probe, bool first)
    {
        bool failed = probe.Failure.HasValue;
        var tone = LoginTone(failed);
        var mark = AgentIcon(failed ? "M2,2 L10,10 M2,10 L10,2" : "M1,6 L4.5,9.5 11,2.5", failed ? 9 : 12, 1.75);
        mark.Stroke = tone;
        var symbol = new Grid { Width = 20, Height = 20, Children = {
            new Border { Background = tone, Opacity = .15, CornerRadius = new(10) }, mark
        } };
        var outcome = Text(probe.Result.TrimEnd('。', '.'), 13);
        if (failed) outcome.Foreground = tone;
        var arrow = AgentIcon("M1,4 L6,9 11,4", 11);
        var angle = new RotateTransform();
        arrow.RenderTransform = angle;
        arrow.RenderTransformOrigin = RelativePoint.Center;
        var latency = Hint($"{probe.ElapsedMs} ms");
        outcome.TextAlignment = latency.TextAlignment = TextAlignment.Right;
        var header = new Grid { ColumnDefinitions = new("20,*,73,108,16"), ColumnSpacing = 10, MinHeight = 34 };
        var parts = new Control[] { symbol, SingleLine(probe.Service, 14, true), latency, outcome, arrow };
        for (int i = 0; i < parts.Length; i++)
        {
            Grid.SetColumn(parts[i], i);
            header.Children.Add(parts[i]);
        }
        var details = Hint($"{probe.Host}    {probe.Route}" + (probe.Status is { } code ? $"    HTTP {code}" : ""));
        details.Margin = new Thickness(30, 0, 0, 7);
        details.IsVisible = false;
        var body = Stack(header, details);
        body.Spacing = 0;
        var row = new Button {
            Content = body, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new(6),
            Background = Brushes.Transparent, Padding = new Thickness(13, 2, 12, 2)
        };
        var expand = new Motion(row, 0, .28, .9, value => angle.Angle = 180 * value);
        row.Click += (_, _) => {
            details.IsVisible = !details.IsVisible;
            expand.To(details.IsVisible ? 1 : 0, !Data.Motion);
        };
        AutomationProperties.SetAutomationId(row, "MicrosoftLogin.Probe." + probe.Host);
        AutomationProperties.SetName(row, $"{probe.Service} · {probe.Result} · {probe.ElapsedMs} ms");
        var border = new Border { Child = row, BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0) };
        border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("LineBrush"));
        return border;
    }
}
