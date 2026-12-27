// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>Local directory shared by both shells. Only an explicit click opens a website.</summary>
internal sealed class GlassLinksPage : ContentControl
{
    private sealed record Site(string Name, string Description, string Url, string? Icon = null);
    private sealed record Category(string Heading, Site[] Sites);

    private static readonly Category[] Categories = [
        new("游戏启动器", [
            new("PCL", "Plain Craft Launcher", "https://github.com/Meloong-Git/PCL", "pcl.png"),
            new("PCLSE", "Java 版与基岩版", PCLCS.SymbioLauncherSwitch.Repository, "pclse.png"),
            new("BedrockBoot", "基岩版启动器", "https://github.com/Round-Studio/BedrockBoot", "bedrockboot.png"),
            new("HMCL", "跨平台启动器", "https://hmcl.huangyuhui.net/", "hmcl.ico"),
            new("BakaXL", "Windows 启动器", "https://www.bakaxl.com/", "bakaxl.ico"),
            new("Prism Launcher", "多实例与整合包管理", "https://prismlauncher.org/", "prism.png"),
            new("PCL-CE", "PCL 社区版", "https://github.com/PCL-Community/PCL-CE", "pclce.png"),
            new("MultiMC", "独立管理多个实例", "https://multimc.org/"),
            new("Fold Craft Launcher", "在安卓上玩 Java 版", "https://fcl-team.github.io/", "fcl.png")
        ]),
        new("资源与社区", [
            new("Modrinth", "模组、光影与整合包", "https://modrinth.com/"),
            new("CurseForge", "模组与整合包下载", "https://www.curseforge.com/minecraft", "curseforge.ico"),
            new("MC 百科", "中文模组资料库", "https://www.mcmod.cn/", "mcmod.ico"),
            new("Minecraft", "游戏官网与最新资讯", "https://www.minecraft.net/zh-hans", "minecraft.png"),
            new("Minecraft Wiki", "游戏资料与教程", "https://zh.minecraft.wiki/", "wiki.png"),
            new("NameMC", "皮肤与披风", "https://namemc.com/")
        ]),
        new("实用工具", [
            new("mclo.gs", "分享与分析游戏日志", "https://mclo.gs/", "mclogs.ico"),
            new("Chunk Base", "种子地图与结构定位", "https://www.chunkbase.com/apps/seed-map"),
            new("Blockbench", "模型与动画编辑", "https://blockbench.net/", "blockbench.png"),
            new("MCreator", "可视化模组开发", "https://mcreator.net/", "mcreator.png"),
            new("Misode", "数据包生成器", "https://misode.github.io/", "misode.png"),
            new("MCStacker", "游戏指令生成器", "https://mcstacker.net/", "mcstacker.ico")
        ]),
        new("加载器与服务端", [
            new("Forge", "模组加载器", "https://files.minecraftforge.net/net/minecraftforge/forge/", "forge.png"),
            new("NeoForge", "模组加载器", "https://neoforged.net/", "neoforge.png"),
            new("Fabric", "轻量模组加载器", "https://fabricmc.net/", "fabric.png"),
            new("Quilt", "模组加载器", "https://quiltmc.org/", "quilt.png"),
            new("PaperMC", "高性能插件服务端", "https://papermc.io/", "paper.png"),
            new("Purpur", "可定制的服务端", "https://purpurmc.org/", "purpur.ico")
        ])
    ];

    internal ScrollViewer Scroll { get; }
    private readonly GlassPageResources _resources;
    private readonly bool _classic;
    private readonly Action<string> _openSite;

