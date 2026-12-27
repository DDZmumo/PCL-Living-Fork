// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MeloongCore;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;

namespace PCL;

internal sealed class GlassAboutPage : ContentControl
{
    private readonly GlassPageResources _resources;
    private readonly Button _update;
    internal ScrollViewer Scroll { get; }

    private const string Heart = "M10,17 L2.7,9.8 C-2,4.5 5,-1 10,4.2 C15,-1 22,4.5 17.3,9.8 Z";
    private const string Arrow = "M3,15 L15,3 M5,3 H15 V13";
    private const string Refresh = "M17,8 A7.5,7.5 0 1 0 16.5,14 M17,2 V8 H11";
    private const string People = "M2,18 C2,11 14,11 14,18 M11.5,6.5 A3.5,3.5 0 1 1 4.5,6.5 A3.5,3.5 0 1 1 11.5,6.5 M15,4 A3,3 0 0 1 15,10 M16,13 Q20,14 20,18";
    private const string Info = "M19,10 A9,9 0 1 0 1,10 A9,9 0 1 0 19,10 M10,6 V6.4 M10,10 V14";
    private const string Privacy = "M10,1 L18,4 V9 Q18,15 10,19 Q2,15 2,9 V4 Z M6.5,10 L9,12.5 L14,7.5";
    private const string Document = "M3,1 H12 L17,6 V19 H3 Z M12,1 V6 H17 M7,10 H13 M7,14 H12";

    internal GlassAboutPage()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        _update = Command(LauncherText.Get("检查更新"), Refresh, ModSecret.UpdateCheckByButton, primary: true);

        // Keep the original author's credit and support link first, including on narrow screens.
        var overview = new StackPanel();
        overview.Children.Add(Person(AboutContent.Author, original: true));
        overview.Children.Add(Rule());
        overview.Children.Add(Identity());
        overview.Children.Add(Rule());
        overview.Children.Add(Team());

        var details = new StackPanel();
        details.Children.Add(Detail("原项目鸣谢", People, () => Credits(AboutContent.Credits), showAvatars: true));
        details.Children.Add(Rule());
        details.Children.Add(Detail("项目说明", Info, () => TextSection(AboutContent.ProjectText, AboutContent.ProjectLinks)));
        details.Children.Add(Rule());
        details.Children.Add(Detail("隐私与法律", Privacy, () => TextSection(AboutContent.LegalText, AboutContent.LegalLinks)));
        details.Children.Add(Rule());
        details.Children.Add(Detail("许可与版权声明", Document, Licenses));

        var main = Plate(overview, new Thickness(18, 0, 18, 0));
        main.Margin = new Thickness(0, 0, 0, 12);
        var more = Plate(details, new Thickness(18, 3, 18, 3));
        var stack = new StackPanel { Margin = new Thickness(0, 8, 10, 10), MaxWidth = 800, Children = { main } };
#if NEURO_SCENE
        var platforms = Plate(NeuroAboutLinks.Build(_resources, ModBase.OpenWebsite), new Thickness(8, 6, 8, 6));
        platforms.Margin = new Thickness(0, 0, 0, 12);
        stack.Children.Add(platforms);
#endif
        stack.Children.Add(more);
#if NEURO_SCENE
        if (NeuroSceneOptions.Enabled)
        {
            var credits = Detail("Neuro-sama 主题鸣谢", Heart, () => NeuroCredits.Build(_resources), expanded: true);
            var theme = Plate(credits, new Thickness(18, 3, 18, 3));
            theme.Margin = new Thickness(0, 12, 0, 0);
            stack.Children.Add(theme);
        }
#endif
        Scroll = new ScrollViewer { Content = stack, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly };
        SmoothScroll.SetIsEnabled(Scroll, true);
        Content = new ScrollEdgeFade(Scroll);
        Loaded += (_, _) => RefreshPalette();
    }

    private static FrameworkElement Plate(UIElement body, Thickness padding)
    {
        var plate = GlassPageResources.Plate(body, new Thickness());
        plate.Padding = padding;
        return plate;
    }

    internal void Open()
    {
        // The page is cached across changes to the modpack and visibility settings.
        bool showUpdate = !ModModpackMode.Enabled && !LauncherAppearanceSettings.Hidden("UiHiddenPageSetup") &&
            !LauncherAppearanceSettings.HideSetup((int)FormMain.PageSubType.SetupUpdate);
        _update.Visibility = showUpdate ? Visibility.Visible : Visibility.Collapsed;
        RefreshPalette();
        Scroll.ScrollToTop();
    }

    internal void RefreshPalette() => _resources.ApplyPalette();

    private static Border Rule()
    {
        var line = new Border { Height = 1, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "GlassPresentationSeparator");
        return line;
    }

    private TextBlock Label(string text, double size = 14)
    {
        var label = _resources.Text(text);
        label.FontSize = size;
        label.FontWeight = FontWeights.SemiBold;
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    private Grid Identity()
    {
        var identity = new Grid { Margin = new Thickness(0, 14, 0, 14) };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 240 });
