// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using PCLLF.WorldPreview.Core;
namespace PCL;

internal partial class GlassWorldExplorerPage
{
    readonly List<Button> modes = [];
    readonly List<Button> rail = [];
    readonly TrackDragSlider slice = new()
    {
        Minimum = -64,
        Maximum = 319,
        Value = 319,
        IsSnapToTickEnabled = true,
        TickFrequency = 1,
        LayoutTransform = new RotateTransform(-90)
    };
    readonly RotateTransform compass = new();
    readonly Rectangle progress = new() { Height = 2, RadiusX = 1, RadiusY = 1, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Rectangle scaleLine = new() { Height = 2, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Center };
    Grid sliceHint = null!;
    Grid statusPlate = null!, cordsPlate = null!, drawer = null!, flightPlate = null!, selectionPlate = null!, levelPlate = null!, hintPlate = null!;
    Button jump = null!, height = null!, surface = null!;
    TextBlock ruler = null!, picked = null!, drawerTitle = null!;
    StackPanel panel = null!;
    ScrollViewer drawerScroll = null!;
    SpringMotion? drawerMotion;
    string? openPanel;
    static readonly (string Name, string Icon)[] Actions = [
        ("群系","M20,3 C19,8 23,20 10,20 C3,20 2,12 7,8 C10,5 17,7 20,3 M3,22 L14,11"),
        ("结构","M3,20 H21 M5,20 V10 L12,4 L19,10 V20 M10,20 V14 H14 V20 M3,11 L12,3 L21,11"),
        ("查找","M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L21,21"),
        ("标记","M12,22 C12,22 4,14 4,9 A8,8 0 1 1 20,9 C20,14 12,22 12,22 M15,9 A3,3 0 1 1 9,9 A3,3 0 1 1 15,9"),
        ("显示","M3,6 H7 M11,6 H21 M3,17 H13 M17,17 H21 M11,6 A2,2 0 1 1 7,6 A2,2 0 1 1 11,6 M17,17 A2,2 0 1 1 13,17 A2,2 0 1 1 17,17"),
        ("前往","M21,3 L4,10 L11,13 L14,20 Z")
    ];
    TextBlock Label(string text, double size = 14)
    {
        var label = theme.Text(text);
        label.FontSize = size;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }
    static void Add(Panel target, FrameworkElement child)
    {
        child.Margin = new Thickness(3, 2, 5, 2);
        child.VerticalAlignment = VerticalAlignment.Center;
        target.Children.Add(child);
    }
    ComboBox Picker(string name, double width, IEnumerable<string> options)
    {
        var control = new ComboBox
        {
            Style = theme.Style("GlassPresentationComboBox"),
            Width = width,
            MaxDropDownHeight = 300,
            ItemsSource = options,
            SelectedIndex = 0,
            ToolTip = name
        };
        AutomationProperties.SetName(control, name);
        return control;
    }
    static Button Command(string label, Action action)
    {
        var button = GlassDialogControls.Button(label);
        button.Click += (_, _) => action();
        return button;
    }
    static GlassSurface Plate(UIElement child, Thickness padding)
    {
        var plate = new GlassSurface
        {
            Child = child,
            CornerRadius = new(14),
            Padding = padding,
            BorderThickness = new(.7),
            BlurRadius = 24,
            TintOpacity = 1,
            HighlightOpacity = 0
        };
        plate.SetResourceReference(Border.BackgroundProperty, "GlassPresentationFill");
        plate.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return plate;
    }
    Button Icon(string glyph, string name, Action click, int size = 34)
    {
        var icon = new Path
        {
            Data = Geometry.Parse(glyph),
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.75,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        icon.SetResourceReference(Shape.StrokeProperty, "GlassPresentationText");
        var button = Chip(name, click);
        button.Width = button.Height = size;
        button.Padding = new(0);
        button.Content = icon;
        button.ToolTip = name;
        return button;
    }
    Button Chip(string name, Action click)
    {
        var button = Command(name, click);
        button.MinWidth = 0; button.MinHeight = 0; button.Height = 31; button.FontSize = 12.5;
        button.Background = Brushes.Transparent;
        button.BorderThickness = new(0); button.Padding = new(9, 0, 9, 0);
        AutomationProperties.SetName(button, name);
        return button;
    }
    Grid Float(UIElement child, HorizontalAlignment h, VerticalAlignment v, Thickness margin, double padding = 3)
    {
        var host = stage.Overlay(child, new Thickness(padding));
        host.HorizontalAlignment = h;
        host.VerticalAlignment = v;
        host.Margin = margin;
        stage.Children.Add(host);
        return host;
    }
    void BuildHud()
    {
        const HorizontalAlignment left = HorizontalAlignment.Left, right = HorizontalAlignment.Right, center = HorizontalAlignment.Center;
        const VerticalAlignment top = VerticalAlignment.Top, bottom = VerticalAlignment.Bottom;
        statusPlate = Float(status, left, top, new(12, 12, 0, 0), 10);
        statusPlate.IsHitTestVisible = false;
        var modeRow = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var mode in Enum.GetValues<WorldCameraMode>())
        {
            string label = mode switch
            {
                WorldCameraMode.Auto => "自动",
                WorldCameraMode.Plan => "2D",
                WorldCameraMode.ThreeD => "3D",
                _ => "自由飞行"
            };
            var button = Chip(label, () => { map?.SelectMode(mode); map?.Focus(); });
            button.ToolTip = mode switch
            {
                WorldCameraMode.Auto => "拉近进入 3D，拉远回到俯视地图",
                WorldCameraMode.Plan => "锁定俯视地图",
                WorldCameraMode.ThreeD => "左键平移 · 右键或 Shift + 左键旋转",
                _ => "左键环绕 · 右键平移 · WASD 移动 · Q/E 升降 · Shift 加速"
            };
            modes.Add(button); modeRow.Children.Add(button);
        }
        Float(modeRow, right, top, new(0, 12, 12, 0));
        var icons = new StackPanel();
        foreach (var action in Actions)
        {
            var item = Icon(action.Icon, action.Name, () => ToggleDrawer(action.Name));
            icons.Children.Add(item);
            rail.Add(item);
        }
        Float(icons, left, VerticalAlignment.Center, new(12, 48, 0, 65));
        surface = Chip("回到地表", () => { if (map != null) slice.Value = map.Limits.Surface; });
        hintPlate = Float(surface, center, top, new(0, 60, 0, 0));
        hintPlate.Visibility = Visibility.Collapsed;
        var column = new Grid { Width = 54 };
        column.RowDefinitions.Add(new() { Height = GridLength.Auto });
        column.RowDefinitions.Add(new());
        column.RowDefinitions.Add(new() { Height = GridLength.Auto });
        column.RowDefinitions.Add(new() { Height = GridLength.Auto });
        height = Chip("Y 64", () => ToggleDrawer("高度"));
        height.ToolTip = "输入准确高度 · PageUp / PageDown 每次调整 10 格";
        height.Padding = new(0);
        column.Children.Add(height);
        slice.Style = theme.Style("GlassPresentationSlider");
        const string sliceHelp = "显示这一层及以下的方块";
        AutomationProperties.SetHelpText(slice, sliceHelp);
        AutomationProperties.SetName(slice, LauncherText.Get("Y 轴切片"));
        slice.ValueChanged += (_, e) =>
        {
            if (changing || map == null) return;
            map.SetSlice((int)e.NewValue);
        };
        SetRow(slice, 1);
        column.Children.Add(slice);
        var surfaceLevel = Chip("地表", () => { if (map != null) slice.Value = map.Limits.Surface; });
        SetRow(surfaceLevel, 2);
        column.Children.Add(surfaceLevel);
        var zero = Chip("Y 0", () => slice.Value = 0);
        SetRow(zero, 3);
        column.Children.Add(zero);
        levelPlate = Float(column, right, VerticalAlignment.Stretch, new(0, 62, 12, 64));
        levelPlate.MaxHeight = 390;

        // The rotated slider's popup can land over its own track. Keep help inside
        // the map, outside the height column, without ever becoming a mouse target.
        sliceHint = Float(Label(sliceHelp, 12), right, VerticalAlignment.Center, new Thickness(), 8);
        sliceHint.IsHitTestVisible = false;
        sliceHint.Visibility = Visibility.Collapsed;
        slice.MouseEnter += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Released || slice.IsMouseCaptureWithin) return;
            sliceHint.Margin = new Thickness(0, 0, levelPlate.Margin.Right + levelPlate.ActualWidth + 10, 0);
            sliceHint.Visibility = Visibility.Visible;
        };
        slice.MouseLeave += (_, _) => sliceHint.Visibility = Visibility.Collapsed;
        slice.PreviewMouseDown += (_, _) => sliceHint.Visibility = Visibility.Collapsed;
        slice.GotMouseCapture += (_, _) => sliceHint.Visibility = Visibility.Collapsed;
        var nav = new StackPanel { Orientation = Orientation.Horizontal };
        var north = Icon("M12,2 L20,21 L12,17 L4,21 Z M12,2 V17", "回到正北（N）", () => map?.North());
        var arrow = (Path)north.Content;
        arrow.RenderTransformOrigin = new(.5, .5); arrow.RenderTransform = compass;
        nav.Children.Add(north);
        nav.Children.Add(Icon("M2,7 H7 L9,4 H15 L17,7 H22 V20 H2 Z M16,13 A4,4 0 1 1 8,13 A4,4 0 1 1 16,13",
            "保存地图截图", Capture));
        nav.Children.Add(Icon("M3,12 H21 M12,3 V21", "放大", () => map?.Zoom(1)));
        nav.Children.Add(Chip("−", () => map?.Zoom(-1)));
        nav.Children.Add(Icon("M20,4 V10 H14 M19.5,10 A7,7 0 1 0 20,15", "重置视图", ResetPosition));
        Float(nav, right, bottom, new(0, 0, 12, 12));
        jump = Chip("进入 3D", () => map?.Focus3D());
        progress.SetResourceReference(Shape.FillProperty, "GlassPresentationAccent");
        progress.VerticalAlignment = VerticalAlignment.Bottom;
        flightPlate = Float(new Grid { Children = { jump, progress } }, left, bottom, new(12, 0, 0, 78));
        ruler = Label("", 11);
        scaleLine.SetResourceReference(Shape.FillProperty, "GlassPresentationText");
        scaleLine.Margin = new(0, 0, 6, 0);
        var line = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(8, 0, 0, 0), Children = { scaleLine, ruler } };
        DockPanel.SetDock(bar, Dock.Right);
        line.Children.Add(bar); line.Children.Add(sourceNote);
        cordsPlate = Float(new StackPanel { Children = { line, probe } }, left, bottom, new(12, 0, 0, 12), 8);
        cordsPlate.IsHitTestVisible = false;
        picked = Label("", 12);
        picked.Margin = new(7, 0, 8, 0); picked.MaxWidth = 180;
        var row = new WrapPanel
        {
            Children ={picked,Chip("聚焦",()=>map?.Focus3D()),Chip("复制 /tp",CopyPosition),
            Chip("收藏标记",()=>ToggleDrawer("收藏")),Icon("M5,5 L19,19 M5,19 L19,5","清除选中位置",()=>map?.SetSelection(null),28)}
        };
        selectionPlate = Float(row, center, bottom, new(70, 0, 82, 78));
        selectionPlate.Visibility = Visibility.Collapsed;
        BuildDrawer();
    }
    void CameraChanged()
    {
        if (map == null || changing) return;
        changing = true;
        var range = map.Limits;
        slice.Minimum = range.Min; slice.Maximum = range.Max;
        slice.Value = Math.Clamp(map.Slice, range.Min, range.Max);
        height.Content = $"Y {slice.Value:0}";
        surface.Content = $"当前 Y={slice.Value:0}  ·  回到地表";
        hintPlate.Visibility = map.Slice == range.Surface ? Visibility.Collapsed : Visibility.Visible;
        compass.Angle = -map.Heading;
        jump.Content = map.StepsTo3D == 0 ? LauncherText.Get("进入 3D") : $"距 3D 还剩 {map.StepsTo3D} 格";
        progress.Width = Math.Max(5, 100 - 7 * map.StepsTo3D);
        for (int i = 0; i < modes.Count; i++)
        {
            var button = modes[i];
            bool active = i == (int)map.Mode;
            if (active) button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationSelected");
            else button.Background = Brushes.Transparent;
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        int blocks = 1;
        while (blocks / map.Scale < 33 && blocks < 4096) blocks *= 2;
        ruler.Text = blocks + " 格";
        scaleLine.Width = Math.Min(86, blocks / map.Scale);
        changing = false;
        FitHud(stage.RenderSize);
    }
    void FitHud(Size size)
    {
        if (drawer == null || size.Width <= 0) return;
        bool compact = size.Height < 430;
        foreach (var button in rail) button.Height = Math.Clamp((size.Height - 122) / rail.Count, 22, 36);
        statusPlate.MaxWidth = Math.Max(90, size.Width - 252);
        cordsPlate.MaxWidth = Math.Max(94, size.Width - 238);
        flightPlate.Visibility = map is { Is3D: false, Selection: null } && openPanel == null ? Visibility.Visible : Visibility.Collapsed;
        statusPlate.Visibility = cordsPlate.Visibility = openPanel == null ? Visibility.Visible : Visibility.Collapsed;
        flightPlate.VerticalAlignment = compact ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        flightPlate.Margin = compact ? new Thickness(Math.Min(162, Math.Max(104, size.Width - 370)), 12, 0, 0) : new Thickness(12, 0, 0, 78);
        if (compact && flightPlate.Visibility == Visibility.Visible)
            statusPlate.MaxWidth = Math.Max(65, flightPlate.Margin.Left - 19);
        drawer.Width = Math.Clamp(size.Width - 148, 170, 308);
        selectionPlate.MaxWidth = Math.Max(160, size.Width - 160);
        levelPlate.Margin = new Thickness(0, 62, 12, 64);
    }
    void ShowSelection()
    {
        if (map?.Selection is { } point)
        {
            picked.Text = $"{point.Name}   {point.X}, {point.Y}, {point.Z}";
            picked.ToolTip = picked.Text;
            selectionPlate.Visibility = Visibility.Visible;
        }
        else selectionPlate.Visibility = Visibility.Collapsed;
        FitHud(stage.RenderSize);
    }
}
