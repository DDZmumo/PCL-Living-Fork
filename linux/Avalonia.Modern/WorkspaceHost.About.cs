// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static readonly Dictionary<string, Bitmap> Art = [];
    private static Image Artwork(string path, int size)
    {
        if (!Art.TryGetValue(path, out var bitmap))
        {
            using var stream = AssetLoader.Open(new Uri("avares://PCLLF.Avalonia.Modern/Assets/" + path));
            Art[path] = bitmap = new Bitmap(stream);
        }
        return new Image { Width = size, Height = size, Source = bitmap, Stretch = Stretch.UniformToFill };
    }

    // The same artwork and stroked symbols used by the shared WPF About view.
    private const string AboutHeart = "M10,17 L2.7,9.8 C-2,4.5 5,-1 10,4.2 C15,-1 22,4.5 17.3,9.8 Z";
    private const string AboutArrow = "M3,15 L15,3 M5,3 H15 V13";
    private const string AboutRefresh = "M17,8 A7.5,7.5 0 1 0 16.5,14 M17,2 V8 H11";
    private const string AboutPeople = "M2,18 C2,11 14,11 14,18 M11.5,6.5 A3.5,3.5 0 1 1 4.5,6.5 A3.5,3.5 0 1 1 11.5,6.5 M15,4 A3,3 0 0 1 15,10 M16,13 Q20,14 20,18";
    private const string AboutInfo = "M19,10 A9,9 0 1 0 1,10 A9,9 0 1 0 19,10 M10,6 V6.4 M10,10 V14";
    private const string AboutPrivacy = "M10,1 L18,4 V9 Q18,15 10,19 Q2,15 2,9 V4 Z M6.5,10 L9,12.5 L14,7.5";
    private const string AboutDocument = "M3,1 H12 L17,6 V19 H3 Z M12,1 V6 H17 M7,10 H13 M7,14 H12";

    private static Viewbox Skyline()
    {
        var picture = new Canvas { Width = 216, Height = 128, IsHitTestVisible = false };
        void Draw(string path, double opacity, double stroke = 0)
        {
            var shape = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(path), Opacity = opacity, StrokeThickness = stroke,
                StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round };
            shape.Bind(stroke > 0 ? Avalonia.Controls.Shapes.Shape.StrokeProperty : Avalonia.Controls.Shapes.Shape.FillProperty,
                new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Ink"));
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

    private Button AboutCommand(string title, string path, Action run, bool primary = false)
    {
        var button = Btn(title, run);
        var icon = Glyph(path);
        icon.Margin = default;
        icon.Width = icon.Height = 14;
        icon.StrokeThickness = 1.45;
        button.Content = Row(icon, Text(title, 13, primary));
        button.Padding = new Thickness(13, 0);
        if (primary) button.Classes.Add("emphasis");
        Avalonia.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    private static Border CreditPhoto(AboutContent.Credit person, int size)
    {
        var head = new Border { Width = size, Height = size, CornerRadius = new(size / 2d), ClipToBounds = true };
        if (person.Image != null) head.Child = Artwork("Heads/" + Path.GetFileName(person.Image), size);
        return head;
    }

    private Control CreditRow(AboutContent.Credit person, int size = 32)
    {
        var name = Stack(Text(person.Name, person == AboutContent.Author ? 15 : 14, true), Hint(person.Info));
        name.Spacing = 2;
        var head = CreditPhoto(person, size);
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(name, 1);
        row.Children.Add(head);
        row.Children.Add(name);
        if (person.Action?.Address is string url)
        {
            var action = person == AboutContent.Author ? AboutCommand(person.Action.Caption, AboutHeart, () => OpenInformationSite(url))
                : Symbol(AboutArrow, person.Action.Caption, () => OpenInformationSite(url));
            if (person != AboutContent.Author) action.Width = action.Height = 30;
            Grid.SetColumn(action, 2);
            row.Children.Add(action);
        }
        return row;
    }

    private void AboutPage()
    {
        var people = new Grid { ColumnDefinitions = new("*,Auto,*"), ColumnSpacing = 14 };
        var rule = Divider();
        rule.Width = 1;
        rule.Child = null;
        Grid.SetColumn(rule, 1);
        people.Children.Add(rule);
        var maintainer = CreditRow(AboutContent.Maintainer);
        Grid.SetColumn(maintainer, 2);
        people.Children.Add(CreditRow(AboutContent.Contributor));
        people.Children.Add(maintainer);
        var brand = new BrandMark { Width = 56, Height = 56 };
        var build = Row(Chip("开发版", 12, true), Hint("基线版本 1.8.4"));
        build.Spacing = 8;
        var name = Stack(Text("PCL Living Fork", 23, true), build);
        name.Spacing = 4;
        var info = Stack(Leading(brand, name, 14), Text("基于 PCL 的第三方修改版", 13),
            Row(AboutCommand("检查更新", AboutRefresh, () => Go(Route.Updates), true),
                AboutCommand(AboutContent.Repository.Caption, AboutArrow, () => OpenInformationSite(Repository))));
        var artwork = Skyline();
        var middle = new Grid { ColumnDefinitions = new("3*,2*") };
        middle.ColumnDefinitions[1].MaxWidth = 240;
        Grid.SetColumn(artwork, 1);
        middle.Children.Add(info);
        middle.Children.Add(artwork);
        middle.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 475;
            artwork.IsVisible = !compact;
            middle.ColumnDefinitions[0].MinWidth = compact ? 0 : 288;
            Grid.SetColumnSpan(info, compact ? 2 : 1);
        };
        var summary = Stack(CreditRow(AboutContent.Author, 36), Divider(), middle, Divider(), people);
        summary.Spacing = 12;
        var details = Stack();
        details.Spacing = 0;
        void Disclosure(string title, string icon, Func<Control[]> contents)
        {
            var panel = Stack();
            panel.IsVisible = false;
            panel.Margin = new Thickness(10, 10);
            var chevron = Glyph("M7,4 L15,12 7,20");
            chevron.Width = chevron.Height = 9;
            chevron.Margin = default;
            var circle = Surface(chevron, "Picked", 13, false);
            circle.Width = circle.Height = 26;
            var end = Row();
            if (icon == AboutPeople)
            {
                var faces = Row();
                faces.Spacing = 0;
                foreach (var person in AboutContent.Credits.Take(3))
                {
                    var photo = CreditPhoto(person, 21);
                    if (faces.Children.Count > 0) photo.Margin = new Thickness(-5, 0, 0, 0);
                    faces.Children.Add(photo);
                }
                end.Children.Add(faces);
                end.Children.Add(Hint(AboutContent.Credits.Length.ToString()));
            }
            end.Spacing = 10;
            end.Children.Add(circle);
            var rotation = new RotateTransform();
            chevron.RenderTransform = rotation;
            var motion = new Motion(chevron, 0, .3, .92, v => rotation.Angle = 90 * v);
            var header = Btn(title, () =>
            {
                if (panel.Children.Count == 0) panel.Children.AddRange(contents());
                panel.IsVisible = !panel.IsVisible;
                motion.To(panel.IsVisible ? 1 : 0, !Data.Motion);
            });
            header.Classes.Clear(); header.Classes.Add("row");
            header.Padding = new Thickness(0);
            var glyph = Glyph(icon);
            glyph.StrokeThickness = 1.45;
            glyph.Opacity = .84;
            header.Content = Pair(Leading(glyph, Text(title, 14, true), 10), end);
            header.Height = 40;
            if (details.Children.Count > 0) details.Children.Add(Divider());
            details.Children.Add(header);
            details.Children.Add(panel);
        }
        Control[] ContentRows(IEnumerable<string> paragraphs, IEnumerable<AboutContent.Link> links) =>
            [.. paragraphs.Select(line => (Control)Text(line, 13)),
                .. links.Where(l => l.Address?.StartsWith("https://") == true).Select(l => Btn(l.Caption, () => OpenInformationSite(l.Address!)))];
        Disclosure("原项目鸣谢", AboutPeople, () => AboutContent.Credits.Select(c => CreditRow(c)).ToArray());
        Disclosure("项目说明", AboutInfo, () => ContentRows(AboutContent.ProjectText, AboutContent.ProjectLinks));
        Disclosure("隐私与法律", AboutPrivacy, () => ContentRows(AboutContent.LegalText, AboutContent.LegalLinks));
        Disclosure("许可与版权声明", AboutDocument, () =>
            [.. AboutContent.OfflineText.Select(Hint), Btn("打开程序目录", () => Open(AppContext.BaseDirectory)),
                .. AboutContent.Licenses.Select(license => Caption(license.Name, license.Copyright))]);
        Add(new GlassPanel { Child = summary, Padding = new Thickness(19, 11), Margin = new Thickness(0, 2, 10, 0) },
            new GlassPanel { Child = details, Padding = new Thickness(18, 3), Margin = new Thickness(0, 0, 10, 0) });
    }

    private void HelpPage()
    {
        var query = Edit("搜索帮助");
        var area = Stack();
        var entries = new (string Title, string Description, Route Page)[] {
            ("添加已有游戏", "选择含有 versions、libraries、assets 的游戏目录，然后选择实例。", Route.Instances),
            ("无法启动", $"选择匹配的 {DesktopTarget.Current.JavaArch} Java。也可在实例概览检查文件，或查看启动日志。", Route.Java),
            ("游戏窗口标题", "可使用 {version}、{name}、{user} 替换游戏版本、实例名称及玩家名。" + DesktopTarget.Current.TitleHelp, Route.Launch),
            ("登录与试玩", "未登录时会进行单人试玩。快速进入世界和服务器需要有效的正版登录。", Route.Accounts),
            ("陶瓦联机", "下载并启用陶瓦联机后，房主进入游戏并将世界开放至局域网。好友可以使用房间码加入。", Route.Link)
        };
        void Filter()
        {
            area.Children.Clear();
            foreach (var entry in entries.Where(e => (e.Title + e.Description).Contains(query.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)))
            {
                var text = Stack(Text(entry.Description), Nav(Group.For(entry.Page).Title, entry.Page));
                text.IsVisible = false;
                var title = Btn(entry.Title, () => text.IsVisible = !text.IsVisible);
                title.Classes.Clear(); title.Classes.Add("row");
                title.Content = Pair(Text(entry.Title, 15, true), Glyph("M7,4 L15,12 7,20"));
                area.Children.Add(Card(title, text));
            }
            if (area.Children.Count == 0) area.Children.Add(Card(Hint("没有匹配的帮助条目。")));
        }
        var bar = SearchBar(query, () => { Filter(); return Task.CompletedTask; });
        bar.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(bar);
        Add(area);
        query.TextChanged += (_, _) => Filter();
        Filter();
    }
}
