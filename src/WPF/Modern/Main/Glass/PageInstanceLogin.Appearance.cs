// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using PCLCS;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using Path = System.Windows.Shapes.Path;
using Provider = PCL.ModLaunch.McLoginType;

namespace PCL;

public sealed partial class PageInstanceLogin
{
    private readonly TextBlock _previewTitle = new(), _scope = new();
    private readonly TextBlock _profile = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly GlassAccountBadge _account = new(compact: true);
    private readonly Button _switchAccount = new() { Style = GlassControls.ChoiceTile, MaxWidth = 235, HorizontalAlignment = HorizontalAlignment.Left };

    private UniformGrid BuildChoiceGrid(StackPanel sections, string heading)
    {
        _profile.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        AutomationProperties.SetLiveSetting(_profile, AutomationLiveSetting.Polite);
        var arrow = new Path { Data = Geometry.Parse("M1,1 L6,6 1,11"), Width = 7, Height = 12, Stretch = Stretch.Uniform,
            StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Margin = new Thickness(14, 0, 0, 0) };
        arrow.SetResourceReference(Shape.StrokeProperty, "GlassPresentationSecondary");
        DockPanel.SetDock(arrow, Dock.Right);
        var tile = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 7, 12, 7),
            Child = new DockPanel { Children = { arrow, _account } }, BorderThickness = new Thickness(1) };
        tile.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        void PaintTile() => tile.SetResourceReference(Border.BorderBrushProperty, _switchAccount.IsMouseOver ||
            _switchAccount.IsKeyboardFocused ? "GlassPresentationAccent" : "GlassPresentationEdge");
        PaintTile();
        _switchAccount.Content = tile;
        _switchAccount.MouseEnter += (_, _) => PaintTile();
        _switchAccount.MouseLeave += (_, _) => PaintTile();
        _switchAccount.IsKeyboardFocusedChanged += (_, _) => PaintTile();
        _switchAccount.Click += (_, _) => ApplyChoice(shortcut: true);
        AutomationProperties.SetAutomationId(_switchAccount, "Instance.Login.Account");
        var hero = new GlassHeroCard {
            Icon = Icon, TitleContent = _previewTitle, Status = _profile, InlineAction = _switchAccount,
            Actions = GlassHeroCard.Chip(_scope, accent: true), Margin = new Thickness(0, 0, 0, 18)
        }.Built();
        AutomationProperties.SetAutomationId(hero, "Instance.Login.Preview");
        sections.Children.Add(hero);
        var label = GlassSettingRows.Heading(heading);
        label.Margin = GlassSettingRows.HeadingMargin;
        sections.Children.Add(GlassSettingRows.HeadingPlate(label));
        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-5, -5, -5, 9) };
        tiles.SizeChanged += (_, _) => tiles.Columns = tiles.ActualWidth < 530 ? 1 : 2;
        tiles.Loaded += (_, _) => StaggeredEntrance.Play(tiles.Children.Cast<UIElement>());
        sections.Children.Add(tiles);
        return tiles;
    }

    private RadioButton ChoiceTile(string group, string title, string detail, Provider? method)
    {
        // Distinct line icons stay legible on both monochrome and custom accent palettes.
        var glyph = new Path {
            Width = 21, Height = 21, Stretch = Stretch.Uniform, StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Data = Geometry.Parse(method switch {
                Provider.Ms => "M12,2 L21,5 V11 Q21,18 12,22 Q3,18 3,11 V5 Z M8,11 L11,14 16,9",
                Provider.Legacy => "M17,7 A5,5 0 1 1 7,7 A5,5 0 1 1 17,7 Z M3,22 V20 C3,13 21,13 21,20 V22",
                Provider.Auth => "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 Z M2,12 H22 M12,2 C6,8 6,16 12,22 C18,16 18,8 12,2",
                _ => "M3,7 H21 L16,2 M21,17 H3 L8,22"
            })
        };
        var icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Child = glyph,
            Margin = new Thickness(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center };
        var caption = Theme.Text(title);
        caption.FontSize = 15;
        caption.FontWeight = FontWeights.SemiBold;
        var help = Theme.Note(detail, 12);
        help.TextWrapping = TextWrapping.Wrap;
        help.Margin = new Thickness(0, 4, 0, 0);
        var words = new StackPanel { Children = { caption, help }, VerticalAlignment = VerticalAlignment.Center };
        var mark = new Path { Data = Geometry.Parse("M1,6 L5,10 13,2"), Width = 12, Height = 10,
            StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.Uniform };
        mark.SetResourceReference(Shape.StrokeProperty, "GlassPresentationOnAccent");
        var tick = new Border { Child = mark, Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 0, 0, 0) };
        tick.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
        var content = new DockPanel { Margin = new Thickness(17, 15, 15, 15), MinHeight = 54 };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(tick, Dock.Right);
        content.Children.Add(icon);
        content.Children.Add(tick);
        content.Children.Add(words);
        var wash = new Border { CornerRadius = new CornerRadius(13), IsHitTestVisible = false };
        var surface = new GlassSurface {
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.4),
            BlurRadius = 22, TintOpacity = 1, HighlightOpacity = 0,
            Child = new Grid { Children = { wash, content } }
        };
        surface.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        var radio = new RadioButton {
            GroupName = group, Content = surface, Style = GlassControls.ChoiceTile,
            Margin = new Thickness(5), HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetHelpText(radio, detail);
        void Update()
        {
            bool selected = radio.IsChecked == true;
            tick.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
            surface.SetResourceReference(Border.BorderBrushProperty, selected ? "GlassPresentationAccent" : "GlassPresentationEdge");
            icon.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationAccent" : "GlassPresentationSelected");
            glyph.SetResourceReference(Shape.StrokeProperty, selected ? "GlassPresentationOnAccent" : "GlassPresentationText");
            wash.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationAccent" : "GlassPresentationHoverBand");
            wash.Opacity = selected ? .075 : radio.IsMouseOver || radio.IsKeyboardFocused ? 1 : 0;
        }
        radio.Checked += (_, _) => Update();
        radio.Unchecked += (_, _) => Update();
        radio.MouseEnter += (_, _) => Update();
        radio.MouseLeave += (_, _) => Update();
        radio.IsKeyboardFocusedChanged += (_, _) => Update();
        Update();
        return radio;
    }
}
