// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using Kit = PCL.OnboardingKit;
using ShapePath = System.Windows.Shapes.Path;

namespace PCL;

internal sealed partial class GlassOnboardingFlow
{
    private static LinearGradientBrush GuideGradient(byte alpha = 255) =>
        new(Color.FromArgb(alpha, 69, 184, 205), Color.FromArgb(alpha, 243, 99, 147), 0);

    private FrameworkElement NeuroWelcome()
    {
        var root = _pageRoot!;
        root.MaxWidth = 760;
        AutomationProperties.SetAutomationId(root, "Neuro.Guide.Welcome");
        var hero = new Grid { MinHeight = 196 };
        hero.ColumnDefinitions.Add(new ColumnDefinition());
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(.9, GridUnitType.Star) });
        var marks = NeuroUpdateArt.GuideMarks();
        marks.HorizontalAlignment = HorizontalAlignment.Left;
        var title = Text("欢迎加入蜂群", 34, FontWeights.Bold);
        if (_view.TryFindResource("GlassDisplayFont") is FontFamily display) title.FontFamily = display;
        title.Margin = new Thickness(0, 17, 0, 6);
        var caption = Note("让 Neuro 和 Evil 带你熟悉 PCL Living Fork。");
        caption.FontSize = 14;
        var copy = new StackPanel {
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { marks, title, caption }
        };
        hero.Children.Add(copy);
        if (!SystemParameters.HighContrast) {
            var art = GuideTwins();
            Grid.SetColumn(art, 1);
            hero.Children.Add(art);
        } else Grid.SetColumnSpan(copy, 2);

        var steps = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 16, -5, 0) };
        steps.Children.Add(Tile("M8,5 L19,12 L8,19 Z", "认识启动器", "启动游戏、下载资源和播放音乐"));
        steps.Children.Add(Tile(OfflineGlyph, "登录账号", "正版、离线或外置登录"));
        steps.Children.Add(Tile("M12,4 V15 M7,10 L12,15 L17,10 M5,19 H19", "装好游戏", "选择版本、加载器或整合包"));
        steps.Children.Add(Tile("M4,6 H20 M4,12 H20 M4,18 H14", "熟悉界面", "找到常用功能和双子壁纸"));
        var skip = Kit.Button(LauncherText.Get("跳过"), Kit.Kind.Quiet, Decline);
        var start = Kit.Button(LauncherText.Get("开始引导"), Kit.Kind.Primary,
            () => Go(OnboardingStep.Introduction, +1));
        start.MinWidth = 132;
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 22, 0, 0) };
        DockPanel.SetDock(start, Dock.Right);
        footer.Children.Add(skip);
        footer.Children.Add(start);
        var column = new StackPanel { Children = { hero, steps, footer } };
        root.Children.Add(new ScrollViewer {
            Style = GlassDialogControls.Style("GlassPresentationScrollViewer"),
            Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        });
        // The welcome cards arrive as the shadow clears the glass.
        Kit.Rise(hero, 12, 380, 100);
        Kit.Rise(steps, 12, 380, 200);
        Kit.Rise(footer, 10, 340, 300);
        return root;
    }

    private static FrameworkElement GuideTwins()
    {
        // The portrait layers share the same bounds and scale only down on
        // small windows. No artwork overlaps the text or the CTA hit area.
        var stage = new Grid { Width = 344, Height = 202, IsHitTestVisible = false };
        var panel = new Border {
            Margin = new Thickness(7, 39, 7, 0), CornerRadius = new CornerRadius(20),
            Background = GuideGradient(52), BorderBrush = GuideGradient(116), BorderThickness = new Thickness(1)
        };
        stage.Children.Add(panel);
        var trace = new ShapePath {
            Data = Geometry.Parse("M8,103 H48 L64,87 H115 M8,118 H25 L47,140 H96 M336,109 H316 L298,91 H244 M336,128 H314 L291,151 H259"),
            Stroke = GuideGradient(166), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round
        };
        stage.Children.Add(trace);
        var neuro = NeuroUpdateArt.GuidePortrait(false);
        var evil = NeuroUpdateArt.GuidePortrait(true);
        if (neuro != null && evil != null) {
            Portrait(neuro, 34, "Neuro");
            Portrait(evil, 162, "Evil");
        } else {
            // Standalone builds without the optional local postcard set.
            stage.Children.Add(new Image { Source = NeuroIntroVisual.Load("Twins", 600), Stretch = Stretch.Uniform });
        }
        var sparkle = new ShapePath {
            Data = Geometry.Parse("M17,66 Q19,77 28,78 Q19,79 17,90 Q15,79 6,78 Q15,77 17,66Z M318,146 Q320,156 328,157 Q320,158 318,168 Q316,158 308,157 Q316,156 318,146Z"),
            Fill = GuideGradient()
        };
        stage.Children.Add(sparkle);
        stage.Children.Add(new Image {
            Source = NeuroMotifs.Gear.Value, Width = 35, Height = 31,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 23, 4, 0)
        });
        return new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = stage,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };

        void Portrait(ImageSource source, double x, string name)
        {
            var portrait = new Image {
                Source = source, Height = 200, Width = 150, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(x, 0, 0, 0)
            };
            RenderOptions.SetBitmapScalingMode(portrait, BitmapScalingMode.HighQuality);
            AutomationProperties.SetAutomationId(portrait, "Neuro.Guide." + name);
            stage.Children.Add(portrait);
        }
    }

    private static FrameworkElement GuideStepHeader(FrameworkElement steps)
    {
        var marks = new Viewbox { Child = NeuroUpdateArt.GuideMarks(), Height = 34,
            Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        steps.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Children = { marks, steps } };
    }
}