#if NEURO_SCENE
        var artwork = NeuroAboutDiagram.Build();
        AutomationProperties.SetAutomationId(artwork, "Neuro.About.Diagram");
#else
        var artwork = Skyline();
#endif
        Grid.SetColumn(artwork, 1);
        identity.Children.Add(artwork);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        identity.Children.Add(info);
        var brand = new DockPanel();
#if NEURO_SCENE
        var marks = NeuroUpdateArt.AboutMarks();
        brand.Children.Add(marks);
#else
        if (LauncherEdition.WpfMark is { } mark)
        {
            var logo = new Path { Data = mark, Width = 56, Height = 56, Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            logo.SetResourceReference(Path.FillProperty, "GlassPresentationText");
            brand.Children.Add(logo);
        }
#endif
        var title = Label("PCL Living Fork", 23);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
#if NEURO_SCENE
        var build = _resources.Note(ModBase.NeuroVersionDisplay, 12.5);
        build.Margin = new Thickness(0, 4, 0, 0);
        build.TextWrapping = TextWrapping.Wrap;
#else
        var version = _resources.Note(ModBase.VersionBaseName == "dev_edition"
            ? $"{LauncherText.Get("基线版本")} {ModBase.ReleaseBaselineVersion}" : ModBase.VersionBaseName, 12);
        version.VerticalAlignment = VerticalAlignment.Center;
        version.Margin = new Thickness(8, 0, 0, 0);
        var build = new WrapPanel { Margin = new Thickness(0, 4, 0, 0),
            Children = { GlassControls.GroupChip(LauncherText.Get(ModBase.BuildTypeDisplay)), version } };
#endif
        var captions = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, build } };
#if NEURO_SCENE
        var core = _resources.Note(ModBase.NeuroCoreDisplay, 12);
        core.Margin = new Thickness(0, 2, 0, 0);
        core.TextWrapping = TextWrapping.Wrap;
        captions.Children.Add(core);
