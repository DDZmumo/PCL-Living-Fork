// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLLF.Wpf.Glass;
using Path = System.Windows.Shapes.Path;

namespace PCL;

/// <summary>
/// A call-to-action strip for the one thing on a resource page that needs attention: available updates. It names the
/// count, offers a primary action and a way to review first, and stays hidden while there is nothing to do.
/// </summary>
internal sealed class GlassUpdateBanner : ContentControl
{
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };

    internal GlassUpdateBanner(Action updateAll, Action review, Action dismiss)
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(0, 0, 0, 12);

        var badge = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var disc = new Ellipse();
        disc.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
        var arrow = new Path { Data = Geometry.Parse(ModBase.Logo.IconButtonArrowUp), Width = 12, Height = 12, Stretch = Stretch.Uniform };
        arrow.SetResourceReference(Shape.FillProperty, "GlassPresentationOnAccent");
        badge.Children.Add(disc);
        badge.Children.Add(arrow);

        _title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var reviewButton = GlassControls.Command(LauncherText.Get("查看"), review, size: GlassControls.Size.Compact);
        reviewButton.Margin = new Thickness(0, 0, GlassResourceToolbar.Gap, 0);
        var updateButton = GlassControls.Command(LauncherText.Get("全部更新"), updateAll, GlassControls.Tone.Primary, GlassControls.Size.Compact);
        var dismissButton = GlassControls.Close(LauncherText.Get("关闭模组更新提醒"), reviewButton.Height, 12, dismiss);
        dismissButton.Margin = new Thickness(4, 0, 0, 0);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0), Children = { reviewButton, updateButton, dismissButton } };

        var row = new Grid();
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_title, 1);
        Grid.SetColumn(actions, 2);
        row.Children.Add(badge);
        row.Children.Add(_title);
        row.Children.Add(actions);
        // Keep the heading readable instead of squeezing it between the badge and three controls.
        row.SizeChanged += (_, args) => {
            if (!args.WidthChanged) return;
            bool stacked = args.NewSize.Width < actions.DesiredSize.Width + 156;
            if (stacked == (Grid.GetRow(actions) == 1)) return;
            Grid.SetColumnSpan(_title, stacked ? 2 : 1);
            Grid.SetColumn(actions, stacked ? 0 : 2);
            Grid.SetColumnSpan(actions, stacked ? 3 : 1);
            Grid.SetRow(actions, stacked ? 1 : 0);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            actions.Margin = new Thickness(8, stacked ? 6 : 0, 0, 0);
        };

        // The accent may change while this page stays loaded. Only the opacity ramp is fixed.
        var mask = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        mask.GradientStops.Add(new GradientStop(Color.FromArgb(46, 0, 0, 0), 0));
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, .75));
        mask.Freeze();
        var radius = (CornerRadius)GlassPageResources.GetSharedResources()["GlassPresentationCardRadius"];
        var wash = new Border { IsHitTestVisible = false, CornerRadius = radius, OpacityMask = mask };
        wash.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
        var surface = new GlassSurface { CornerRadius = radius, BorderThickness = new Thickness(.7), BlurRadius = 24, TintOpacity = 1, HighlightOpacity = 0,
            Child = new Grid { Children = { wash, new Border { Padding = new Thickness(12, 4, 8, 4), Child = row } } } };
        surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        surface.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationSelected");
        Content = surface;
        AutomationProperties.SetName(this, LauncherText.Get("可用更新"));
    }

    internal void Show(int count, string subject)
    {
        Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count <= 0) return;
        _title.Text = count == 1
            ? LauncherText.Format("1 个{0}有可用更新", subject)
            : LauncherText.Format("{0} 个{1}有可用更新", count, subject);
        _title.ToolTip = _title.Text;
    }
}
