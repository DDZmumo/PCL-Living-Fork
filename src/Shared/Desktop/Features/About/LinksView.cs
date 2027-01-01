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
using PCLCS.Applications;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>Local directory shared by both shells. Only an explicit click opens a website.</summary>
internal class LinksView : InformationView
{
    internal sealed record Layout(Thickness FilterMargin, Thickness ContentMargin, bool ClassicTabs,
        Func<Button, FrameworkElement> Card);

    private readonly Func<Button, FrameworkElement> _card;

    internal LinksView(InformationViewport viewport, Layout style, Action<string> openWebsite)
        : base(viewport.Scroll, openWebsite)
    {
        _card = style.Card;
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        var labels = LauncherLinks.Categories.Select(group => group.Tab).Prepend("全部").Select(LauncherText.Get).ToArray();
        var tabs = new GlassSegmentBar(labels, 82, LauncherText.Get("链接分类"), style.ClassicTabs);
        var filter = new Viewbox { Child = tabs, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = style.FilterMargin };
        layout.Children.Add(filter);

        var stack = new StackPanel { MaxWidth = 1050, Margin = style.ContentMargin };
        foreach (var group in LauncherLinks.Categories) stack.Children.Add(Group(group));
        Scroll.Content = stack;
        Grid.SetRow(viewport.Container, 1);
        layout.Children.Add(viewport.Container);
        Content = layout;
        tabs.Select(0, animate: false);
        tabs.Selected += selected => {
            for (int i = 0; i < stack.Children.Count; i++)
                stack.Children[i].Visibility = selected == 0 || selected == i + 1 ? Visibility.Visible : Visibility.Collapsed;
            Scroll.ScrollToTop();
        };
    }

    private StackPanel Group(LauncherLinks.Category group)
    {
        var title = _resources.Text(LauncherText.Get(group.Heading));
        title.FontWeight = FontWeights.SemiBold;
        title.FontSize = 16;
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        var count = _resources.Note(group.Sites.Length.ToString(), 12);
        count.Margin = new Thickness(9, 0, 0, 0);
        count.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 9),
            Children = { title, count } };
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -10, 0) };
        foreach (var site in group.Sites) grid.Children.Add(Card(site));
        grid.SizeChanged += (_, e) => {
            if (e.WidthChanged) grid.Columns = e.NewSize.Width >= 738 ? 3 : e.NewSize.Width >= 452 ? 2 : 1;
        };
        return new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { header, grid } };
    }

    private FrameworkElement Card(LauncherLinks.Site site)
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
        button.Click += (_, _) => OpenSite(site.Url);
        var card = _card(button);
        card.Margin = new Thickness(0, 0, 10, 10);
        return card;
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
        using var input = AboutResources.Open("Images/Links/" + file);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var image = decoder.Frames.OrderByDescending(frame => frame.PixelWidth).ThenByDescending(frame => frame.Format.BitsPerPixel).First();
        image.Freeze();
        var icon = new Image { Source = image, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        return icon;
    }
}
