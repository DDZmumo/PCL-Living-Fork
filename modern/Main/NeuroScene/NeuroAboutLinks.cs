// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace PCL;

internal static class NeuroAboutLinks
{
    // The official directory at vedal.ai is the source for both twins' accounts.
    // All symbols are local. Only a deliberate button click opens an external site.
    private const string Globe = "M11,1 A10,10 0 1 0 11,21 A10,10 0 1 0 11,1 M1,11 H21 M11,1 C5,4 5,18 11,21 C17,18 17,4 11,1 Z";
    private const string Bili = "M6,1 L10,5 M16,1 L12,5 M5,5 H17 Q21,5 21,9 V16 Q21,20 17,20 H5 Q1,20 1,16 V9 Q1,5 5,5 Z M7,10 V13 M15,10 V13";
    private const string Twitch = "M4,1 H21 V13 L15,19 H11 L7,23 V19 H2 V5 Z M5,3 V15 H10 V18 L13,15 H16 L19,12 V3 Z M10,6 H12 V12 H10 Z M15,6 H17 V12 H15 Z";
    private const string YouTube = "M4,3 Q12,2 20,3 Q23,3 23,7 Q24,11 23,16 Q23,19 20,19 Q12,20 4,19 Q1,19 1,16 Q0,11 1,7 Q1,3 4,3 Z M10,7 L17,11 L10,15 Z";
    private const string Discord = "M5,4 Q8,2 10,2 L11,4 H15 L16,2 Q19,2 22,4 Q26,10 26,17 Q23,20 20,20 L18,17 L20,16 Q13,19 6,16 L8,17 L6,20 Q3,20 0,17 Q0,10 5,4 Z M8,9 A2.2,2.6 0 1 0 8,14.2 A2.2,2.6 0 1 0 8,9 M18,9 A2.2,2.6 0 1 0 18,14.2 A2.2,2.6 0 1 0 18,9";
    private const string X = "M1,1 H7 L21,21 H15 Z M4,2.5 L15.8,19.5 H18.1 L6.2,2.5 Z M18,1 H20 L13.2,9 L12.2,7.6 Z M1,21 H3.2 L10,13 L9,11.6 Z";
    private const string Spotify = "M11,1 A10,10 0 1 0 11,21 A10,10 0 1 0 11,1 M5,8 Q12,6 17,9 M6,11.5 Q11,10 16,12.5 M7,15 Q11,13.8 15,16";
    private const string Blog = "M19,11 V19 Q19,21 17,21 H4 Q2,21 2,19 V6 Q2,4 4,4 H12 M9,11 L18,2 Q19,1 20,2 L21,3 Q22,4 21,5 L12,14 L8,15 Z";
    private const string Shop = "M3,7 H19 L21,20 Q21,21 20,21 H2 Q1,21 1,20 Z M7,10 V6 C7,0 15,0 15,6 V10";
    private const string TikTok = "M12,1 H16 Q16,6 21,6 V10 Q18,10 16,8 V15 A7,7 0 1 1 10,8.1 V12.1 A3,3 0 1 0 12,15 Z";
    private const string Reddit = "M3,11 C-1,8 3,4 6,8 Q12,5 18,8 C21,4 25,8 21,11 C23,22 1,22 3,11 Z M12,6 L14,1 L18,2 M21,2 A1.5,1.5 0 1 1 18,2 A1.5,1.5 0 1 1 21,2 M8,11 H8.6 M15.4,11 H16 M9,15 Q12,17 15,15";
    private const string GitHub = "M12,1 A11,11 0 0 0 8,22 V19 Q4,20 3,16 Q4,15 5,17 Q6,18 8,17 L9,16 C4,15 3,11 5.5,8 L5.5,5 Q7,5 9,6 Q12,5 15,6 Q17,5 18.5,5 L18.5,8 C21,11 20,15 15,16 Q16,17 16,19 V22 A11,11 0 0 0 12,1 Z";

