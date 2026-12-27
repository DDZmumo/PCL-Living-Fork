// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PCL;

// Use the same bundled artwork as the workspace. No avatars or other
// external resources are requested when this section opens.
internal static class NeuroCredits
{
    internal static StackPanel Build(GlassPageResources resources)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        AutomationProperties.SetAutomationId(panel, "Neuro.Credits");
        var intro = resources.Text("感谢每一位为 Neuro 和 Evil 创作的画师、开发者和蜂群成员。");
        intro.FontSize = 13.5;
        intro.TextWrapping = TextWrapping.Wrap;
        intro.Margin = new Thickness(0, 0, 0, 6);
        panel.Children.Add(intro);

        Row(NeuroMotifs.Gear.Value, "《你的构成》 · 动态壁纸",
            "第四届 Neuro21 蜂群绘画大赛一等奖作品。意念艾特感叹号绘制原画，逆时针系制作动态壁纸。",
            ("原画 @lingyouzzz", "https://x.com/lingyouzzz"),
            ("动态制作 @_shinbaru", "https://x.com/_shinbaru"),
            ("Steam 创意工坊", "https://steamcommunity.com/sharedfiles/filedetails/?id=3853784226"));

        if (System.IO.File.Exists(NeuroSceneOptions.MachinePackage)) {
            Row(NeuroPostcards.MachineCredit(), "《Machine Love》 · 动态壁纸",
                "来自 Neuro-sama 社区合作企划，感谢意念艾特感叹号与逆时针系。壁纸采用原作画面和彩带粒子，原曲由 Jamie Paige 创作。",
                ("意念艾特感叹号", "https://x.com/lingyouzzz"),
                ("逆时针系", "https://x.com/_shinbaru"),
                ("Steam 创意工坊", "https://steamcommunity.com/sharedfiles/filedetails/?id=3523482736"));
        }

        Row(NeuroPostcards.Models(true, null), "Vedal AI · Neuro-sama 与 Evil Neuro",
            "双子立绘、Neuro-sama 字标和心形齿轮来自官网。展开侧栏的插画来自 Neuro 的博客。",
            ("双子官网", "https://vedal.ai/"), ("Evil Neuro 标志", "https://vedal.ai/img/logo-evil-neuro/evil-simple.png"), ("Neuro 的博客", "https://blog.neurosama.com/"));

        var gallery = resources.Text("侧栏小窗 · 蜂群插画");
        gallery.FontWeight = FontWeights.SemiBold;
        gallery.Margin = new Thickness(0, 22, 0, 0);
        panel.Children.Add(gallery);
        foreach (var card in NeuroPostcards.Gallery)
            Postcard(card, card.Title + "   ·   " + card.Byline, true);
        Postcard(NeuroPostcards.Lamp, NeuroPostcards.Lamp.Title, false);
        Postcard(NeuroPostcards.Albums, NeuroPostcards.Albums.Title, false);

        if (System.IO.Directory.Exists(System.IO.Path.Combine(NeuroSceneOptions.Assets, "Companions"))) {
            Row(NeuroPostcards.CompanionCredit(), "Neuron 与 Eviling · 双子桌宠",
                "Paccha 绘制角色，@promote. 与 @dalekcraft 制作原始配置，qingchenyouforcc 维护 NeurolingsCE 素材包。主页使用原始 PNG 帧，互动由启动器实现。",
                ("Paccha", "https://linktr.ee/paccha_"),
                ("NeurolingsCE-Qt", "https://github.com/qingchenyouforcc/NeurolingsCE-Qt"),
                ("桌宠素材库", "https://github.com/qingchenyouforcc/NeurolingsCE-Mascots-Staging"),
                ("CC BY-NC-SA 4.0", "https://creativecommons.org/licenses/by-nc-sa/4.0/"));
        }

