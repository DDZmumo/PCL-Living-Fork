// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using EdgePath = System.Windows.Shapes.Path;

namespace PCLCS;

/// <summary>One bounded, zoomable view of the selected component. Layout only runs on navigation.</summary>
public sealed class ModStarMap : Grid {
    private const double NodeWidth = 132, NodeHeight = 36;
    private readonly bool modern;
    private readonly Canvas scene = new();
    private readonly Grid viewport = new() { ClipToBounds = true, Background = Brushes.Transparent, Focusable = true };
    private readonly TextBlock summary, hint;
    private readonly MatrixTransform camera = new();
    private readonly ComboBox limit;
    private readonly Func<ResourceProjectModelData, Task<ImageSource?>>? thumbnail;
    private readonly Dictionary<string, Task<ImageSource?>> images = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim IconSlots = new(3);
    private ModStarNetwork network;
    private string focus;
    private Point? drag;
    private double extentX, extentY;
    private static readonly Brush Required = Frozen(229, 112, 85), Dependent = Frozen(54, 153, 217),
        Related = Frozen(114, 153, 155), Current = Frozen(120, 102, 207);
    private static Brush Frozen(byte r, byte g, byte b) {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public ModStarMap(ModStarNetwork data, bool modern, Func<ComboBox> makePicker,
        Func<string, Action, FrameworkElement> makeButton, Func<ResourceProjectModelData, Task<ImageSource?>>? thumbnail = null) {
        this.thumbnail = thumbnail;
        this.modern = modern;
        network = data;
        focus = data.Origin;
        AutomationProperties.SetAutomationId(this, "ModStars.View");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var home = makeButton(LauncherText.Get("回到当前模组"), () => Center(network.Origin));
        AutomationProperties.SetAutomationId(home, "ModStars.Reset");
        tools.Children.Add(home);
        limit = makePicker();
        limit.Width = 80;
        limit.Margin = new Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(limit, LauncherText.Get("节点上限"));
        AutomationProperties.SetAutomationId(limit, "ModStars.Limit");
        foreach (int n in new[] { 15, 30, 50, 100 }) limit.Items.Add(n);
        limit.SelectedItem = 15;
        limit.SelectionChanged += (_, _) => Center(focus);
        var cap = Label(LauncherText.Get("节点上限"));
        cap.Margin = new Thickness(14, 0, 0, 0);
        tools.Children.Add(cap);
        tools.Children.Add(limit);
        summary = Label("");
        summary.Margin = new Thickness(14, 0, 10, 0);
        tools.Children.Add(summary);
        Children.Add(tools);
        var surface = new Border { CornerRadius = new CornerRadius(12), Child = viewport, Padding = new Thickness(4),
            Margin = new Thickness(0, 6, 0, 6) };
        surface.SetResourceReference(Border.BackgroundProperty, modern ? "GlassPresentationField" : "ColorBrush8");
        SetRow(surface, 1);
        Children.Add(surface);
        viewport.Children.Add(scene);
        scene.RenderTransform = camera;
        viewport.SizeChanged += (_, _) => Fit();
        viewport.PreviewMouseWheel += (_, e) => {
            Zoom(e.GetPosition(viewport), e.Delta > 0 ? 1.18 : 1 / 1.18);
            e.Handled = true;
        };
        viewport.MouseLeftButtonDown += (_, e) => {
            if (e.Handled) return;
            viewport.Focus();
            if (viewport.CaptureMouse()) drag = e.GetPosition(viewport);
            e.Handled = true;
        };
        viewport.MouseMove += (_, e) => {
            if (drag is not Point last || !viewport.IsMouseCaptured) return;
            Point now = e.GetPosition(viewport);
            var transform = camera.Matrix;
            transform.Translate(now.X - last.X, now.Y - last.Y);
            camera.Matrix = transform;
            drag = now;
        };
        viewport.MouseLeftButtonUp += (_, _) => { if (viewport.IsMouseCaptured) viewport.ReleaseMouseCapture(); };
        viewport.LostMouseCapture += (_, _) => drag = null;
        viewport.KeyDown += (_, e) => {
            if (e.Key == Key.Home) Center(network.Origin);
            else if (e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus)
                Zoom(new Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2), e.Key is Key.Add or Key.OemPlus ? 1.18 : 1 / 1.18);
            else return;
            e.Handled = true;
        };

        var foot = new WrapPanel();
        void Legend(string text, Brush brush) {
            foot.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
            var label = Label(LauncherText.Get(text));
            label.Margin = new Thickness(5, 0, 14, 0);
            foot.Children.Add(label);
        }
        Legend("前置模组", Required);
        Legend("依赖它的模组", Dependent);
        Legend("间接关联", Related);
        hint = Label("");
        hint.TextWrapping = TextWrapping.Wrap;
        foot.Children.Add(hint);
        SetRow(foot, 2);
        Children.Add(foot);
        Center(focus);
    }

