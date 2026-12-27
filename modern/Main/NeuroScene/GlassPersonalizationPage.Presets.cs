// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCLCS;
using ShapePath = System.Windows.Shapes.Path;

namespace PCL;

internal sealed partial class GlassPersonalizationPage
{
    internal FrameworkElement? GuidePresetChoices { get; private set; }

    private void BuildNeuroPresets(Panel group, Func<GlassWallpaperStatus> readWallpaper, Action clearWallpaper)
    {
        const string key = Settings.NeuroPresetKey;
        const string customHint = "使用此预设替换当前自定义壁纸，原文件会保留。";
        var choices = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 10) };
        GuidePresetChoices = choices;
        AutomationProperties.SetAutomationId(choices, "Neuro.Preset.Choices");
        group.Children.Add(choices);
        _keys.Add(key);

        var composition = Tile(0, "你的构成", "Neuro.Preset.Composition", "composition.jpg", NeuroSceneOptions.Package);
        var machine = Tile(1, "Machine Love", "Neuro.Preset.MachineLove", "machine-love.jpg", NeuroSceneOptions.MachinePackage);
        _readers.Add(() => {
            bool hasComposition = NeuroSceneOptions.Exists(NeuroSceneOptions.Package);
            bool hasMachine = NeuroSceneOptions.Exists(NeuroSceneOptions.MachinePackage);
            bool custom = readWallpaper().CanClear;
            int selected = hasMachine && (!hasComposition || Settings.Get<int>(key) == 1) ? 1 : 0;
            composition(!custom && hasComposition && selected == 0, hasComposition, custom);
            machine(!custom && hasMachine && selected == 1, hasMachine, custom);
            PackPolicyPanel.ApplySetting(choices, key);
        });

        Action<bool, bool, bool> Tile(int id, string title, string automationId, string asset, string? package)
        {
            string missingHint = $"未找到「{title}」壁纸文件，暂时无法使用此预设。";
            bool left = id == 1;
            var preview = PresetPreview(asset, left);
            var name = _resources.Text(title);
            name.FontWeight = FontWeights.SemiBold;
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var status = _resources.Note("", 11);
            status.TextWrapping = TextWrapping.NoWrap;
            var badge = new Border {
                Child = status, CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 3),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0)
            };
            DockPanel.SetDock(badge, Dock.Right);
            var footer = new DockPanel { Height = 24, Margin = new Thickness(5, 6, 5, 1), Children = { badge, name } };
            var tile = new Button {
                Style = _resources.Style("GlassPresentationRowButton"),
                Content = new StackPanel { Children = { preview, footer } },
                Padding = new Thickness(5), BorderThickness = new Thickness(2),
                Margin = left ? new Thickness(5, 0, 0, 0) : new Thickness(0, 0, 5, 0)
            };
            tile.SetResourceReference(BackgroundProperty, "GlassPresentationField");
            AutomationProperties.SetAutomationId(tile, automationId);
            AutomationProperties.SetName(tile, title);
            ToolTipService.SetShowOnDisabled(tile, true);
            bool current = false;
            void Highlight()
            {
                bool hover = tile.IsMouseOver || tile.IsKeyboardFocused;
                preview.Opacity = current || hover || SystemParameters.HighContrast ? 1 : .84;
                tile.SetResourceReference(BorderBrushProperty, current ? "GlassPresentationAccent" :
                    hover ? "GlassPresentationFocusEdge" : "GlassPresentationEdge");
            }
            tile.MouseEnter += (_, _) => Highlight();
            tile.MouseLeave += (_, _) => Highlight();
            tile.IsKeyboardFocusedChanged += (_, _) => Highlight();
            tile.Click += (_, _) => {
                if (!_active || _syncing || !tile.IsEnabled) return;
                if (!NeuroSceneOptions.Exists(package)) {
                    Refresh();
                    ModMain.Hint(missingHint);
                    return;
                }
                bool custom = readWallpaper().CanClear;
                Write<int>(key, id);
                if (custom && Settings.Get<int>(key) == id) {
                    clearWallpaper();
                    Refresh();
                }
            };
            choices.Children.Add(tile);
            return (selected, available, custom) => {
                tile.IsEnabled = available;
                current = selected;
                Highlight();
                status.Text = !available ? "不可用" : selected ? "使用中" : "";
                badge.Visibility = Visible(status.Text.Length != 0);
                badge.SetResourceReference(Border.BackgroundProperty, selected ? "GlassPresentationAccent" : "GlassPresentationTrack");
                status.SetResourceReference(TextBlock.ForegroundProperty, selected ? "GlassPresentationOnAccent" : "GlassPresentationText");
                string hint = !available ? missingHint : custom ? customHint : left ? "启动卡片在左侧" : "启动卡片在右侧";
                tile.ToolTip = hint;
                AutomationProperties.SetItemStatus(tile, status.Text);
                AutomationProperties.SetHelpText(tile, hint);
            };
        }
    }

    private void BuildNeuroCardSide(Panel wallpaper, Func<GlassWallpaperStatus> readWallpaper)
    {
        const string key = Settings.NeuroCardSideKey;
        const double width = 104;
        var shift = new TranslateTransform();
        var track = GlassControls.SegmentTrack(width, 2, shift, out var grid);
        var row = GlassSettingRows.Row(wallpaper, "启动卡片位置", "仅用于自定义图片或视频。", track);
        var left = Segment(0, "靠左", "Neuro.Card.Left", "M3,3 H8 V11 H3 Z");
        var right = Segment(1, "靠右", "Neuro.Card.Right", "M12,3 H17 V11 H12 Z");
        _keys.Add(key);
        _readers.Add(() => {
            bool custom = readWallpaper().CanClear;
            row.Visibility = Visible(custom);
            if (!custom) return;
            bool onLeft = Settings.Get<int>(key) == 1;
            shift.X = onLeft ? 0 : width;
            Highlight(left, onLeft);
            Highlight(right, !onLeft);
            if (wallpaper.IsEnabled) PackPolicyPanel.ApplySetting(track, key);
        });

        Button Segment(int column, string label, string id, string panel)
        {
            var icon = new ShapePath {
                Data = Geometry.Parse("M2,0 H18 Q20,0 20,2 V12 Q20,14 18,14 H2 Q0,14 0,12 V2 Q0,0 2,0 Z " +
                    "M2,1.4 H18 Q18.6,1.4 18.6,2 V12 Q18.6,12.6 18,12.6 H2 Q1.4,12.6 1.4,12 V2 Q1.4,1.4 2,1.4 Z " + panel),
                Width = 18, Height = 13, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            var content = new StackPanel { Orientation = Orientation.Horizontal,
                Children = { icon, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } } };
            var button = GlassControls.Segment(content, label);
            icon.SetBinding(ShapePath.FillProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = button });
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => {
                if (button.IsEnabled && readWallpaper().CanClear) Write(key, column == 0 ? 1 : 0);
            };
            Grid.SetColumn(button, column);
            grid.Children.Add(button);
            return button;
        }

        static void Highlight(Button button, bool selected)
        {
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.SetResourceReference(Control.ForegroundProperty, selected ? "GlassPresentationText" : "GlassPresentationSecondary");
            AutomationProperties.SetItemStatus(button, selected ? "使用中" : "");
        }
    }

    // Static thumbnails only. Opening settings never starts another scene or decoder.
    private FrameworkElement PresetPreview(string asset, bool left)
    {
        var picture = new Border { Height = 96, CornerRadius = new CornerRadius(6) };
        try {
            using var stream = NeuroSceneOptions.OpenRead(Path.Combine(NeuroSceneOptions.Assets, "Presets", asset));
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 640;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            picture.Background = brush;
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException) {
            picture.SetResourceReference(Border.BackgroundProperty, "GlassPresentationTrack");
            var text = _resources.Note("暂无预览", 12);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            picture.Child = text;
            return picture;
        }

        // A miniature launch card marks the playable side without covering the subject.
        var play = new ShapePath { Data = Geometry.Parse("M0,0 L4,2.5 0,5 Z"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        play.SetResourceReference(ShapePath.FillProperty, "GlassPresentationOnAccent");
        var action = new Border { Child = play, Height = 10, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Bottom };
        action.SetResourceReference(Border.BackgroundProperty, "GlassPresentationAccent");
        var cube = new ShapePath {
            Data = Geometry.Parse("M7,0 L14,3.5 7,7 0,3.5Z M0,4.7 L6.5,8 6.5,15 0,11.7Z M14,4.7 L7.5,8 7.5,15 14,11.7Z"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        cube.SetResourceReference(ShapePath.FillProperty, "GlassPresentationText");
        var header = new ShapePath { Data = Geometry.Parse("M0,0H5V5H0Z M7,1H20V2.5H7Z M7,4H15V5H7Z"),
            Opacity = .65, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        header.SetResourceReference(ShapePath.FillProperty, "GlassPresentationSecondary");
        var card = new Border {
            Width = 41, Height = 74, Margin = new Thickness(8, 0, 8, 0), Padding = new Thickness(5),
            HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
            Child = new Grid { Children = { header, cube, action } }, IsHitTestVisible = false
        };
        card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        picture.Child = card;
        return picture;
    }
}