        Row(NeuroIntroVisual.Load("Twins", 216), "启动画面 · 双子与无人机",
            "双子和无人机插画使用 OpenAI 的 GPT Image 生成。启动画面使用 PCL Living Fork 项目标志和 Neuro-sama 官方标志。",
            ("Neuro-sama 标志", "https://vedal.ai/img/logo-neuro-sama/simple/PNG/full/colored.png"),
            ("PCL Living Fork", "https://github.com/DDZmumo/PCL-Living-Fork"));

        Row(NeuroMotifs.Drone.Value, "WebWallGL · 壁纸渲染",
            "感谢 oneincase 开发 WebWallGL。启动器通过 WebView2 显示场景，用 K4os.Compression.LZ4 读取纹理，并在构建时用 FFmpeg 处理壁纸视频。",
            ("WebWallGL", "https://github.com/oneincase/webwallgl"),
            ("WebView2", "https://developer.microsoft.com/microsoft-edge/webview2/"),
            ("K4os.Compression.LZ4", "https://github.com/MiloszKrajewski/K4os.Compression.LZ4"),
            ("FFmpeg", "https://ffmpeg.org/"));

        Row(NeuroMotifs.Beats(!ModTheme.IsDarkTheme), "osu! · 视觉灵感",
            "下载页和资源详情中的数字圆环、节奏点和滑轨，设计灵感来自 osu!。",
            ("osu! 官网", "https://osu.ppy.sh/"));

        var notice = resources.Note("本主题为爱好者制作。插画、标志和第三方素材的权利归各自权利人所有。软件许可见下方「离线许可与来源」。", 12);
        notice.Margin = new Thickness(0, 14, 0, 4);
        notice.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(notice);
        return panel;

        void Postcard(NeuroPostcards.Postcard card, string title, bool fanArt)
        {
            var sources = fanArt ? card.Sources.Select(s => ("查看原帖 ↗", s.Url)).ToArray() : card.Sources;
            var links = Row(card.Draw(light: !ModTheme.IsDarkTheme, thumbnail: true), title, "", sources);
            var copy = new Button {
                Style = resources.Style("GlassPresentationRowButton"), Content = fanArt ? "复制作者与原帖" : "复制来源",
                MinHeight = 26, MinWidth = 0, FontSize = 12, Padding = new Thickness(7, 2, 7, 2), ToolTip = card.Byline
            };
            copy.SetResourceReference(Control.ForegroundProperty, "GlassPresentationSecondary");
            AutomationProperties.SetName(copy, "复制来源 · " + title);
            copy.Click += (_, _) => card.CopySource();
            links.Children.Add(copy);
        }

        WrapPanel Row(ImageSource? preview, string title, string description, params (string Name, string Url)[] sources)
        {
            var row = new Grid { Margin = new Thickness(0, 15, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            if (preview != null) {
                var picture = new Image { Source = preview, Width = 82, Height = 50, Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 16, 0), IsHitTestVisible = false };
                RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                row.Children.Add(picture);
            }
            var name = resources.Text(title);
            name.FontSize = 14;
            name.FontWeight = FontWeights.SemiBold;
            name.TextWrapping = TextWrapping.Wrap;
            var links = new WrapPanel();
            foreach (var (label, address) in sources) {
                var link = new Hyperlink(new Run(label)) { ToolTip = address };
                link.SetResourceReference(TextElement.ForegroundProperty, "GlassPresentationAccent");
                AutomationProperties.SetName(link, $"{title} · {label}");
                link.Click += (_, _) => ModBase.OpenWebsite(address);
                links.Children.Add(new TextBlock(link) { FontSize = 12.5, Margin = new Thickness(0, 5, 15, 2) });
            }
            var details = new StackPanel { Children = { name } };
            if (description.Length > 0) {
                var info = resources.Note(description, 12.5);
                info.TextWrapping = TextWrapping.Wrap;
                info.Margin = new Thickness(0, 3, 0, 0);
                details.Children.Add(info);
            }
            details.Children.Add(links);
            Grid.SetColumn(details, 1);
            row.Children.Add(details);
            panel.Children.Add(row);
            return links;
        }
    }
}
