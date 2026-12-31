// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using SchematicKit;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed partial class WorldViewer
    {
        private (int Width, int Height) Resolution(bool voxels)
        {
            double width = Math.Max(1, viewport.Bounds.Width), height = Math.Max(1, viewport.Bounds.Height);
            if (width < 2 || height < 2) return (640, 400);
            double ratio = Math.Min((voxels ? 680 : 960) / width, (voxels ? 440 : 600) / height);
            return (Math.Max(1, (int)Math.Round(width * ratio)), Math.Max(1, (int)Math.Round(height * ratio)));
        }

        private void ResetView()
        {
            var size = Resolution(session!.IsSchematic);
            view = session.Initial(size.Width, size.Height);
            view = view with { Scale = session.ClampScale(view.Scale, view.ThreeD) };
        }

        private void Zoom(double factor, Point? anchor = null)
        {
            if (session == null || loading) return;
            double dx = 0, dy = 0;
            if (anchor is { } at && viewport.Bounds.Width > 0 && viewport.Bounds.Height > 0)
            {
                dx = (at.X / viewport.Bounds.Width - .5) * view.Width;
                dy = (at.Y / viewport.Bounds.Height - .5) * view.Height;
            }
            view = view.Zoom(session.ClampScale(view.Scale * factor, view.ThreeD), dx, dy);
            Schedule(debounce: true);
        }

        private void ShowSurvey(WorldSurvey result, WorldView camera)
        {
            var list = Stack(Hint(result.Summary), Hint($"X {Math.Floor(camera.X)} · Z {Math.Floor(camera.Z)}"));
            list.VerticalAlignment = VerticalAlignment.Top;
            if (result.Places.Count == 0) list.Children.Add(Hint("附近没有可显示的结果。"));
            foreach (var place in result.Places)
            {
                if (Math.Abs((long)place.X) > WorldView.Limit || Math.Abs((long)place.Z) > WorldView.Limit) continue;
                var jump = host.Btn(place.Label, () =>
                {
                    view = view with { Dimension = place.Dimension, X = place.X, Z = place.Z,
                        Slice = camera.Slice, Scale = view.ThreeD ? view.Scale : Math.Min(.5, view.Scale) };
                    Schedule();
                });
                jump.HorizontalAlignment = HorizontalAlignment.Stretch;
                jump.HorizontalContentAlignment = HorizontalAlignment.Left;
                jump.Content = Stack(SingleLine(place.Label, 12, true), Hint($"{place.X}, {place.Z}"));
                jump.Height = 56;
                ToolTip.SetTip(jump, place.Label);
                list.Children.Add(jump);
            }
            sidePanel.Child = Scroll(list);
            sidePanel.IsVisible = true;
        }

        private void BuildCommands(WorldPreviewSession source, Func<CancellationToken, WorldPreviewSession> reopen)
        {
            commands.Children.Clear();
            sidePanel.Child = null;
            sidePanel.IsVisible = false;
            bool syncing = false;
            double? planScale = null;
            var mode = host.Btn("3D", () =>
            {
                if (!view.ThreeD) planScale = view.Scale;
                bool threeD = !view.ThreeD;
                var size = Resolution(threeD || source.IsSchematic);
                double scale = source.IsSchematic ? view.Scale : threeD ? .115 : planScale ?? .4;
                view = view with { ThreeD = threeD, Yaw = threeD ? 35 : 0, Scale = source.ClampScale(scale, threeD),
                    Width = size.Width, Height = size.Height };
                Schedule();
            });
            mode.IsVisible = !source.IsSlime;
            mode.Width = 48;
            commands.Children.Add(mode);
            var dimensions = Combo(["主世界", "下界", "末地"]);
            dimensions.IsVisible = !source.IsSchematic && !source.IsSlime;
            dimensions.SelectionChanged += (_, _) =>
            {
                if (syncing || dimensions.SelectedIndex < 0) return;
                var dimension = Dimensions[dimensions.SelectedIndex];
                var target = source.Locations.FirstOrDefault(p => p.Dimension == dimension);
                view = view with { Dimension = dimension, X = target.X, Z = target.Z, Slice = null };
                Schedule();
            };
            commands.Children.Add(dimensions);
            var minus = host.Btn("−", () => Zoom(1.4));
            var plus = host.Btn("＋", () => Zoom(1 / 1.4));
            AutomationProperties.SetName(minus, "缩小");
            AutomationProperties.SetName(plus, "放大");
            commands.Children.Add(Row(minus, plus, host.Btn("复位", () => { ResetView(); Schedule(); })));
            var rotate = host.Btn("旋转", () => { view = view with { Yaw = (view.Yaw + 45) % 360 }; Schedule(); });
            commands.Children.Add(rotate);
            if (!source.IsSchematic && !source.IsSlime)
                commands.Children.Add(host.Btn("附近", () =>
                {
                    if (sidePanel.IsVisible) sidePanel.IsVisible = false;
                    else Schedule(survey: true);
                }));
            if (source.IsSave) commands.Children.Add(host.Btn("刷新", () => Schedule(reopen)));
            foreach (var target in source.Locations)
            {
                var button = host.Btn(target.Label, () =>
                {
                    view = view with { X = target.X, Z = target.Z, Dimension = target.Dimension, Slice = null };
                    Schedule();
                });
                ToolTip.SetTip(button, $"X {target.X} · Z {target.Z}");
                commands.Children.Add(button);
            }
            if (source.IsSave && source.Seed is long seed)
            {
                var showSeed = host.AsyncBtn("种子地图", () =>
                    new WorldViewer(host, dialog, "种子地图", token).ShowAsync(null, seed, source.Version));
                ToolTip.SetTip(showSeed, seed.ToString());
                commands.Children.Add(showSeed);
            }
            if (source.IsSchematic)
            {
                var materials = new ViewportList<SchematicMaterial>(item =>
                {
                    var name = SingleLine(BiomeKey.Short(item.Name), 12);
                    ToolTip.SetTip(name, item.Name);
                    return Pair(name, Text(item.Count.ToString("N0"), 12, true));
                }, 8) { ItemsSource = source.Palette };
                sidePanel.Child = Scroll(materials);
                commands.Children.Add(host.Btn($"材料 ({source.Palette.Count})", () => sidePanel.IsVisible = !sidePanel.IsVisible));
            }
            TextBox x = Edit("X"), z = Edit("Z"), y = Edit("表层");
            x.Width = z.Width = 88;
            y.Width = 73;
            x.MaxLength = z.MaxLength = 9;
            y.MaxLength = 6;
            AutomationProperties.SetName(x, "中心 X 坐标");
            AutomationProperties.SetName(z, "中心 Z 坐标");
            AutomationProperties.SetName(y, "可见层的最高 Y 坐标，留空显示表层");
            void Locate()
            {
                if (!int.TryParse(x.Text, out int bx) || !int.TryParse(z.Text, out int bz) ||
                    Math.Abs((long)bx) > WorldView.Limit || Math.Abs((long)bz) > WorldView.Limit)
                {
                    ShowMessage("请输入有效的 X 和 Z 整数坐标。");
                    return;
                }
                var limits = source.Height(view.Dimension);
                int? slice = null;
                if (!source.IsSlime && !string.IsNullOrWhiteSpace(y.Text))
                {
                    if (!int.TryParse(y.Text, out int value) || value < limits.Min || value > limits.Max)
                    {
                        ShowMessage($"高度范围为 {limits.Min} 至 {limits.Max}，留空返回表层。");
                        return;
                    }
                    slice = value;
                }
                view = source.IsSchematic ? view with { Slice = slice } : view with { X = bx, Z = bz, Slice = slice };
                Schedule();
            }
            foreach (var input in new[] { x, z, y })
                host.Enter(input, () => { Locate(); return Task.CompletedTask; });
            var coordinates = Row(Text("X", 12), x, Text("Z", 12), z);
            coordinates.IsVisible = !source.IsSchematic;
            var layer = Row(Text("Y", 12), y);
            layer.IsVisible = !source.IsSlime;
            commands.Children.Add(Row(coordinates, layer, host.Btn(source.IsSchematic ? "切片" : "定位", Locate)));
            commands.Children.Add(host.AsyncBtn("复制坐标", () => host.Copy($"{Math.Floor(view.X)} {view.Slice?.ToString() ?? "~"} {Math.Floor(view.Z)}")));
            syncControls = () =>
            {
                syncing = true;
                mode.Content = view.ThreeD ? "2D" : "3D";
                ToolTip.SetTip(mode, view.ThreeD ? "切换到俯视图" : "切换到三维视图");
                rotate.IsVisible = view.ThreeD;
                dimensions.SelectedIndex = Array.IndexOf(Dimensions, view.Dimension);
                x.Text = Math.Floor(view.X).ToString();
                z.Text = Math.Floor(view.Z).ToString();
                y.Text = view.Slice?.ToString() ?? "";
                position.Text = $"X {x.Text} · Z {z.Text}  /  {view.Scale * view.Width:N0} 格宽";
                detail.Text = view.ThreeD ? "左键平移 · 右键旋转 · 滚轮缩放" : "拖动平移 · 滚轮缩放";
                syncing = false;
            };
        }

        private void BindViewport()
        {
            Point? pressed = null;
            bool rotate = false;
            viewport.SizeChanged += (_, _) =>
            {
                if (loading || session == null || token.IsCancellationRequested) return;
                var size = Resolution(view.ThreeD || session.IsSchematic);
                if (view.Width == size.Width && view.Height == size.Height) return;
                double scale = session.ClampScale(view.Scale * view.Width / size.Width, view.ThreeD);
                view = view with { Width = size.Width, Height = size.Height, Scale = scale };
                Schedule(debounce: true);
            };
            viewport.PointerWheelChanged += (_, e) =>
            {
                if (pressed.HasValue || e.Delta.Y == 0) return;
                Zoom(Math.Pow(1.32, -Math.Clamp(e.Delta.Y, -3, 3)), e.GetPosition(viewport));
                e.Handled = true;
            };
            viewport.PointerPressed += (_, e) =>
            {
                if (loading || session == null) return;
                var buttons = e.GetCurrentPoint(viewport).Properties;
                rotate = view.ThreeD && buttons.IsRightButtonPressed;
                if (!rotate && !buttons.IsLeftButtonPressed) return;
                pressed = e.GetPosition(viewport);
                viewport.Focus();
                e.Pointer.Capture(viewport);
                e.Handled = true;
            };
            viewport.PointerMoved += (_, e) =>
            {
                if (pressed is not { } origin || loading) return;
                var delta = e.GetPosition(viewport) - origin;
                if (rotate)
                {
                    view = view with { Yaw = (view.Yaw + delta.X * .45) % 360 };
                    pressed = e.GetPosition(viewport);
                    Schedule(debounce: true);
                }
                else { drag.X = delta.X; drag.Y = delta.Y; }
                e.Handled = true;
            };
            viewport.PointerReleased += (_, e) =>
            {
                if (pressed is not { } origin) return;
                pressed = null;
                var delta = e.GetPosition(viewport) - origin;
                if (!rotate && viewport.Bounds.Width > 0 && viewport.Bounds.Height > 0)
                    view = view.Pan(-delta.X * view.Width / viewport.Bounds.Width, -delta.Y * view.Height / viewport.Bounds.Height);
                e.Pointer.Capture(null);
                Schedule();
                e.Handled = true;
            };
            viewport.PointerCaptureLost += (_, _) =>
            {
                if (pressed.HasValue) drag.X = drag.Y = 0;
                pressed = null;
            };
            viewport.KeyDown += (_, e) =>
            {
                if (loading || session == null) return;
                switch (e.Key)
                {
                    case Key.Home: ResetView(); break;
                    case Key.Up: view = view.Pan(0, -50); break;
                    case Key.Down: view = view.Pan(0, 50); break;
                    case Key.Left: view = view.Pan(-50, 0); break;
                    case Key.Right: view = view.Pan(50, 0); break;
                    default: return;
                }
                e.Handled = true;
                Schedule(debounce: true);
            };
        }
    }
}
