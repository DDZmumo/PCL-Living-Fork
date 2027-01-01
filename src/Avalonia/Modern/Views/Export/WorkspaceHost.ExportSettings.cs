// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private static Border ExportArrow()
    {
        var glyph = Glyph("M7,4 L15,12 7,20");
        glyph.Width = glyph.Height = 9;
        glyph.Margin = default;
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        var arrow = Surface(glyph, "Picked", 13, false);
        arrow.Width = arrow.Height = 26;
        arrow.VerticalAlignment = VerticalAlignment.Center;
        return arrow;
    }

    // GlassPresentationExpander keeps the badge stationary. The glyph alone turns
    // and can reverse without waiting for the body reveal or restarting at zero.
    private Motion ExportChevron(Button header, Border arrow)
    {
        var rotation = new RotateTransform();
        var glyph = arrow.Child!;
        glyph.RenderTransform = rotation;
        var track = Surface(new Border(), "Picked", 13, false);
        track.Opacity = .55;
        arrow.Child = null;
        arrow.Background = Brushes.Transparent;
        arrow.Child = new Grid { Children = { track, glyph } };
        var hover = new Motion(header, .55, .16, 1, t => track.Opacity = Motion.Unit(t));
        header.PropertyChanged += (_, e) =>
        {
            if (e.Property != Button.IsPressedProperty && e.Property != InputElement.IsPointerOverProperty &&
                e.Property != InputElement.IsKeyboardFocusWithinProperty) return;
            hover.To(header.IsPressed ? .75 : header.IsPointerOver || header.IsKeyboardFocusWithin ? 1 : .55,
                !Data.Motion || Data.VisualMode == 2 || !header.IsEffectivelyVisible);
        };
        return new Motion(header, 0, .33, .81, t => rotation.Angle = t * 90);
    }

    // Only standalone packages can be imported by this runtime. Keep the two other
    // WPF choices visible as unavailable descriptions, never as actionable switches.
    private static Border ExportMode(string title, string note, bool available)
    {
        var dot = new Border { Width = 9, Height = 9, CornerRadius = new(5), IsVisible = available };
        dot.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Ink"));
        var ring = new Border { Child = dot, Width = 15, Height = 15, CornerRadius = new(8),
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1.2) };
        ring.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Ink"));
        var label = Lines(5, Leading(ring, Text(title, 13, true), 8), Hint(note));
        var tile = Surface(label, available ? "Picked" : "Field", 10);
        tile.Margin = new Thickness(4);
        tile.Padding = new Thickness(12, 10);
        if (available) tile.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("Ink"));
        else { tile.IsEnabled = false; tile.Opacity = .68; }
        AutomationProperties.SetName(tile, title + " · " + note);
        return tile;
    }

    private Control ExportSettings(Instance game, ComboBox format, ToggleButton hosted, ComboBox compression,
        TextBlock summary, int excluded, Button read, Button save, StackPanel result)
    {
        var choices = new UniformGrid { Columns = 3, Margin = new Thickness(-4, -4, -4, 11) };
        choices.Children.Add(ExportMode("仅整合包", "用自己的启动器导入 ZIP 或 MRPACK", true));
        choices.Children.Add(ExportMode("附带启动器", "此桌面版暂不支持随包分发", false));
        choices.Children.Add(ExportMode("整合包模式", "需随包启动器，暂不支持", false));
        choices.SizeChanged += (_, e) => choices.Columns = e.NewSize.Width < 520 ? 1 : 3;
        var detail = Hint("");
        var standalone = Pair(Lines(3, Text("仅从 Modrinth 下载资源文件"), detail), hosted);
        standalone.Margin = new Thickness(0, 0, 0, 12);
        var include = new CheckBox { Content = Text("打包资源文件，以避免在导入时下载"), IsChecked = true };
        var warn = Hint("请确认模组和资源允许分发，未经许可请勿公开发布。");
        warn.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        bool advancedOpen = false, guideOpen = false;
        void Reflect()
        {
            bool local = hosted.IsChecked != true;
            include.IsChecked = local;
            Reveal(warn, local, !advancedOpen);
            detail.Text = local ? "已选择直接打包资源文件，请先确认分发权限。"
                : "仅发送资源归档的 SHA-512 校验值，未匹配时停止导出。文件夹和设置仍会打包。";
        }
        hosted.IsCheckedChanged += (_, _) => Reflect();
        include.IsCheckedChanged += (_, _) => hosted.IsChecked = include.IsChecked != true;
        Reflect();
        var isolation = new CheckBox { IsChecked = true, IsEnabled = false,
            Content = Text("开启该版本的版本隔离（导入时强制开启）") };
        var config = Surface(Hint("配置保存名称、版本、打包设置与列表选择。读取时忽略外部路径，保留当前图标。"), "Field");
        config.Padding = new Thickness(10, 7);
        // The bundled legacy guide describes shipping a Windows executable. Keep the
        // guidance local to the capabilities of this runtime and retain the open draft.
        var guide = Lines(5, Text("整合包制作指南", 14, true),
            Hint("1. 选择名称、版本和图标。留空时使用实例名称和版本号 1.0.0。"),
            Hint("2. 展开模组和资源包，核对需要的文件与依赖。检查模组配置，不要分享登录资料、私人存档或服务器地址。"),
            Hint("3. 在高级选项中选择 ZIP 或 MRPACK。使用 Modrinth 时，未匹配的文件会阻止导出。"),
            Hint("4. 从“安装整合包”导入到新实例，确认能正常启动后再分享。游戏本体和加载器需在导入时下载。"));
        guide.IsVisible = false;
        var showGuide = Btn("整合包制作指南", () =>
        {
            guideOpen = !guideOpen;
            Reveal(guide, guideOpen);
        });
        var commands = new WrapPanel();
        foreach (var button in new[] { read, save, showGuide })
        {
            button.Margin = new Thickness(0, 0, 8, 6);
            commands.Children.Add(button);
        }
        var policy = Hint((game.Isolated ? "" : "共用游戏目录可能包含其他实例的资源。") +
            $"已过滤 {excluded} 项。账号文件、检测到凭据的配置及链接不会加入列表。个人内容默认关闭，分享前请复核第三方内容。");
        var rule = Divider();
        rule.Margin = new Thickness(0, 8, 0, 0);
        var advanced = Lines(9, rule, isolation, warn, include, Pair(Text("文件格式"), format),
            Pair(Text("压缩方式"), compression), summary, policy, config, commands, guide);
        advanced.VerticalAlignment = VerticalAlignment.Top;
        advanced.IsVisible = false;
        var arrow = ExportArrow();
        var header = new Button
        {
            Classes = { "row" }, MinHeight = 36, Padding = new Thickness(0, 4),
            Margin = new Thickness(0, 5, 0, 0), Content = Pair(Text("高级选项", 14, true), arrow)
        };
        AutomationProperties.SetName(header, "高级选项");
        var turn = ExportChevron(header, arrow);
        void Expand(bool open)
        {
            if (open == advancedOpen) return;
            bool entering = open && !advanced.IsVisible;
            advancedOpen = open;
            if (!open && advanced.IsKeyboardFocusWithin) header.Focus();
            turn.To(open ? 1 : 0, !Data.Motion || Data.VisualMode == 2);
            Reveal(advanced, open);
            if (entering) Cascade(advanced.Children.Skip(1).Where(child => child.IsVisible && child != warn && child != guide));
        }
        header.Click += (_, _) => Expand(!advancedOpen);
        header.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right)) return;
            Expand(e.Key == Key.Right);
            e.Handled = true;
        };
        advanced.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !advancedOpen || format.IsDropDownOpen || compression.IsDropDownOpen) return;
            Expand(false);
            e.Handled = true;
        };
        return Lines(0, choices, standalone, Divider(), header, advanced, result);
    }
}