    internal static FrameworkElement Build(GlassPageResources resources, Action<string> open)
    {
        var primary = new UniformGrid { Columns = 6 };
        var secondary = new UniformGrid { Columns = 6, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 5, 0, 0) };
        var root = new StackPanel { Children = { primary, secondary } };
        AutomationProperties.SetAutomationId(root, "Neuro.About.Links");
        AutomationProperties.SetName(root, "Neuro-sama 和 Evil Neuro 官方链接");
        root.SizeChanged += (_, e) => {
            if (!e.WidthChanged) return;
            double w = e.NewSize.Width;
            primary.Columns = secondary.Columns = w >= 612 ? 6 : w >= 306 ? 3 : w >= 204 ? 2 : 1;
        };
        Link(primary, "双子官网", "https://vedal.ai/", Globe);
        Link(primary, "哔哩哔哩", "https://space.bilibili.com/3546729368520811", Bili);
        Link(primary, "Twitch", "https://www.twitch.tv/vedal987", Twitch);
        Link(primary, "YouTube", "https://www.youtube.com/channel/UCLHmLrj4pHHg3-iBJn_CqxA", YouTube);
        Link(primary, "Discord", "https://discord.gg/gEKQRgp88x", Discord);

        var more = MakeButton("更多", "M2,6 L10,14 L18,6", out var chevron, out var label);
        chevron.RenderTransformOrigin = new Point(.5, .5);
        chevron.Width = 12;
        AutomationProperties.SetAutomationId(more, "Neuro.About.More");
        more.Click += (_, _) => {
            bool show = secondary.Visibility != Visibility.Visible;
            secondary.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            chevron.RenderTransform = show ? new RotateTransform(180) : Transform.Identity;
            label.Text = show ? "收起" : "更多";
            AutomationProperties.SetName(more, label.Text + "官方链接");
        };
        AutomationProperties.SetName(more, "更多官方链接");
        primary.Children.Add(more);

        Link(secondary, "Neuro", "https://x.com/NeurosamaAI", X, "X · @NeurosamaAI");
        Link(secondary, "Evil", "https://x.com/EvilNeuroAI", X, "X · @EvilNeuroAI");
        Link(secondary, "Vedal", "https://x.com/Vedal987", X, "X · @Vedal987");
        Link(secondary, "Neuro", "https://open.spotify.com/artist/7qFU02MvlE8O38L6ykvG3e", Spotify, "Spotify · Neuro-sama");
        Link(secondary, "Evil", "https://open.spotify.com/artist/3SixZhoZPawYUPyqZSdyrh", Spotify, "Spotify · Evil Neuro");
        Link(secondary, "官方切片", "https://www.youtube.com/@OfficialNeurosamaClips", YouTube);
        Link(secondary, "官方博客", "https://blog.neurosama.com/", Blog);
        Link(secondary, "官方商店", "https://neurosama.shop/", Shop);
        Link(secondary, "Twitch JP", "https://twitch.tv/vedal987_jp", Twitch);
        Link(secondary, "TikTok", "https://www.tiktok.com/@neurosamaai", TikTok);
        Link(secondary, "Reddit", "https://www.reddit.com/r/NeuroSama/", Reddit);
        Link(secondary, "GitHub", "https://github.com/vedalai", GitHub);
        return root;

        void Link(Panel parent, string caption, string url, string icon, string? name = null)
        {
            var link = MakeButton(caption, icon, out _, out _);
            link.ToolTip = name == null ? url : name + "\n" + url;
            AutomationProperties.SetName(link, name ?? caption);
            AutomationProperties.SetHelpText(link, url);
            link.Click += (_, _) => open(url);
            parent.Children.Add(link);
        }

        Button MakeButton(string caption, string icon, out Path graphic, out TextBlock text)
        {
            bool solid = icon is Twitch or YouTube or Discord or X or TikTok or GitHub;
            bool site = icon == Globe;
            var color = site ? "GlassPresentationAccent" : "GlassPresentationText";
            graphic = new Path {
                Data = Geometry.Parse(icon), Stretch = Stretch.Uniform,
                Width = 17, Height = 17, Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center, StrokeThickness = 1.7,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            graphic.SetResourceReference(solid ? Path.FillProperty : Path.StrokeProperty, color);
            text = resources.Text(caption);
            text.SetResourceReference(TextBlock.ForegroundProperty, color);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.FontWeight = site ? FontWeights.Bold : FontWeights.SemiBold;
            text.FontSize = 13;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { graphic, text } };
            var button = new Button {
                Style = resources.Style("GlassPresentationRowButton"),
                MinWidth = 0, Height = 36, MinHeight = 36, Padding = new Thickness(3, 0, 3, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = new Viewbox { Child = content, StretchDirection = StretchDirection.DownOnly }
            };
            if (site) button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationSelected");
            return button;
        }
    }
}