    private TextBlock Label(string text) {
        var label = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, modern ? "GlassPresentationText" : "ColorBrushTextSecondary");
        return label;
    }

    public void SetNetwork(ModStarNetwork data) {
        network = data;
        Center(data.Origin);
    }

    private void Fit() {
        if (viewport.ActualWidth < 1 || viewport.ActualHeight < 1) return;
        double scale = Math.Clamp(Math.Min(viewport.ActualWidth / (2 * extentX), viewport.ActualHeight / (2 * extentY)), .32, 1.15);
        camera.Matrix = new Matrix(scale, 0, 0, scale, viewport.ActualWidth / 2, viewport.ActualHeight / 2);
    }

    private void Zoom(Point at, double factor) {
        var matrix = camera.Matrix;
        double next = Math.Clamp(matrix.M11 * factor, .24, 3);
        matrix.ScaleAt(next / matrix.M11, next / matrix.M11, at.X, at.Y);
        camera.Matrix = matrix;
    }

    private async Task<ImageSource?> ReadIcon(ModStarNetwork.Node node) {
        try {
            if (node.Project != null && thumbnail != null) return await thumbnail(node.Project);
            if (string.IsNullOrWhiteSpace(node.Archive) || string.IsNullOrWhiteSpace(node.Entry)) return null;
            await IconSlots.WaitAsync();
            try { return await Task.Run(() => ModDependencyIconFiles.Read(node.Archive, node.Entry)); }
            finally { IconSlots.Release(); }
        } catch (Exception) { return null; } // Optional artwork never blocks graph navigation.
    }

    private Border Icon(ModStarNetwork.Node node, Brush color) {
        string name = node.Name.Trim();
        var letter = Label(name.Length == 0 ? "?" : StringInfo.GetNextTextElement(name).ToUpperInvariant());
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        letter.FontWeight = FontWeights.Bold;
        var tile = new Border { Width = 23, Height = 23, CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 6, 0), Child = letter };
        var tint = color.Clone();
        tint.Opacity = .22;
        tile.Background = tint;
        if (node.Project is not null || !string.IsNullOrWhiteSpace(node.Entry)) {
            tile.Loaded += async (sender, args) => {
                if (!images.TryGetValue(node.Key, out var load)) images[node.Key] = load = ReadIcon(node);
                var image = await load.ConfigureAwait(false);
                if (image == null || tile.Dispatcher.HasShutdownStarted) return;
                _ = tile.Dispatcher.InvokeAsync(() => {
                    if (!scene.IsAncestorOf(tile)) return;
                    tile.Child = null;
                    tile.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                });
            };
        }
        return tile;
    }

    private void Center(string key) {
        var selection = network.Select(key, (int)limit.SelectedItem);
        focus = selection.Nodes[0].Key;
        scene.Children.Clear();
        summary.Text = LauncherText.Format("显示 {0} / {1} 个模组", selection.Nodes.Count, selection.Total);
        hint.Text = LauncherText.Get(selection.Total == 1 ? "没有可展示的依赖关系" : "箭头指向前置 · 点击换中心 · 拖动平移 · 滚轮缩放");
        if (selection.Links.Any(link => link.Uncertain)) hint.Text += " · " + LauncherText.Get("虚线待核实");
        var incoming = selection.Links.Where(e => e.Provider == focus).Select(e => e.Owner).ToHashSet();
        var outgoing = selection.Links.Where(e => e.Owner == focus).Select(e => e.Provider).ToHashSet();
        Brush ColorOf(string id) => id == focus ? Current : outgoing.Contains(id) ? Required : incoming.Contains(id) ? Dependent : Related;

        // Each ring allocates eight more slots. The elliptical spacing keeps names apart at every zoom level.
        var points = new Dictionary<string, Point>(StringComparer.Ordinal) { [focus] = new Point() };
        extentX = NodeWidth / 2 + 10;
        extentY = NodeHeight / 2 + 10;
        for (int start = 1, ring = 1; start < selection.Nodes.Count; ring++) {
            int count = Math.Min(8 * ring, selection.Nodes.Count - start);
            for (int i = 0; i < count; i++) {
                double angle = 2 * Math.PI * i / count + (count > 3 && ring % 2 == 1 ? Math.PI / count : 0);
                var p = new Point(215 * ring * Math.Cos(angle), 108 * ring * Math.Sin(angle));
                points.Add(selection.Nodes[start + i].Key, p);
                extentX = Math.Max(extentX, Math.Abs(p.X) + NodeWidth / 2 + 8);
                extentY = Math.Max(extentY, Math.Abs(p.Y) + NodeHeight / 2 + 8);
            }
            start += count;
        }

        // Group paths by appearance so dense networks don't allocate a WPF control per edge.
        foreach (var group in selection.Links.GroupBy(e => (Color: e.Owner == focus ? Required : e.Provider == focus ? Dependent : Related, e.Uncertain))) {
            var strokes = new StreamGeometry();
            var heads = new StreamGeometry();
            using (var line = strokes.Open())
            using (var head = heads.Open()) {
                foreach (var edge in group) {
                    Point a = points[edge.Owner], b = points[edge.Provider];
                    Vector direction = b - a;
                    direction.Normalize();
                    double radius = Math.Min(NodeWidth / 2 / Math.Abs(direction.X), NodeHeight / 2 / Math.Abs(direction.Y));
                    a += direction * radius;
                    b -= direction * radius;
                    Vector wing = new(-direction.Y * 4, direction.X * 4);
                    line.BeginFigure(a, false, false);
                    line.LineTo(b - direction * 6, true, false);
                    head.BeginFigure(b, true, true);
                    head.LineTo(b - direction * 9 + wing, true, false);
                    head.LineTo(b - direction * 9 - wing, true, false);
                }
            }
            strokes.Freeze(); heads.Freeze();
            var path = new EdgePath { Data = strokes, Stroke = group.Key.Color, StrokeThickness = 1.6,
                Opacity = group.Key.Color == Related ? .56 : .9, IsHitTestVisible = false };
            if (group.Key.Uncertain) path.StrokeDashArray = new DoubleCollection { 4, 3 };
            scene.Children.Add(path);
            scene.Children.Add(new EdgePath { Data = heads, Fill = group.Key.Color, IsHitTestVisible = false });
        }

        foreach (var node in selection.Nodes) {
            var point = points[node.Key];
            var color = ColorOf(node.Key);
            var label = Label(node.Name);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.FontWeight = node.Key == focus ? FontWeights.Bold : FontWeights.Medium;
            var icon = Icon(node, color);
            var box = new Border { Width = NodeWidth, Height = NodeHeight, Padding = new Thickness(9, 0, 7, 0),
                Tag = node, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(node.Key == focus ? 2 : 1),
                BorderBrush = color, Cursor = Cursors.Hand, Focusable = true, ToolTip = (node.Name + "\n" + node.Detail).Trim(),
                Child = new DockPanel { Children = { icon, label } } };
            box.SetResourceReference(Border.BackgroundProperty, modern ? "GlassPresentationPopup" : "ColorBrushWhite");
            AutomationProperties.SetName(box, node.Name);
            box.MouseLeftButtonDown += (_, e) => { e.Handled = true; box.Focus(); };
            box.MouseLeftButtonUp += (_, e) => { e.Handled = true; Center(node.Key); };
            box.KeyDown += (_, e) => {
                if (e.Key is not (Key.Enter or Key.Space)) return;
                e.Handled = true;
                Center(node.Key);
                viewport.Focus();
            };
            Canvas.SetLeft(box, point.X - NodeWidth / 2);
            Canvas.SetTop(box, point.Y - NodeHeight / 2);
            scene.Children.Add(box);
        }
        Fit();
    }
}