#endif
        brand.Children.Add(captions);
        info.Children.Add(brand);
        var description = _resources.Note(LauncherText.Get("基于 PCL 的第三方修改版"), 13);
        description.Margin = new Thickness(0, 10, 0, 8);
        info.Children.Add(description);
        var repo = AboutContent.Repository;
        var actions = new WrapPanel { Margin = new Thickness(0, 0, -8, -4) };
        actions.Children.Add(_update);
        actions.Children.Add(Command(LauncherText.Get(repo.Caption), Arrow, () => ModBase.OpenWebsite(repo.Address!)));
        info.Children.Add(actions);
        identity.SizeChanged += (_, args) => {
            if (!args.WidthChanged) return;
            // Reserve enough room for both commands before fitting the artwork.
#if NEURO_SCENE
            bool stacked = args.NewSize.Width < 580;
            bool compact = args.NewSize.Width < 380;
            DockPanel.SetDock(marks, stacked ? Dock.Top : Dock.Left);
            marks.Margin = stacked ? new Thickness(0, 0, 0, 10) : new Thickness(0, 0, 18, 0);
            identity.ColumnDefinitions[0].MinWidth = compact ? 0 : stacked ? 242 : 426;
#else
            bool compact = args.NewSize.Width < 475;
            identity.ColumnDefinitions[0].MinWidth = compact ? 0 : 288;
#endif
            artwork.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumnSpan(info, compact ? 2 : 1);
        };
        return identity;
    }

    private Grid Team()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = Person(AboutContent.Contributor);
        var right = Person(AboutContent.Maintainer);
        var line = Rule();
        line.Width = 1;
        line.Height = double.NaN;
        line.Margin = new Thickness(14, 14, 16, 14);
        Grid.SetColumn(line, 1);
        Grid.SetColumn(right, 2);
        grid.Children.Add(left);
        grid.Children.Add(line);
        grid.Children.Add(right);
        return grid;
    }

    private static Image Avatar(AboutContent.Credit credit, double size)
    {
        var radius = size / 2;
        var image = new Image { Width = size, Height = size, Stretch = Stretch.UniformToFill,
            Source = (ImageSource)new MyBitmap(credit.Image!), Clip = new EllipseGeometry(new Point(radius, radius), radius, radius) };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return image;
    }

    private DockPanel Person(AboutContent.Credit credit, bool original = false, bool details = false)
    {
        var row = new DockPanel { Margin = new Thickness(0, details ? 7 : 10, 0, details ? 7 : 10) };
        if (credit.Image != null)
        {
            var photo = Avatar(credit, original ? 36 : 32);
            photo.Margin = new Thickness(0, 0, 11, 0);
            row.Children.Add(photo);
        }
        if (credit.Action is { } link)
        {
            Button button;
            if (original)
                button = Command(LauncherText.Get(link.Caption), Heart, () => ModBase.OpenWebsite(link.Address!));
            else if (details) button = Link(link);
            else
            {
                button = GlassControls.Circle(Arrow, LauncherText.Get(link.Caption), GlassControls.CircleKind.Subtle);
                button.Click += (_, _) => ModBase.OpenWebsite(link.Address!);
            }
            button.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        var note = _resources.Note(LauncherText.Get(credit.Info), 12);
        note.Margin = new Thickness(0, 2, 0, 0);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center,
            Children = { Label(LauncherText.Get(credit.Name), original ? 15 : 14), note } });
        return row;
    }

    private StackPanel Credits(IEnumerable<AboutContent.Credit> credits)
    {
        var list = new StackPanel();
        foreach (var credit in credits) list.Children.Add(Person(credit, details: true));
        return list;
    }

    private static Path Glyph(string data, double size) => new() {
        Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform, StrokeThickness = 1.45,
        StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    private static Button Command(string text, string icon, Action invoke, bool primary = false)
    {
        var button = GlassControls.Command(text, invoke, primary ? GlassControls.Tone.Primary : GlassControls.Tone.Normal);
        var glyph = Glyph(icon, 14);
        glyph.Margin = new Thickness(0, 0, 8, 0);
        glyph.SetBinding(Path.StrokeProperty, new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        label.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, label } };
        button.Margin = new Thickness(0, 0, 8, 4);
        button.Padding = new Thickness(13, 0, 13, 0);
        AutomationProperties.SetName(button, text);
        return button;
    }

    private Grid Detail(string title, string icon, Func<UIElement> build, bool showAvatars = false, bool expanded = false)
    {
        var section = Section(LauncherText.Get(title), build);
        if (expanded) section.IsExpanded = true;
        var header = (TextBlock)section.Header;
        header.Margin = new Thickness(30, 0, showAvatars ? 98 : 0, 0);
        header.VerticalAlignment = VerticalAlignment.Center;
        header.MinHeight = 20;
        var glyph = Glyph(icon, 16);
        glyph.SetResourceReference(Path.StrokeProperty, "GlassPresentationSecondary");
        var rail = new DockPanel { Height = 36, Margin = new Thickness(0, 0, 40, 0),
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, LastChildFill = false, Children = { glyph } };
        if (showAvatars)
        {
            var faces = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < Math.Min(3, AboutContent.Credits.Length); i++)
            {
                var face = Avatar(AboutContent.Credits[i], 21);
                face.Margin = new Thickness(i == 0 ? 0 : -5, 0, 0, 0);
                faces.Children.Add(face);
            }
            var count = _resources.Note(AboutContent.Credits.Length.ToString(), 12);
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = new Thickness(8, 0, 0, 0);
            faces.Children.Add(count);
            DockPanel.SetDock(faces, Dock.Right);
            rail.Children.Add(faces);
        }
        return new Grid { Margin = new Thickness(0, 2, 0, 2), Children = { section, rail } };
    }

    private Expander Section(string title, Func<UIElement> build)
    {
        var expander = new Expander { Header = Label(title), Style = _resources.Style("GlassPresentationExpander") };
        AutomationProperties.SetName(expander, title);
        expander.Expanded += OnExpand;
        return expander;

        void OnExpand(object? sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, expander)) return;
            expander.Expanded -= OnExpand;
            Dispatcher.InvokeAsync(() =>
            {
                try { expander.Content = build(); }
                catch (Exception error)
                {
                    Logger.Warn(error, "加载关于页内容失败");
                    expander.Content = _resources.Note(LauncherText.Get("无法读取此内容。"), 13);
                }
            }, DispatcherPriority.Background);
        }
    }

    // A single theme-coloured block landscape. No animation loop or network artwork.
    private static Viewbox Skyline()
    {
        var picture = new Canvas { Width = 216, Height = 128, IsHitTestVisible = false };
        void Draw(string path, double opacity, double stroke = 0)
        {
            var shape = new Path { Data = Geometry.Parse(path), Opacity = opacity, StrokeThickness = stroke,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            shape.Data.Freeze();
            shape.SetResourceReference(stroke > 0 ? Path.StrokeProperty : Path.FillProperty, "GlassPresentationText");
            picture.Children.Add(shape);
        }

        // Isometric island and floating blocks.
        Draw("M10,84 L82,120 M12,68 L122,123 M100,120 L204,68 M146,120 L206,90 M10,92 L162,16 M36,103 L197,22", .095, 1);
        Draw("M48,68 L116,34 L184,68 L116,102 Z", .14);
        Draw("M48,68 L116,102 V122 L48,88 Z", .21);
        Draw("M184,68 L116,102 V122 L184,88 Z", .07);
        Draw("M48,68 L116,34 L184,68 V88 L116,122 L48,88 Z M48,68 L116,102 L184,68 M116,102 V122", .56, 1.25);
        Draw("M48,74 L116,108 L184,74 M60,80 V91 M76,88 V98 M96,98 V110 M135,101 V110 M158,87 V101 M173,81 V92", .32, 1);
        Draw("M55,80 l7,3.5 v4 l-7,-3.5 Z M84,96 l8,4 v5 l-8,-4 Z M120,114 l6,-3 v4 l-6,3 Z M151,96 l7,-3.5 v4 l-7,3.5 Z", .19);
        Draw("M72,80 l28,-14 30,15 30,-15 M86,87 l14,-7 16,8 14,-7 M130,95 l30,-15 M62,61 l21,10", .26, 1);
        // A pair of block trees.
        Draw("M89,45 V64 L97,68 V49 Z M139,51 V66 L145,69 V54 Z", .44);
        Draw("M73,30 L97,18 L121,30 L97,42 Z M129,42 L145,34 L161,42 L145,50 Z", .48);
        Draw("M73,30 L97,42 V58 L73,46 Z M129,42 L145,50 V61 L129,53 Z", .32);
        Draw("M121,30 L97,42 V58 L121,46 Z M161,42 L145,50 V61 L161,53 Z", .14);
        Draw("M73,30 L97,18 L121,30 V46 L97,58 L73,46 Z M73,30 L97,42 L121,30 M97,42 V58 M97,58 V68 L104,64 V55 M89,54 V64 L97,68 M129,42 L145,34 L161,42 V53 L145,61 L129,53 Z M129,42 L145,50 L161,42 M145,50 V69 L151,66 V58 M139,58 V66 L145,69", .68, 1.15);
        Draw("M23,51 l9,-4.5 9,4.5 v9 l-9,4.5 -9,-4.5 Z M23,51 l9,4.5 9,-4.5 M32,55.5 v9 M168,22 l11,-5.5 11,5.5 v11 l-11,5.5 -11,-5.5 Z M168,22 l11,5.5 11,-5.5 M179,27.5 v11", .48, 1);
        Draw("M23,51 l9,-4.5 9,4.5 -9,4.5 Z M168,22 l11,-5.5 11,5.5 -11,5.5 Z", .28);
        Draw("M55,22 V32 M50,27 H60 M134,11 V17 M131,14 H137 M197,47 V55 M193,51 H201 M29,83 V89 M26,86 H32", .7, 1.4);
        return new Viewbox { Child = picture, MaxHeight = 124, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    }

    private StackPanel TextSection(IEnumerable<string> paragraphs, IEnumerable<AboutContent.Link> links)
    {
        var stack = new StackPanel();
        foreach (string line in paragraphs)
        {
            var text = _resources.Text(LauncherText.Get(line));
            if (line is "隐私声明与个人信息保护政策" or "其他信息") text.FontWeight = FontWeights.SemiBold;
            text.FontSize = 13;
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(0, 0, 0, 8);
            stack.Children.Add(text);
        }
        var actions = new WrapPanel();
        foreach (var link in links) actions.Children.Add(Link(link));
        if (actions.Children.Count > 0) stack.Children.Add(actions);
        return stack;
    }

    private UIElement Licenses()
    {
        var stack = new StackPanel();
        stack.Children.Add(Section(LauncherText.Get("离线许可与来源"), () => {
            var offline = TextSection(AboutContent.OfflineText, AboutContent.OfflineLinks);
            offline.Children.Add(LicenseText("ThirdParty.txt"));
            return offline;
        }));
        foreach (var license in AboutContent.Licenses)
        {
            var text = TextSection([license.Name, license.Copyright], license.Actions);
            ((TextBlock)text.Children[0]).FontWeight = FontWeights.SemiBold;
            text.Margin = new Thickness(0, 6, 0, 11);
            string[] files = license.Name switch {
                "Java Launch Wrapper 1.4.4" => ["JavaLaunchWrapper/NOTICE.txt", "JavaLaunchWrapper/LICENSE.txt"],
                "LWJGL Unsafe Agent 2.0" => ["LwjglUnsafeAgent/NOTICE.txt", "MeloongCore.txt"],
                "Transformer Discovery Service 1.0" => ["HMCLTransformerDiscoveryService/NOTICE.txt",
                    "HMCLTransformerDiscoveryService/LICENSE", "HMCLTransformerDiscoveryService/ADDITIONAL_TERMS.md"],
                "Markdig" => ["Markdig.txt"], "MeloongCore" => ["MeloongCore.txt"], ".NET runtime / CoreCLR" => ["dotnet-runtime.txt"], _ => []
            };
            if (files.Length > 0) text.Children.Add(Section(LauncherText.Get("随程序附带的许可"), () => LicenseText(files)));
            stack.Children.Add(Rule());
            stack.Children.Add(text);
        }
        return stack;
    }

    private TextBox LicenseText(params string[] files) => new()
    {
        Text = string.Join("\n\n", System.Linq.Enumerable.Select(files, AboutLicenses.Read)),
        TextWrapping = TextWrapping.Wrap, IsReadOnly = true, AcceptsReturn = true, MaxHeight = 365,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Style = _resources.Style("GlassPresentationTextBox")
    };

    private Button Link(AboutContent.Link link)
    {
        var button = GlassControls.Command(LauncherText.Get(link.Caption), size: GlassControls.Size.Compact);
        button.Margin = new Thickness(0, 0, 8, 4);
        button.Click += (_, _) =>
        {
            if (link.Address is { Length: > 0 } address) ModBase.OpenWebsite(address);
            else if (link.Caption == "保存对应源码") AboutLicenses.SaveTransformerSource();
        };
        return button;
    }
}
