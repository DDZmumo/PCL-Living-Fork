// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MeloongCore;
using MeloongCore.Extensions;
using PCLCS;

namespace PCL;

// Both shells use their existing dialog host and button styles. No raw exception,
// account identifier, proxy URI or device code is retained by the view.
internal sealed partial class MicrosoftLoginDialog :
#if PCLLF_CLASSIC
    DockPanel, IClassicDialogBody
#else
    StackPanel, IGlassDialogContent, IGlassDialogActions
#endif
{
#if PCLLF_CLASSIC
    public double PreferredWidth => 510;
    private const string StartLabel = "网络诊断";
    private const string Primary = "ColorBrush1", Secondary = "ColorBrushGray3", Problem = "ColorBrushRedLight";
#else
    public double PreferredWidth => 610;
    private const string StartLabel = "开始检测";
    public FrameworkElement FooterActions { get; }
    public string ConfirmText => LauncherText.Get("关闭");
    public string CancelText => "";
    public string ThirdText => "";
    private const string Primary = "GlassPresentationText", Secondary = "GlassPresentationSecondary", Problem = "GlassPresentationWarnText";
#endif
    public bool CanConfirm => true;
    public event EventHandler? ConfirmationChanged { add { } remove { } }

    private readonly MicrosoftLoginFailure? failure;
    private readonly Func<MicrosoftLoginStage,CancellationToken,Task<IReadOnlyList<MicrosoftLoginProbe>>> run;
    private readonly StackPanel results = new();
    private readonly TextBlock summary = Label("", 13, Secondary);
    private readonly FrameworkElement diagnose;
    private readonly FrameworkElement copy;
    private IReadOnlyList<MicrosoftLoginProbe> probes = [];
    private CancellationTokenSource? current;

    internal static void Open() => ModMain.MyMsgBoxContent("", LauncherText.Get("登录网络诊断"),
        () => new MicrosoftLoginDialog(null));

    internal static void Report(Exception error) {
        if (error.IsCanceled()) return;
        if (MicrosoftLoginFailure.Find(error) is { } network) {
            Logger.Warn($"Microsoft 登录未完成 · {network.Details}", LogBehavior.None);
            ModMain.MyMsgBoxContent("", LauncherText.Get("正版登录失败"), () => new MicrosoftLoginDialog(network));
            return;
        }
        for (Exception? cause = error; cause != null; cause = cause.InnerException) {
            if (cause.Message.StartsWith('$')) {
                ModMain.Hint(LauncherText.Get(cause.Message.TrimStart('$')), ModMain.HintType.Red);
                return;
            }
        }
        Logger.Warn("Microsoft 登录未完成 · " + error.GetBaseException().GetType().Name, LogBehavior.None);
        ModMain.Hint(LauncherText.Get("未能完成正版登录，请稍后重试。"), ModMain.HintType.Red);
    }

    internal MicrosoftLoginDialog(MicrosoftLoginFailure? failure,
        Func<MicrosoftLoginStage,CancellationToken,Task<IReadOnlyList<MicrosoftLoginProbe>>>? run = null,
        Action<string>? copyReport = null) {
        this.failure = failure;
        this.run = run ?? MicrosoftLoginNetwork.DiagnoseAsync;
        copyReport ??= text => ModBase.ClipboardSet(text);
        diagnose = Command(LauncherText.Get(StartLabel), "MicrosoftLogin.Diagnose", () => _ = DiagnoseAsync());
        copy = Command(LauncherText.Get("复制诊断信息"), "MicrosoftLogin.Copy", () => copyReport(ReportText()));
        var actions = new WrapPanel { Children = { diagnose, copy } };
#if PCLLF_CLASSIC
        actions.Margin = new Thickness(0, 9, 0, 0);
        SetDock(actions, Dock.Bottom);
        Children.Add(actions);
        BuildClassicView();
#else
        FooterActions = actions;
        BuildModernView();
#endif
        Loaded += (_, _) => { if (failure == null && probes.Count == 0) _ = DiagnoseAsync(); };
        Unloaded += (_, _) => { current?.Cancel(); current = null; };
    }

    internal async Task DiagnoseAsync() {
        if (current != null) return;
        using var source = new CancellationTokenSource();
        current = source;
        try {
            diagnose.IsEnabled = copy.IsEnabled = false;
            probes = [];
#if PCLLF_CLASSIC
            results.Children.Clear();
#endif
            summary.Text = LauncherText.Get("正在检查 Microsoft、Xbox 和 Minecraft 登录服务…");
#if !PCLLF_CLASSIC
            SetChecking(true);
#endif
            var rows = await run(failure?.Stage ?? MicrosoftLoginStage.DeviceCode, source.Token);
            if (source.IsCancellationRequested || current != source) return;
            ShowResults(rows);
            probes = rows;
        } catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) {
            if (current != source) return;
            Logger.Warn("登录网络诊断失败 · " + ex.GetType().Name, LogBehavior.None);
            summary.Text = LauncherText.Get("网络诊断未完成，请稍后重试。");
        } finally {
            if (current == source) {
                current = null;
                diagnose.IsEnabled = true;
                copy.IsEnabled = probes.Count > 0 || failure != null;
#if PCLLF_CLASSIC
                ((MyButton)diagnose).Text = LauncherText.Get("重新检测");
#else
                SetChecking(false);
#endif
            }
        }
    }

