// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;
using Shape = System.Windows.Shapes.Shape;

namespace PCL;

internal sealed partial class MicrosoftLoginDialog {
    private const string Good = "GlassPresentationSuccessText";
    private const string Edge = "GlassPresentationSeparator";
    private readonly ContentControl overview = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock advice = Label("", 14, Primary, 13);
    private readonly BlockCurveLoader spinner = new() { Width = 22, Height = 22, Margin = new Thickness(0, 0, 9, 0),
        Visibility = Visibility.Collapsed, IsActive = false };
    private readonly TextBlock section = Label("", 15, Primary);
    private readonly TextBlock count = Label("", 13, Secondary);
    private readonly Border table = new() { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
        Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };

    private void BuildModernView() {
        Children.Add(overview);
        if (failure != null) Children.Add(advice);
        SetOverview(null);
        var caption = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = true };
        spinner.SetResourceReference(BlockCurveLoader.ForegroundProperty, "GlassPresentationAccent");
        section.FontWeight = FontWeights.SemiBold;
        count.TextAlignment = TextAlignment.Right;
        count.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(count, Dock.Right);
        summary.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        caption.Children.Add(spinner);
        caption.Children.Add(section);
        caption.Children.Add(count);
        caption.Children.Add(summary);
        Children.Add(caption);
        table.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        table.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        table.Child = results;
        Children.Add(table);
        summary.Text = LauncherText.Get("仅检查登录服务的连通性，不发送账号或令牌。");
        copy.IsEnabled = failure != null;
    }

    private void SetOverview(int? failures) {
        if (failures == 0) {
            string subtitle = failure == null ? LauncherText.Get("仅检查网络连通性，不验证账号。") :
                LauncherText.Format("上次登录 · {0} · {1}", MicrosoftLoginNetwork.StageName(failure.Stage), Short(failure.Reason));
            overview.Content = Banner(LauncherText.Get("登录站点均有响应"), subtitle, true, failure?.EndpointSummary);
            if (failure != null) advice.Text = failure.Kind is LoginFailureKind.Limited or LoginFailureKind.Account or LoginFailureKind.Service
                ? failure.Advice : LauncherText.Get("本次检测仅确认网络连通性。请返回账号页重试登录。");
        } else if (failure != null) {
            string stage = MicrosoftLoginNetwork.StageName(failure.Stage);
            string attempts = LauncherText.Format("已尝试 {0} 次", failure.Attempts);
            overview.Content = Banner(Short(failure.Reason), stage + "  ·  " + attempts, false, failure.EndpointSummary);
            advice.Text = failure.Kind == LoginFailureKind.Refused
                ? LauncherText.Get("请检查系统代理、加速器和防火墙设置，或换用手机热点重试。") : failure.Advice;
        } else {
            overview.Content = failures == null ? null : Banner(LauncherText.Format("{0} 个站点连接异常", failures.Value),
                LauncherText.Get("仅检查网络连通性，不验证账号。"), false);
        }
    }

    private void SetChecking(bool checking) {
        spinner.IsActive = checking;
        spinner.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
        // Keep the list in place while refreshing so that the modal does not shrink and immediately expand.
        table.Opacity = checking ? .48 : 1;
        table.IsEnabled = !checking;
        if (checking) {
            section.Text = count.Text = "";
        } else {
            if (probes.Count == 0) {
                table.Visibility = Visibility.Collapsed;
                results.Children.Clear();
                SetOverview(null);
            }
            SetCommand((Button)diagnose, LauncherText.Get("重新检测"), RefreshIcon);
        }
    }

    private void ShowResults(IReadOnlyList<MicrosoftLoginProbe> rows) {
        if (rows.Count == 0) {
            summary.Text = LauncherText.Get("网络诊断未完成，请稍后重试。");
            return;
        }
        int failed = rows.Count(row => row.Failure != null);
        SetOverview(failed);
        section.Text = LauncherText.Get(failure == null ? "检测结果" : "网络诊断");
        summary.Text = "";
        count.Text = failed == 0 ? LauncherText.Format("{0} 项全部通过", rows.Count) :
            LauncherText.Format("{0} 项通过 · {1} 项异常", rows.Count - failed, failed);
        count.SetResourceReference(TextBlock.ForegroundProperty, failed == 0 ? Good : Secondary);
        results.Children.Clear();
        foreach (var row in rows.OrderByDescending(row => row.Failure.HasValue))
            results.Children.Add(ServiceRow(row, results.Children.Count == 0));
        table.Visibility = Visibility.Visible;
        if (IsVisible) StaggeredEntrance.Play(results.Children.Cast<UIElement>());
    }

    private static string Short(string reason) => reason.TrimEnd('。', '.');

    private static Border ServiceRow(MicrosoftLoginProbe probe, bool first) {
        bool failed = probe.Failure.HasValue;
        var header = new Grid { MinHeight = 34 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 120 });
        var glyph = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0) };
        var tint = new System.Windows.Shapes.Ellipse { Opacity = .15 };
        tint.SetResourceReference(Shape.FillProperty, failed ? Problem : Good);
        glyph.Children.Add(tint);
        glyph.Children.Add(Stroke(failed ? "M2,2 L10,10 M2,10 L10,2" : "M1,6 L4.5,9.5 11,2.5",
            failed ? Problem : Good, failed ? 9 : 12, 1.75));
        header.Children.Add(glyph);
        var service = Label(probe.Service, 14, Primary);
        service.VerticalAlignment = VerticalAlignment.Center;
        service.FontWeight = FontWeights.Medium;
        Grid.SetColumn(service, 1);
        header.Children.Add(service);
        var latency = Label($"{probe.ElapsedMs} ms", 12.5, Secondary);
        latency.VerticalAlignment = VerticalAlignment.Center;
        latency.Margin = new Thickness(10, 0, 6, 0);
        Grid.SetColumn(latency, 2);
        header.Children.Add(latency);
        var outcome = Label(Short(probe.Result), 13, failed ? Problem : Primary);
        outcome.TextAlignment = TextAlignment.Right;
        outcome.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(outcome, 3);
        header.Children.Add(outcome);

        var data = new WrapPanel { Margin = new Thickness(30, 0, 0, 7) };
        foreach (string part in new[] { probe.Host, probe.Route, probe.Status is { } code ? $"HTTP {code}" : "" }) {
            if (part.Length == 0) continue;
            var block = Label(part, 12, Secondary);
            block.Margin = new Thickness(0, 1, 17, 2);
            data.Children.Add(block);
        }
        var item = new Expander { Header = header, Content = data, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        item.SetResourceReference(StyleProperty, "GlassPresentationExpander");
        AutomationProperties.SetAutomationId(item, "MicrosoftLogin.Probe." + probe.Host);
        AutomationProperties.SetName(item, $"{probe.Service} · {probe.Result} · {latency.Text}");
        var box = new Border { Child = item, Padding = new Thickness(13, 2, 12, 2), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0) };
        box.SetResourceReference(Border.BorderBrushProperty, Edge);
        return box;
    }

    private static FrameworkElement Banner(string title, string subtitle, bool available, string? hint = null) {
        string tone = available ? Good : Problem;
        var box = new Grid { ClipToBounds = true, MinHeight = 86, ToolTip = hint };
        var wash = new Border { CornerRadius = new CornerRadius(14), Opacity = .105 };
        wash.SetResourceReference(Border.BackgroundProperty, tone);
        box.Children.Add(wash);
        var content = new Grid { Margin = new Thickness(17, 12, 16, 12) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.3, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 160 });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var heading = Label(title, 18, tone);
        heading.FontWeight = FontWeights.SemiBold;
        text.Children.Add(heading);
        text.Children.Add(Label(subtitle, 13, Primary, 5));
        content.Children.Add(text);
        var art = ConnectionArt(tone, available);
        Grid.SetColumn(art, 1);
        content.Children.Add(art);
        box.Children.Add(content);
        return box;
    }

    // A single vector drawing, scalable with the dialog and tinted by the current palette.
    private static Viewbox ConnectionArt(string tone, bool available) {
        var canvas = new Canvas { Width = 158, Height = 58, IsHitTestVisible = false };
        void Draw(string path, double thickness, double opacity = 1) {
            var stroke = new Path { Data = Geometry.Parse(path), StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, Opacity = opacity };
            stroke.SetResourceReference(Shape.StrokeProperty, tone);
            canvas.Children.Add(stroke);
        }
        Draw("M9,16 H37 Q41,16 41,20 V35 Q41,39 37,39 H9 Q5,39 5,35 V20 Q5,16 9,16 Z M23,39 V45 M15,45 H31 M6,33 H40", 2);
        Draw("M122,39 A9,9 0 0 1 122,21 A13,13 0 0 1 147,24 A7.5,7.5 0 0 1 147,39 Z", 2);
        Draw("M48,28 H50 M55,28 H57 M62,28 H64 M94,28 H96 M101,28 H103 M108,28 H110", 2, .68);
        Draw("M79,10 A18,18 0 1 1 78.99,10 M79,4 A24,24 0 1 1 78.99,4", 1, .21);
        Draw("M79,16.5 A11.5,11.5 0 1 1 78.99,16.5", 2);
        Draw(available ? "M74,28 L77.5,31.5 84,24.5" : "M75,24 L83,32 M83,24 L75,32", 2);
        Draw("M46,8 V14 M43,11 H49 M112,42 V48 M109,45 H115 M135,5 H136 M38,51 H39", 1.5, .55);
        return new Viewbox { Child = canvas, Stretch = Stretch.Uniform, MaxHeight = 58 };
    }

    private const string PulseIcon = "M1,10 H5 L8,2 12,18 15,10 H19";
    private const string RefreshIcon = "M17,8 A7,7 0 1 0 16,14 M17,3 V8 H12";
    private const string CopyIcon = "M7,7 H17 V18 H7 Z M13,4 V2 H2 V13 H4";

    private static Path Stroke(string geometry, string? brush, double size, double thickness) {
        var line = new Path { Data = Geometry.Parse(geometry), Width = size, Height = size, Stretch = Stretch.Uniform,
            StrokeThickness = thickness, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center };
        if (brush != null) line.SetResourceReference(Shape.StrokeProperty, brush);
        return line;
    }

    private static Button Command(string text, string id, Action invoke) {
        bool check = id == "MicrosoftLogin.Diagnose";
        var button = GlassControls.Command(text, invoke, tone: check ? GlassControls.Tone.Primary : GlassControls.Tone.Normal);
        AutomationProperties.SetAutomationId(button, id);
        button.Margin = new Thickness(0, 5, 8, 0);
        SetCommand(button, text, check ? PulseIcon : CopyIcon);
        return button;
    }

    private static void SetCommand(Button button, string text, string icon) {
        var glyph = Stroke(icon, null, 15, 1.55);
        glyph.Margin = new Thickness(0, 0, 7, 0);
        glyph.SetBinding(Shape.StrokeProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        label.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, label } };
        AutomationProperties.SetName(button, text);
    }
}
