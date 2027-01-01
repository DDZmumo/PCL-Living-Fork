// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using Role = PCLLF.Desktop.Backend.ModRelationsLayout.Role;
using static PCLLF.Desktop.Backend.ModRelationsLayout;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private static readonly IReadOnlyDictionary<Role, IBrush> ModStarColors = new Dictionary<Role, IBrush>
    {
        [Role.Current] = Brush.Parse("#7866CF"), [Role.Required] = Brush.Parse("#E57055"),
        [Role.Dependent] = Brush.Parse("#3699D9"), [Role.Shared] = Brush.Parse("#36A692"),
        [Role.Related] = Brush.Parse("#878F9A")
    };

    // One batched drawing per stroke style. Panning and zooming change only the parent transform.
    private sealed class StarEdges : Control
    {
        private readonly List<(StreamGeometry Lines, StreamGeometry Heads, Pen Stroke, IBrush Color)> batches = [];
        internal StarEdges(ModStarNetwork.Selection selection, ModRelationsLayout layout)
        {
            Width = 2 * layout.ExtentX;
            Height = 2 * layout.ExtentY;
            IsHitTestVisible = false;
            var focus = selection.Nodes[0].Key;
            Role Tone(ModStarNetwork.Link edge) => edge.Related ? Role.Related :
                layout.Tiles[edge.Owner].Color == Role.Shared ? Role.Shared :
                edge.Provider == focus || layout.Tiles[edge.Owner].Color == Role.Dependent ? Role.Dependent : Role.Required;
            Point Center(string key)
            {
                var tile = layout.Tiles[key];
                return new(tile.X + layout.ExtentX, tile.Y + layout.ExtentY);
            }
            foreach (var group in selection.Links.GroupBy(e =>
                (Color: Tone(e), e.Uncertain, Direct: e.Owner == focus || e.Provider == focus)).OrderBy(g => g.Key.Direct))
            {
                var lines = new StreamGeometry();
                var heads = new StreamGeometry();
                var color = ModStarColors[group.Key.Color];
                var stroke = new Pen(color, group.Key.Direct ? 2.2 : 1.4,
                    group.Key.Uncertain ? new DashStyle(new double[] { 4, 3 }, 0) : null);
                batches.Add((lines, heads, stroke, color));
                using var line = lines.Open();
                using var head = heads.Open();
                foreach (var edge in group)
                {
                    Point start = Center(edge.Owner), end = Center(edge.Provider);
                    Vector delta = new(end.X - start.X, end.Y - start.Y);
                    if (delta.Length == 0) continue;
                    var unit = delta / delta.Length;
                    double radius = Math.Min(NodeWidth / 2 / Math.Abs(unit.X), NodeHeight / 2 / Math.Abs(unit.Y));
                    start += unit * radius;
                    end -= unit * radius;
                    line.BeginFigure(start, false);
                    line.LineTo(edge.Related ? end : end - unit * 6);
                    line.EndFigure(false);
                    if (edge.Related) continue;
                    Vector wing = new(-unit.Y * 4, unit.X * 4);
                    head.BeginFigure(end, true);
                    head.LineTo(end - unit * 9 + wing);
                    head.LineTo(end - unit * 9 - wing);
                    head.EndFigure(true);
                }
            }
        }

        public override void Render(DrawingContext context)
        {
            foreach (var (lines, heads, stroke, color) in batches)
            {
                context.DrawGeometry(null, stroke, lines);
                context.DrawGeometry(color, null, heads);
            }
        }
    }

    private Control ModStarMap(ModRelations data, CancellationToken token)
    {
        var network = data.Stars;
        var focus = network.Origin;
        var camera = new MatrixTransform();
        var scene = new Canvas { RenderTransform = camera, RenderTransformOrigin = RelativePoint.TopLeft };
        var viewport = new Canvas { Background = Brushes.Transparent, Focusable = true, ClipToBounds = true,
            Children = { scene } };
        AutomationProperties.SetAutomationId(viewport, "ModStars.View");
        var limit = new ComboBox { ItemsSource = new[] { 15, 30, 50, 100 }, SelectedIndex = 2, MinWidth = 72 };
        AutomationProperties.SetName(limit, LauncherText.Get("节点上限"));
        AutomationProperties.SetAutomationId(limit, "ModStars.Limit");
        var summary = Hint("");
        AutomationProperties.SetAutomationId(summary, "ModStars.Count");
        var caption = SingleLine("", 13, true);
        var hint = Hint("");
        var find = Edit("名称或 ID");
        find.Width = 125;
        find.MaxLength = 120;
        var detail = Hint("");
        double width = 0, height = 0, zoom = 1, left = 0, top = 0;
        Point? last = null;
        var revision = 0;
        // Only the camera moves. Retarget a wheel burst from the currently displayed matrix,
        // keeping the cursor over the same point without relaying out any graph nodes.
        double startZoom = 1, startLeft = 0, startTop = 0;
        var travel = new Motion(viewport, 1, .24, 1, value =>
        {
            double scale = startZoom + value * (zoom - startZoom);
            camera.Matrix = new Matrix(scale, 0, 0, scale,
                startLeft + value * (left - startLeft), startTop + value * (top - startTop));
        });
        void Apply(bool animate = false)
        {
            if (!animate || !ResourceMotion || last.HasValue)
            {
                travel.To(1, true);
                return;
            }
            var current = camera.Matrix;
            startZoom = current.M11;
            startLeft = current.M31;
            startTop = current.M32;
            travel.To(0, true);
            travel.To(1);
        }
        void Fit(bool animate = false)
        {
            if (width <= 0 || height <= 0 || viewport.Bounds.Width < 1 || viewport.Bounds.Height < 1) return;
            zoom = Math.Clamp(Math.Min(viewport.Bounds.Width / width, viewport.Bounds.Height / height), .08, 1.15);
            left = (viewport.Bounds.Width - width * zoom) / 2;
            top = (viewport.Bounds.Height - height * zoom) / 2;
            Apply(animate);
        }
        void Zoom(double factor, Point? at = null)
        {
            Point anchor = at ?? new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2);
            double next = Math.Clamp(zoom * factor, .08, 3);
            left = anchor.X + (left - anchor.X) * (next / zoom);
            top = anchor.Y + (top - anchor.Y) * (next / zoom);
            zoom = next;
            Apply(true);
        }
        void Center(string key, string? search = null)
        {
            if (token.IsCancellationRequested || limit.SelectedItem is not int cap) return;
            int request = ++revision;
            _ = Update();
            async Task Update()
            {
                try
                {
                    var selection = await Task.Run(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(search))
                        {
                            var nodes = network.Select(network.Origin, int.MaxValue).Nodes;
                            var match = nodes.FirstOrDefault(n => n.Name.Equals(search, StringComparison.OrdinalIgnoreCase)) ??
                                nodes.FirstOrDefault(n => n.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                    n.Detail.Contains(search, StringComparison.OrdinalIgnoreCase));
                            if (match == null) return null;
                            key = match.Key;
                        }
                        token.ThrowIfCancellationRequested();
                        return network.Select(key, cap);
                    }, token);
                    if (token.IsCancellationRequested || request != revision) return;
                    if (selection == null) { hint.Text = LauncherText.Get("未找到匹配的模组。"); return; }
                    var active = selection.Nodes[0];
                    bool changed = active.Key != focus;
                    focus = active.Key;
                    var layout = ModRelationsLayout.Create(selection, network.Origin, !data.Local);
                    width = scene.Width = layout.ExtentX * 2;
                    height = scene.Height = layout.ExtentY * 2;
                    scene.Children.Clear();
                    scene.Children.Add(new StarEdges(selection, layout));
                    foreach (var node in selection.Nodes)
                    {
                        var tile = layout.Tiles[node.Key];
                        var box = ModStarTile(data, node, tile.Color, () => { Center(node.Key); viewport.Focus(); }, token);
                        Canvas.SetLeft(box, layout.ExtentX + tile.X - NodeWidth / 2);
                        Canvas.SetTop(box, layout.ExtentY + tile.Y - NodeHeight / 2);
                        scene.Children.Add(box);
                    }
                    caption.Text = active.Name;
                    detail.Text = active.Detail.Replace('\n', ' ');
                    detail.MaxLines = 2;
                    ToolTip.SetTip(detail, active.Detail);
                    summary.Text = LauncherText.Format("显示 {0} / {1} 个模组", selection.Nodes.Count, selection.Total);
                    hint.Text = LauncherText.Get(selection.Total == 1 ? "没有可展示的依赖关系" :
                        "箭头指向前置 · 点击换中心 · 拖动平移 · 滚轮缩放");
                    if (selection.Links.Any(e => e.Uncertain)) hint.Text += " · " + LauncherText.Get("虚线待核实");
                    Fit();
                    if (changed && ResourceMotion && last == null)
                    {
                        // Center changes replace the canvas contents. Ease out from a small,
                        // centered scale without interpolating one graph's coordinates into another.
                        double start = zoom * .9;
                        camera.Matrix = new Matrix(start, 0, 0, start,
                            (viewport.Bounds.Width - width * start) / 2, (viewport.Bounds.Height - height * start) / 2);
                        Apply(true);
                    }
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested && request == revision) hint.Text = ex.GetBaseException().Message;
                }
            }
        }
        viewport.DetachedFromVisualTree += (_, _) => { last = null; Apply(); };
        viewport.SizeChanged += (_, _) => Fit();
        viewport.PointerWheelChanged += (_, e) =>
        {
            if (e.Delta.Y == 0) return;
            Zoom(Math.Pow(1.18, Math.Clamp(e.Delta.Y, -3, 3)), e.GetPosition(viewport));
            e.Handled = true;
        };
        viewport.PointerPressed += (_, e) =>
        {
            if (e.Handled || !e.GetCurrentPoint(viewport).Properties.IsLeftButtonPressed) return;
            viewport.Focus();
            zoom = camera.Matrix.M11;
            left = camera.Matrix.M31;
            top = camera.Matrix.M32;
            Apply();
            last = e.GetPosition(viewport);
            e.Pointer.Capture(viewport);
            e.Handled = true;
        };
        viewport.PointerMoved += (_, e) =>
        {
            if (last is not { } old || e.Pointer.Captured != viewport) return;
            Point current = e.GetPosition(viewport);
            left += current.X - old.X;
            top += current.Y - old.Y;
            last = current;
            Apply();
        };
        viewport.PointerReleased += (_, e) =>
        {
            if (e.Pointer.Captured == viewport) e.Pointer.Capture(null);
        };
        viewport.PointerCaptureLost += (_, _) => last = null;
        viewport.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Home) Center(network.Origin);
            else if (e.Key is Key.Add or Key.OemPlus) Zoom(1.18);
            else if (e.Key is Key.Subtract or Key.OemMinus) Zoom(1 / 1.18);
            else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
            {
                left += e.Key == Key.Left ? 42 : e.Key == Key.Right ? -42 : 0;
                top += e.Key == Key.Up ? 42 : e.Key == Key.Down ? -42 : 0;
                Apply(true);
            }
            else if (e.Key is Key.D0 or Key.NumPad0) Fit(true);
            else return;
            e.Handled = true;
        };
        limit.SelectionChanged += (_, _) => Center(focus);
        void Search() => Center(focus, find.Text?.Trim());
        Enter(find, () => { Search(); return Task.CompletedTask; });
        var home = Btn("回到当前模组", () => Center(network.Origin));
        AutomationProperties.SetAutomationId(home, "ModStars.Reset");
        var tools = new WrapPanel();
        var zoomOut = Symbol(Filled(WorkbenchIcons.DisableIcon), "缩小", () => Zoom(1 / 1.18));
        var zoomIn = Symbol("M4,12H20 M12,4V20", "放大", () => Zoom(1.18));
        zoomIn.Width = zoomIn.Height = zoomOut.Width = zoomOut.Height = 32;
        var fit = Btn("适应窗口", () => Fit(true));
        ToolTip.SetTip(fit, "按 0 适应窗口，方向键平移，+ / − 缩放，Home 回到当前模组。");
        foreach (Control item in new Control[] { home, Hint("节点上限"), limit, summary, zoomOut,
            zoomIn, fit, find, Btn("定位", Search) })
        {
            item.Margin = new Thickness(0, 0, 6, 4);
            tools.Children.Add(item);
        }
        var surface = Surface(viewport, "Field", 12);
        surface.Padding = new Thickness(4);
        var legend = new WrapPanel();
        void Legend(Role role, string label)
        {
            legend.Children.Add(new Border { Width = 9, Height = 9, Background = ModStarColors[role],
                CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            var name = Hint(label);
            name.Margin = new Thickness(0, 0, 13, 0);
            legend.Children.Add(name);
        }
        Legend(Role.Current, "当前模组");
        Legend(Role.Required, "前置模组");
        Legend(Role.Dependent, "扩展 / 依赖方");
        if (!data.Local) Legend(Role.Shared, "共用前置");
        Legend(Role.Related, "关联模组");
        legend.Children.Add(hint);
        var info = Stack(caption, detail, legend);
        info.Spacing = 3;
        Grid.SetRow(surface, 1);
        Grid.SetRow(info, 2);
        Center(focus);
        return new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 7, Children = { tools, surface, info } };
    }

    private Button ModStarTile(ModRelations data, ModStarNetwork.Node node, Role role, Action center, CancellationToken token)
    {
        var label = Text(node.Name, 12, role == Role.Current);
        label.MaxLines = 2;
        label.LineHeight = 14;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var box = Btn(node.Name, center);
        box.Width = NodeWidth;
        box.Height = NodeHeight;
        box.Padding = new Thickness(6, 0);
        box.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        box.BorderThickness = new Thickness(role == Role.Current ? 2 : 1);
        box.BorderBrush = ModStarColors[role];
        box.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Sheet"));
        Control icon = new Border { Background = ModStarColors[role], Width = 10, Height = 10, CornerRadius = new CornerRadius(5) };
        AutomationProperties.SetName(box, node.Name);
        ToolTip.SetTip(box, new TextBlock { Text = node.Name + "\n" + node.Detail, MaxWidth = 380, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(node.Entry) && node.Archive != null)
        {
            var image = new Image { Width = 22, Height = 22, Source = Asset("NoIcon"), Stretch = Stretch.Uniform };
            icon = image;
            ViewportImage.Load(image, token, async ct =>
            {
                await iconSlots.WaitAsync(ct);
                try
                {
                    return await Task.Run(() =>
                    {
                        var bytes = data.Icon(node, ct);
                        ct.ThrowIfCancellationRequested();
                        return bytes == null ? null : DecodeThumbnail(bytes);
                    }, ct);
                }
                finally { iconSlots.Release(); }
            });
        }
        box.Content = Leading(icon, label, 6);
        return box;
    }
}