#if PCLLF_CLASSIC
    private void BuildClassicView() {
        // The classic host caps the entire dialog body and disables outer scrolling.
        // Scroll the explanation and results together, leaving both actions reachable.
        var body = new StackPanel();
        if (failure != null) {
            var reason = Label(failure.Message, 15, Primary);
            reason.FontWeight = FontWeights.SemiBold;
            body.Children.Add(reason);
            body.Children.Add(Label(failure.Advice, 14, Primary, 8));
            body.Children.Add(Label(failure.EndpointSummary, 12, Secondary, 8));
        }
        summary.Margin = new Thickness(0, failure == null ? 0 : 14, 0, 6);
        summary.Text = LauncherText.Get("仅检查登录服务的连通性，不发送账号或令牌。");
        body.Children.Add(summary);
        body.Children.Add(results);
        Children.Add(new ScrollViewer {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
    }

    private void ShowResults(IReadOnlyList<MicrosoftLoginProbe> rows) {
        summary.Text = LauncherText.Format("已检查 {0} 个站点，{1} 个异常。仅检查网络，不验证账号。", rows.Count, rows.Count(p => p.Failure != null));
        foreach (var probe in rows) {
            var row = new Grid { Margin = new Thickness(0, 5, 8, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var host = new StackPanel();
            host.Children.Add(Label(probe.Service, 13, Primary));
            host.Children.Add(Label(probe.Host, 12, Secondary, 2));
            row.Children.Add(host);
            var status = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var result = Label(probe.Result, 13, probe.Failure == null ? Primary : Problem);
            var route = Label(probe.Details, 12, Secondary, 2);
            result.TextAlignment = route.TextAlignment = TextAlignment.Right;
            status.Children.Add(result);
            status.Children.Add(route);
            Grid.SetColumn(status, 1);
            row.Children.Add(status);
            results.Children.Add(row);
        }
    }
#endif

    internal string ReportText() {
        var lines = new List<string> { LauncherText.Get("登录网络诊断") };
        if (failure != null) { lines.Add(failure.Message); lines.Add(failure.Details); }
        foreach (var probe in probes) lines.Add($"{probe.Host} · {probe.Result} · {probe.Details}");
        return string.Join(Environment.NewLine, lines);
    }

    private static TextBlock Label(string text, double size, string brush, double top = 0) {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, top, 0, 0) };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

#if PCLLF_CLASSIC
    private static FrameworkElement Command(string text, string id, Action click) {
        var button = new MyButton { Text = text, Height = 32, Padding = new Thickness(14, 0, 14, 0) };
        AutomationProperties.SetAutomationId(button, id);
        button.Margin = new Thickness(0, 0, 9, 4);
        button.Click += (_, _) => click();
        return button;
    }
#endif
}
