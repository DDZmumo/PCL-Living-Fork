// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.LinksPage;
using static PCLLF.Modern.LogPages;
using static PCLLF.Modern.SettingsPages;

namespace PCLLF.Modern;

internal sealed partial class AboutPage : WorkspacePage
{
    internal AboutPage(WorkspacePages pages) : base(pages) { }

    private static readonly Dictionary<string, Bitmap> Art = [];
    internal static Image Artwork(string path, int size)
    {
        if (!Art.TryGetValue(path, out var bitmap))
        {
            using var stream = AssetLoader.Open(new Uri("avares://PCLLF.Avalonia.Modern/Assets/" + path));
            Art[path] = bitmap = path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                ? LinkIconFrame(stream) : new Bitmap(stream);
        }
        var image = new Image { Width = size, Height = size, Source = bitmap, Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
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
        => AboutCommand(title, path, () => { run(); return Task.CompletedTask; }, primary);

    private Button AboutCommand(string title, string path, Func<Task> run, bool primary = false)
    {
        var button = AsyncBtn(title, run);
        var icon = Glyph(path);
        icon.Margin = default;
        icon.Width = icon.Height = 14;
        icon.StrokeThickness = 1.45;
        var content = Row(icon, Text(title, 13, primary));
        content.Spacing = 8;
        button.Content = content;
        button.Padding = new Thickness(13, 0);
        button.MinWidth = 88;
        if (primary) button.Classes.Add("emphasis");
        Avalonia.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    private static Border CreditPhoto(AboutContent.Credit person, int size)
    {
        var head = new Border { Width = size, Height = size, CornerRadius = new(size / 2d), ClipToBounds = true };
        if (person.Image != null)
        {
            var photo = Artwork("Heads/" + Path.GetFileName(person.Image), size);
            photo.Clip = new EllipseGeometry(new Rect(0, 0, size, size));
            head.Child = photo;
        }
        return head;
    }

    private Button CompactLink(AboutContent.Link link) => CompactCommand(link.Caption,
        () => { Pages.Links.OpenInformationSite(link.Address); return Task.CompletedTask; });

    private Button CompactCommand(string title, Func<Task> action)
    {
        var command = AsyncBtn(title, action);
        command.Height = 30;
        command.MinHeight = 0;
        command.FontSize = 13;
        command.Padding = new Thickness(10, 0);
        command.Margin = new Thickness(0, 0, 8, 4);
        return command;
    }

    private Control CreditRow(AboutContent.Credit person, bool details = false)
    {
        bool original = person == AboutContent.Author;
        var name = Lines(2, Text(person.Name, original ? 15 : 14, true), Hint(person.Info));
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Margin = new Thickness(0, details ? 7 : 10) };
        if (person.Image != null)
        {
            var photo = CreditPhoto(person, original ? 36 : 32);
            photo.Margin = new Thickness(0, 0, 11, 0);
            row.Children.Add(photo);
        }
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        if (person.Action is { } action)
        {
            var command = original ? AboutCommand(action.Caption, AboutHeart, () => Pages.Links.OpenInformationSite(action.Address))
                : details ? CompactLink(action) : Symbol(AboutArrow, action.Caption, () => Pages.Links.OpenInformationSite(action.Address));
            if (!original && !details)
            {
                command.Width = command.Height = 30;
                command.CornerRadius = new CornerRadius(15);
                command.Classes.Add("infoCircle");
                if (command.Content is Control glyph) glyph.Width = glyph.Height = 13;
            }
            command.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(command, 2);
            row.Children.Add(command);
        }
        return row;
    }

    private async Task CheckAboutUpdate()
    {
        var token = Token;
        var info = await Downloads.Json(Repository.Replace("https://github.com/", "https://api.github.com/repos/") + "/releases/latest", token);
        token.ThrowIfCancellationRequested();
        var tag = (string?)info["tag_name"] ?? throw new InvalidDataException("无法读取发布信息。");
        if (await vm.Confirm("检查更新", $"当前为开发版，基线版本 1.8.4。\n最新公开版本为 {tag}。是否打开发布页？") &&
            !token.IsCancellationRequested && !vm.IsPageHidden(Route.Updates) && !PackGuard.ModeEnabled())
            Pages.Links.OpenInformationSite(Repository + "/releases");
    }

    internal void Show()
    {
        body.MaxWidth = 800;
        body.Margin = new Thickness(0, 8, 10, 10);
        body.Spacing = 12;
        var people = new Grid { ColumnDefinitions = new("*,Auto,*") };
        var rule = Divider();
        rule.Width = 1;
        rule.Child = null;
        rule.Margin = new Thickness(14, 14, 16, 14);
        Grid.SetColumn(rule, 1);
        var maintainer = CreditRow(AboutContent.Maintainer);
        Grid.SetColumn(maintainer, 2);
        people.Children.AddRange([CreditRow(AboutContent.Contributor), rule, maintainer]);
        var brand = new BrandMark { Width = 56, Height = 56 };
        var version = Hint("基线版本 1.8.4");
        version.Margin = new Thickness(8, 0, 0, 0);
        // GlassControls.GroupChip is taller than a resource-row tag.
        var edition = Chip("开发版", 12, true);
        edition.MinHeight = 22;
        edition.CornerRadius = new CornerRadius(6);
        edition.Padding = new Thickness(8, 2);
        var build = new WrapPanel { Children = { edition, version } };
        var name = Lines(4, Text("PCL Living Fork", 23, true), build);
        var description = Note("基于 PCL 的第三方修改版");
        description.FontSize = 13;
        description.Margin = new Thickness(0, 10, 0, 8);
        var update = AboutCommand("检查更新", AboutRefresh, CheckAboutUpdate, true);
        update.IsVisible = !vm.IsPageHidden(Route.Updates) && !PackGuard.ModeEnabled();
        var repo = AboutCommand(AboutContent.Repository.Caption, AboutArrow, () => Pages.Links.OpenInformationSite(AboutContent.Repository.Address));
        update.Margin = repo.Margin = new Thickness(0, 0, 8, 4);
        var fontNotice = Text("界面字体 · HarmonyOS Sans SC", 13);
        fontNotice.Margin = new Thickness(0, 0, 0, 12);
        var info = Lines(0, Leading(brand, name, 14), description, fontNotice,
            new WrapPanel { Margin = new Thickness(0, 0, -8, -4), Children = { update, repo } });
        var artwork = Skyline();
        var middle = new Grid { ColumnDefinitions = new("3*,2*"), Margin = new Thickness(0, 14) };
        middle.ColumnDefinitions[1].MaxWidth = 240;
        Grid.SetColumn(artwork, 1);
        middle.Children.AddRange([info, artwork]);
        middle.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 475;
            artwork.IsVisible = !compact;
            middle.ColumnDefinitions[0].MinWidth = compact ? 0 : 288;
            Grid.SetColumnSpan(info, compact ? 2 : 1);
        };
        var summary = Lines(0, CreditRow(AboutContent.Author), Divider(), middle, Divider(), people);
        var details = Lines(0);
        void SectionRow(string title, string icon, Func<Control> buildContent)
        {
            var glyph = Glyph(icon);
            glyph.StrokeThickness = 1.45;
            glyph.Opacity = .84;
            glyph.Margin = default;
            StackPanel? faces = null;
            if (icon == AboutPeople)
            {
                faces = Row();
                faces.Spacing = 0;
                foreach (var person in AboutContent.Credits.Take(3))
                {
                    var photo = CreditPhoto(person, 21);
                    if (faces.Children.Count > 0) photo.Margin = new Thickness(-5, 0, 0, 0);
                    faces.Children.Add(photo);
                }
                var count = Hint(AboutContent.Credits.Length.ToString());
                count.Margin = new Thickness(8, 0, 8, 0);
                faces.Children.Add(count);
            }
            var section = Disclosure(title, buildContent, caption: Leading(glyph, Text(title, 14, true), 14),
                extra: faces, deferred: true);
            section.Margin = new Thickness(0, 2);
            if (details.Children.Count > 0) details.Children.Add(Divider());
            details.Children.Add(section);
        }
        SectionRow("原项目鸣谢", AboutPeople, () => Lines(0, AboutContent.Credits.Select(c => CreditRow(c, true)).ToArray()));
        SectionRow("项目说明", AboutInfo, () => AboutText(AboutContent.ProjectOverview.Add(
            "预览版默认使用 Modrinth。使用 CurseForge 需设置 PCL_CURSEFORGE_API_KEY 并重启。"), AboutContent.ProjectLinks));
        SectionRow("隐私与法律", AboutPrivacy, () => AboutText(AboutContent.LegalText, AboutContent.LegalLinks));
        SectionRow("许可与版权声明", AboutDocument, LicenseList);
        // GlassSurface measures its .7 DIP border in addition to AboutView's
        // padding. Here the border is painted within the panel.
        Add(new GlassPanel { Child = summary, Padding = new Thickness(18.7, .7), CornerRadius = new(14) },
            new GlassPanel { Child = details, Padding = new Thickness(18.7, 3.7), CornerRadius = new(14) });
    }

    private StackPanel AboutText(IEnumerable<string> paragraphs, IEnumerable<AboutContent.Link> links, bool source = false)
    {
        var stack = Lines(0);
        foreach (var paragraph in paragraphs)
        {
            var label = Text(paragraph, 13, paragraph is "隐私声明与个人信息保护政策" or "其他信息");
            label.Margin = new Thickness(0, 0, 0, 8);
            stack.Children.Add(label);
        }
        var actions = new WrapPanel();
        foreach (var link in links) actions.Children.Add(CompactLink(link));
        if (source) actions.Children.Add(CompactCommand("保存对应源码", async () =>
        {
            using var archive = new MemoryStream();
            InformationCatalog.SaveSource(archive);
            var path = await Pages.Logs.SaveZip("保存组件对应源码", TransformerSourceArchive.FileName);
            if (path == null) return;
            await File.WriteAllBytesAsync(path, archive.ToArray());
            vm.Notify("已保存 Transformer Discovery Service 对应源码。");
        }));
        if (actions.Children.Count > 0) stack.Children.Add(actions);
        return stack;
    }

    private Control LicenseList()
    {
        TextBox Read(IEnumerable<string> files)
        {
            var text = Edit("", string.Join("\n\n", files.Select(InformationCatalog.LicenseText)));
            text.AcceptsReturn = text.IsReadOnly = true;
            text.VerticalContentAlignment = VerticalAlignment.Top;
            text.TextWrapping = TextWrapping.Wrap;
            text.Height = double.NaN;
            text.MaxHeight = 365;
            ScrollViewer.SetVerticalScrollBarVisibility(text, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
            return text;
        }
        var list = Lines(0, Disclosure("离线许可与来源", () =>
        {
            var offline = AboutText(AboutContent.OfflineText, AboutContent.OfflineLinks);
            offline.Children.Add(Read([AboutContent.ThirdPartyNotices]));
            return offline;
        }, deferred: true));
        list.Children.Add(Divider());
        list.Children.Add(Disclosure("HarmonyOS Sans SC · Copyright 2021 Huawei Device Co., Ltd.",
            () => Read(["HarmonyOS-Sans.txt"]), deferred: true));
        foreach (var license in AboutContent.Licenses)
        {
            var block = AboutText([license.Name, license.Copyright], license.Actions, license.IncludesSource);
            ((TextBlock)block.Children[0]).FontWeight = FontWeight.SemiBold;
            block.Margin = new Thickness(0, 6, 0, 11);
            if (!license.Files.IsEmpty)
                block.Children.Add(Disclosure("随程序附带的许可", () => Read(license.Files), deferred: true));
            list.Children.Add(Divider());
            list.Children.Add(block);
        }
        return list;
    }
}