    internal GlassLinksPage(ScrollViewer? classicScroll = null, Action<string>? openSite = null)
    {
        _openSite = openSite ?? ModBase.OpenWebsite;
        _classic = classicScroll != null;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        var tabs = new GlassSegmentBar(new[] { "全部", "启动器", "资源", "工具", "游戏核心" }.Select(LauncherText.Get).ToArray(),
            82, LauncherText.Get("链接分类"), _classic);
        var filter = new Viewbox { Child = tabs, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = _classic ? new Thickness(24, 18, 24, 10) : new Thickness(0, 4, 10, 10) };
        layout.Children.Add(filter);

        var stack = new StackPanel { MaxWidth = 1050, Margin = _classic ? new Thickness(24, 4, 24, 10) : new Thickness(0, 4, 10, 6) };
        foreach (var group in Categories) stack.Children.Add(Group(group.Heading, group.Sites));
        Scroll = classicScroll ?? new ScrollViewer {
            Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
        Scroll.Content = stack;
        if (!_classic) SmoothScroll.SetIsEnabled(Scroll, true);
        FrameworkElement viewport = _classic ? Scroll : new ScrollEdgeFade(Scroll);
        Grid.SetRow(viewport, 1);
        layout.Children.Add(viewport);
        Content = layout;
        tabs.Select(0, animate: false);
        tabs.Selected += selected => {
            for (int i = 0; i < stack.Children.Count; i++)
                stack.Children[i].Visibility = selected == 0 || selected == i + 1 ? Visibility.Visible : Visibility.Collapsed;
            Scroll.ScrollToTop();
        };
        Loaded += (_, _) => RefreshPalette();
    }

    internal void Open() { RefreshPalette(); Scroll.ScrollToTop(); }
    internal void RefreshPalette() => _resources.ApplyPalette();

    private StackPanel Group(string heading, Site[] sites)
    {
        var title = _resources.Text(LauncherText.Get(heading));
        title.FontWeight = FontWeights.SemiBold;
        title.FontSize = 16;
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        var count = _resources.Note(sites.Length.ToString(), 12);
        count.Margin = new Thickness(9, 0, 0, 0);
        count.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 9),
            Children = { title, count } };
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -10, 0) };
        foreach (var site in sites) grid.Children.Add(Card(site));
        grid.SizeChanged += (_, e) => {
            if (e.WidthChanged) grid.Columns = e.NewSize.Width >= 738 ? 3 : e.NewSize.Width >= 452 ? 2 : 1;
        };
        return new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { header, grid } };
    }

    private FrameworkElement Card(Site site)
    {
        var name = LauncherText.Get(site.Name);
        var description = LauncherText.Get(site.Description);
        var row = new DockPanel();
        var icon = CreateIcon(site.Icon);
        icon.Width = icon.Height = 34;
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.IsHitTestVisible = false;
        row.Children.Add(icon);
        var arrow = new Path { Data = Geometry.Parse("M2,12 L12,2 M3,2 H12 V11"), StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 14, Height = 14, Opacity = .85, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        arrow.SetResourceReference(Path.StrokeProperty, "GlassPresentationSecondary");
        DockPanel.SetDock(arrow, Dock.Right);
        row.Children.Add(arrow);
        var title = _resources.Text(name);
        title.FontSize = 14.5;
        title.FontWeight = FontWeights.SemiBold;
        title.TextWrapping = TextWrapping.Wrap;
        var note = _resources.Note(description, 12);
        note.Margin = new Thickness(0, 2, 0, 0);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, note } });
        var button = new Button {
            Content = row, Tag = site.Url, ToolTip = site.Url, Cursor = Cursors.Hand,
            Template = (ControlTemplate)FindResource("GlassPresentationPlainButtonTemplate"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(13, 9, 11, 9), MinHeight = 57, Background = Brushes.Transparent, BorderThickness = new Thickness(1)
        };
        button.SetResourceReference(ForegroundProperty, "GlassPresentationText");
        button.SetResourceReference(BorderBrushProperty, "GlassPresentationEdge");
        GlassControls.ApplyButtonFeedback(button);
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, description + " · " + site.Url);
        button.Click += (_, _) => _openSite(site.Url);
        var margin = new Thickness(0, 0, 10, 10);
        if (_classic)
        {
            var card = ClassicPageStyle.Card(button, new Thickness());
            card.Margin = margin;
            return card;
        }
        var plate = GlassPageResources.Plate(button, margin);
        plate.Padding = new Thickness();
        plate.BorderThickness = new Thickness();
        plate.CornerRadius = GlassControls.ControlRadius;
        return plate;
    }

    // Keep links without bundled artwork local and theme-aware in both shells.
    private static FrameworkElement CreateIcon(string? file)
    {
        if (file is null)
        {
            var link = new Path {
                Data = Geometry.Parse("M15,7 H9 Q5,7 5,11 V25 Q5,29 9,29 H23 Q27,29 27,25 V19 M15,19 L29,5 M19,5 H29 V15"),
                StrokeThickness = 2.3, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            link.SetResourceReference(Path.StrokeProperty, "GlassPresentationText");
            return link;
        }

        // An ICO's first frame can be just 16 px.
        var uri = new Uri("/LivingPCL;component/Images/Links/" + file, UriKind.Relative);
        using var input = Application.GetResourceStream(uri).Stream;
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var image = decoder.Frames.OrderByDescending(frame => frame.PixelWidth).ThenByDescending(frame => frame.Format.BitsPerPixel).First();
        image.Freeze();
        var icon = new Image { Source = image, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        return icon;
    }
}
