// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private static void OpenInformationSite(string url)
    {
        if (!LauncherLinks.TryOpen(url, Visit)) throw new IOException("地址无效。");
    }

    private int selectedLinks;

    private void LinksPage()
    {
        var list = viewer;
        var groups = LauncherLinks.Categories.Select(LinkGroup).ToArray();
        var tabs = Row();
        tabs.Spacing = 0;
        var buttons = new List<Button>();
        var thumb = Surface(new Border(), "Picked", 14);
        thumb.Width = 82;
        thumb.Height = 28;
        thumb.HorizontalAlignment = HorizontalAlignment.Left;
        thumb.IsHitTestVisible = false;
        thumb.BorderThickness = new Thickness(.8);
        var shift = new TranslateTransform();
        thumb.RenderTransform = shift;
        var motion = new Motion(thumb, 0, .32, .86, value => shift.X = value);
        void Select(int index, bool animate = true)
        {
            if (animate && selectedLinks == index) return;
            selectedLinks = index;
            for (int i = 0; i < buttons.Count; i++)
            {
                buttons[i].FontWeight = index == i ? FontWeight.SemiBold : FontWeight.Normal;
                buttons[i].Opacity = index == i ? 1 : .81;
            }
            motion.To(82 * index, !animate || !Data.Motion);
            for (int i = 0; i < groups.Length; i++) groups[i].IsVisible = index == 0 || index == i + 1;
            list.Offset = default;
        }
        foreach (var tab in LauncherLinks.Categories.Select(group => group.Tab).Prepend("全部"))
        {
            int index = buttons.Count;
            var button = Btn(tab, () => Select(index));
            button.Classes.Clear();
            button.Classes.Add("segment");
            button.Width = 82;
            AutomationProperties.SetName(button, LauncherText.Get(tab));
            buttons.Add(button);
            tabs.Children.Add(button);
        }
        var filter = new GlassPanel { Child = new Grid { Children = { thumb, tabs } },
            CornerRadius = new(17), Padding = new Thickness(3) };
        AutomationProperties.SetName(filter, LauncherText.Get("链接分类"));
        documentHost.RowDefinitions = new("Auto,*");
        Grid.SetRow(list, 1);
        documentHost.Children.Add(new Viewbox
        {
            Child = filter, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 10, 10)
        });
        body.MaxWidth = 1050;
        body.Margin = new Thickness(0, 4, 10, 6);
        body.Spacing = 8;
        body.Children.AddRange(groups);
        Select(selectedLinks, false);
    }

    private StackPanel LinkGroup(LauncherLinks.Category group)
    {
        var header = Row(Text(group.Heading, 16, true), Hint(group.Sites.Length.ToString()));
        header.Spacing = 9;
        header.Margin = new Thickness(2, 0, 0, 0);
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -10, 0) };
        foreach (var site in group.Sites) grid.Children.Add(LinkCard(site));
        grid.SizeChanged += (_, e) => grid.Columns = e.NewSize.Width >= 738 ? 3 : e.NewSize.Width >= 452 ? 2 : 1;
        return Stack(header, grid);
    }

    private Control LinkCard(LauncherLinks.Site site)
    {
        Control icon;
        if (site.Icon is { } file)
        {
            var image = Artwork("Links/" + file, 34);
            image.Stretch = Stretch.Uniform;
            icon = image;
        }
        else
        {
            var symbol = Glyph("M15,7 H9 Q5,7 5,11 V25 Q5,29 9,29 H23 Q27,29 27,25 V19 M15,19 L29,5 M19,5 H29 V15");
            symbol.Width = symbol.Height = 24;
            symbol.StrokeThickness = 2.3;
            symbol.Margin = new Thickness(5);
            icon = symbol;
        }
        var arrow = Glyph("M2,12 L12,2 M3,2 H12 V11");
        arrow.Width = arrow.Height = 14;
        arrow.Stretch = Stretch.None;
        arrow.StrokeThickness = 1.5;
        arrow.Opacity = .85;
        arrow.Margin = default;
        var text = Stack(Text(site.Name, 14.5, true), Hint(site.Description));
        text.Spacing = 2;
        var button = Btn(site.Name, () => OpenInformationSite(site.Url));
        button.Classes.Clear();
        var content = Pair(Leading(icon, text), arrow);
        content.ColumnSpacing = 8;
        button.Content = content;
        button.Classes.Add("row");
        button.CornerRadius = new CornerRadius(8);
        button.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        button.HorizontalContentAlignment = button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        button.Padding = new Thickness(13, 9, 11, 9);
        button.MinHeight = 57;
        ToolTip.SetTip(button, site.Url);
        AutomationProperties.SetName(button, LauncherText.Get(site.Name));
        AutomationProperties.SetHelpText(button, LauncherText.Get(site.Description) + " · " + site.Url);
        return new GlassPanel { Child = button, CornerRadius = new(8), Margin = new Thickness(0, 0, 10, 10) };
    }
}
