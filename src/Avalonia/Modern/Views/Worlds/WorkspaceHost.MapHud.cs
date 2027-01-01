// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PCLLF.Desktop.Backend;
using PCLLF.WorldPreview.Core;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class WorldViewer
    {
        private WorldCameraMode cameraMode;
        private MapPlate? mapStatus, navigation, elevation, jumpPlate, surfaceHint;
        private WorldView? lastSurvey;
        private double planScale;
        private bool probing;
        private Point? pendingProbe;

        private Bitmap? frost;
        private event Action? invalidatePlates;

        // The underlying map, excluding text markers, provides the glass colour.
        // Clip a single shared image in scene coordinates, even during a pan.
        private sealed class MapPlate(WorldViewer owner) : Decorator
        {
            internal static readonly StyledProperty<IBrush?> TintProperty =
                AvaloniaProperty.Register<MapPlate, IBrush?>("Tint");
            private static readonly Pen Edge = new(Brush.Parse("#35FFFFFF"), .7);

            static MapPlate() => AffectsRender<MapPlate>(TintProperty);

            protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
            {
                base.OnAttachedToVisualTree(e);
                owner.invalidatePlates += InvalidateVisual;
            }

            protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
            {
                owner.invalidatePlates -= InvalidateVisual;
                base.OnDetachedFromVisualTree(e);
            }

            public override void Render(DrawingContext context)
            {
                var rect = new Rect(Bounds.Size);
                var shade = GetValue(TintProperty);
                using var clip = context.PushClip(new RoundedRect(rect, 12));
                if (owner.frost is { } image && owner.image.Bounds is { Width: > 0, Height: > 0 } bounds &&
                    owner.image.TranslatePoint(default, this) is { } origin &&
                    owner.image.TranslatePoint(new Point(bounds.Width, bounds.Height), this) is { } end)
                {
                    context.DrawImage(image, new Rect(origin, end));
                    using var tint = context.PushOpacity(.68);
                    context.DrawRectangle(shade, null, rect);
                }
                else context.DrawRectangle(shade, null, rect);
                context.DrawRectangle(null, Edge, new RoundedRect(rect.Deflate(.35), 12));
            }
        }

        private MapPlate Hud(Control content, double padding = 3)
        {
            var panel = new MapPlate(this) { Child = content, Padding = new Thickness(padding + .7) };
            panel.Bind(MapPlate.TintProperty, new DynamicResourceExtension("MapControl"));
            return panel;
        }

        private Button MapChip(string name, string tip, Action click)
        {
            var item = host.Btn(name, click);
            item.Classes.Clear();
            item.Classes.Add("segment");
            item.Padding = new Thickness(9, 0);
            item.FontSize = 12.5;
            item.FontWeight = FontWeight.Normal;
            item.MinWidth = 0;
            item.Height = 31;
            item.CornerRadius = new CornerRadius(8);
            item.Background = Brushes.Transparent;
            ToolTip.SetTip(item, tip);
            AutomationProperties.SetName(item, PCLCS.LauncherText.Get(name));
            return item;
        }

        private Button MapIcon(string path, string hint, Action click)
        {
            var item = host.Symbol(path, hint, click);
            item.Width = item.Height = 32;
            item.CornerRadius = new CornerRadius(8);
            item.Padding = default;
            return item;
        }

        private void FitMapHud()
        {
            if (mapStatus == null || navigation == null || elevation == null || jumpPlate == null ||
                surfaceHint == null || session is not { IsSchematic: false } source) return;
            var width = stage.Bounds.Width;
            var height = stage.Bounds.Height;
            if (width <= 0 || height <= 0) return;
            var cramped = height < 430;
            var tiny = width < 452;
            mapStatus.MaxWidth = Math.Max(70, width - 245);
            mapStatus.IsVisible = !WorldDrawerOpen;
            footer.MaxWidth = Math.Max(108, width - 215);
            footer.IsVisible = !WorldDrawerOpen;
            jumpPlate.IsVisible = !source.IsSlime && !WorldDrawerOpen && !view.ThreeD && (!cramped || !tiny);
            jumpPlate.VerticalAlignment = cramped ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            double offset = Math.Clamp(width - 370, 104, 162);
            jumpPlate.Margin = cramped ? new Thickness(offset, 12, 0, 0) : new Thickness(12, 0, 0, 78);
            if (cramped && jumpPlate.IsVisible) mapStatus.MaxWidth = Math.Max(64, offset - 19);
            elevation.IsVisible = !source.IsSlime && height > 220 && (!WorldDrawerOpen || !tiny);
            elevation.MaxHeight = 390;
            surfaceHint.IsVisible = view.Slice.HasValue && !WorldDrawerOpen && height >= 310 && width >= 360;
        }

        private void ChangeCamera(WorldCameraMode mode, bool? force3D = null)
        {
            if (loading || session is not { IsSchematic: false, IsSlime: false } source) return;
            if (!view.ThreeD) planScale = view.Scale;
            bool threeD = force3D ?? (mode == WorldCameraMode.Auto
                ? view.Scale <= HybridMapCamera.Enter3D : mode != WorldCameraMode.Plan);
            cameraMode = mode;
            var (width, height) = Resolution(threeD);
            var scale = threeD == view.ThreeD ? view.Scale : threeD ? .115 :
                mode == WorldCameraMode.Auto ? HybridMapCamera.Exit3D : planScale;
            view = view with
            {
                ThreeD = threeD, FreeFlight = mode == WorldCameraMode.Free, ElevationOffset = 0,
                PitchDegrees = mode == WorldCameraMode.Free ? 55 : 42,
                Yaw = threeD ? view.Yaw : 0, Scale = source.ClampScale(scale, threeD),
                Width = width, Height = height
            };
            viewport.Focus();
            Schedule();
        }

        private void BuildMapHud(WorldPreviewSession source, Func<CancellationToken, WorldPreviewSession> reopen)
        {
            bool syncing = false;
            planScale = view.Scale;
            var dimensions = Identify(Combo(["主世界", "下界", "末地"]), "Dimension");
            dimensions.IsVisible = !source.IsSlime;
            dimensions.Width = 103;
            AutomationProperties.SetName(dimensions, "维度");
            dimensions.SelectionChanged += (_, _) =>
            {
                if (syncing || dimensions.SelectedIndex < 0) return;
                var dimension = Dimensions[dimensions.SelectedIndex];
                var target = source.Locations.FirstOrDefault(p => p.Dimension == dimension);
                view = view with { Dimension = dimension, X = target.X, Z = target.Z, Slice = null };
                Schedule();
            };
            headerActions.Children.Add(dimensions);
            var origin = source.Locations.FirstOrDefault(p => p.Label == "出生点");
            var spawn = Identify(MapIcon("M3,11 L12,3 L21,11 M5,10 V21 H10 V15 H14 V21 H19 V10",
                "世界出生点", () =>
                {
                    view = view with { X = origin.X, Z = origin.Z, Dimension = origin.Dimension, Slice = null };
                    Schedule();
                }), "Spawn");
            spawn.IsVisible = !source.IsSlime;
            spawn.IsEnabled = origin.Label != null;
            ToolTip.SetTip(spawn, spawn.IsEnabled ? $"世界出生点 · X {origin.X} · Z {origin.Z}" : "未读取到出生点");
            headerActions.Children.Add(spawn);
            if (source.IsSave)
            {
                var overlay = Identify(new CheckBox { Content = "叠加未探索种子", IsEnabled = source.CanOverlaySeed }, "SeedOverlay");
                ToolTip.SetTip(overlay, source.CanOverlaySeed ? "仅在未生成的区块叠加种子预测" : "需要可用的世界种子和支持的预测版本");
                overlay.IsCheckedChanged += (_, _) =>
                {
                    view = view with { SeedOverlay = overlay.IsChecked == true };
                    Schedule();
                };
                var explore = Identify(host.AsyncBtn("种子探索器", () =>
                {
                    token.ThrowIfCancellationRequested();
                    if (source.Seed is not long seed || host.vm.IsPageHidden(Route.Worlds)) return Task.CompletedTask;
                    return host.ShowPreview("Seed", "种子探索器", null, seed, source.Version);
                }), "OpenSeed");
                explore.IsEnabled = source.Seed.HasValue && !host.vm.IsPageHidden(Route.Worlds);
                ToolTip.SetTip(explore, explore.IsEnabled ? "用此种子打开探索器" : "未读取到种子或已隐藏探索器");
                headerActions.Children.AddRange([overlay, explore, MapIcon("M20,4 V10 H14 M19.5,10 A7,7 0 1 0 20,15",
                    "刷新存档", () => Schedule(reopen))]);
            }

            var status = SingleLine("", 12);
            mapStatus = Identify(Hud(status, 10), "MapStatus");
            mapStatus.IsHitTestVisible = false;
            mapStatus.HorizontalAlignment = HorizontalAlignment.Left;
            mapStatus.VerticalAlignment = VerticalAlignment.Top;
            mapStatus.Margin = new Thickness(12, 12, 0, 0);
            stage.Children.Add(mapStatus);
            var modes = new List<(WorldCameraMode Mode, Button Button)>();
            void Mode(WorldCameraMode mode, string label, string hint)
            {
                var button = Identify(MapChip(label, hint, () => ChangeCamera(mode)), "Mode" + mode);
                commands.Children.Add(button);
                modes.Add((mode, button));
            }
            Mode(WorldCameraMode.Auto, "自动", "拉近进入 3D，拉远回到俯视地图");
            Mode(WorldCameraMode.Plan, "2D", "锁定俯视地图");
            Mode(WorldCameraMode.ThreeD, "3D", "左键平移 · 右键或 Shift + 左键旋转");
            Mode(WorldCameraMode.Free, "自由飞行", "左键环绕 · 右键平移 · WASD 移动 · Q/E 升降 · Shift 加速");
            commandPlate.IsVisible = !source.IsSlime;

            var slider = Identify(new Slider { Orientation = Orientation.Vertical, Minimum = -64, Maximum = 319,
                TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 10,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch,
                Width = 38 }, "HeightSlider");
            AutomationProperties.SetName(slider, "Y 轴切片");
            void Slice(int? level)
            {
                if (loading || source.IsSlime) return;
                var range = source.Height(view.Dimension);
                int? next = !level.HasValue || level == range.Surface ? null : Math.Clamp(level.Value, range.Min, range.Max);
                if (view.Slice == next) return;
                view = view with { Slice = next };
                Schedule(debounce: true);
            }
            slider.ValueChanged += (_, _) => { if (!syncing) Slice((int)Math.Round(slider.Value)); };
            var height = MapChip("Y", "输入准确高度 · PageUp / PageDown 每次调整 10 格", OpenWorldTravel);
            height.Padding = default;
            var surface = MapChip("地表", "回到地表", () => Slice(null));
            var zero = MapChip("Y 0", "切到 Y 0", () => Slice(0));
            var column = new Grid { Width = 54, RowDefinitions = new("Auto,*,Auto,Auto") };
            Grid.SetRow(slider, 1);
            Grid.SetRow(surface, 2);
            Grid.SetRow(zero, 3);
            column.Children.AddRange([height, slider, surface, zero]);
            elevation = Hud(column);
            elevation.HorizontalAlignment = HorizontalAlignment.Right;
            elevation.Margin = new Thickness(0, 62, 12, 64);
            stage.Children.Add(elevation);
            var returnSurface = MapChip("回到地表", "结束切片", () => Slice(null));
            surfaceHint = Hud(returnSurface);
            surfaceHint.Margin = new Thickness(0, 60, 0, 0);
            surfaceHint.HorizontalAlignment = HorizontalAlignment.Center;
            surfaceHint.VerticalAlignment = VerticalAlignment.Top;
            stage.Children.Add(surfaceHint);

            var compass = Identify(MapIcon("M2,21 L12,2 L22,21 L12,16 Z", "朝北（N）", () =>
            {
                view = view with { Yaw = 0 }; Schedule();
            }), "Compass");
            var rotation = new RotateTransform();
            ((Control)compass.Content!).RenderTransform = rotation;
            var photo = MapIcon("M2,7 H7 L9,4 H15 L17,7 H22 V20 H2 Z M16,13 A4,4 0 1 1 8,13 A4,4 0 1 1 16,13",
                "保存预览图", () => _ = host.Guard(ExportPreview));
            var plus = Identify(MapIcon("M3,12 H21 M12,3 V21", "放大", () => Zoom(1 / HybridMapCamera.ZoomStep)), "ZoomIn");
            // A perfectly horizontal path has an empty layout rectangle in Avalonia.
            var minus = Identify(MapChip("−", "缩小", () => Zoom(HybridMapCamera.ZoomStep)), "ZoomOut");
            minus.Width = minus.Height = 32;
            minus.Padding = default;
            minus.FontSize = 20;
            var reset = MapIcon("M20,4 V10 H14 M19.5,10 A7,7 0 1 0 20,15", "重置视图", () => { ResetView(); Schedule(); });
            var nav = Row(compass, photo, plus, minus, reset);
            nav.Spacing = 0;
            navigation = Identify(Hud(nav), "MapNavigation");
            navigation.Margin = new Thickness(0, 0, 12, 12);
            navigation.VerticalAlignment = VerticalAlignment.Bottom;
            navigation.HorizontalAlignment = HorizontalAlignment.Right;
            stage.Children.Add(navigation);
            var jump = MapChip("进入 3D", "放大并切到三维视角", () => ChangeCamera(WorldCameraMode.ThreeD));
            var progress = Surface(new Border(), "Ink", 1, false);
            progress.Height = 2;
            progress.VerticalAlignment = VerticalAlignment.Bottom;
            progress.HorizontalAlignment = HorizontalAlignment.Left;
            progress.IsHitTestVisible = false;
            jumpPlate = Hud(new Grid { Children = { jump, progress } });
            Identify(jumpPlate, "MapJump");
            Identify(footer, "MapReadout");
            jumpPlate.HorizontalAlignment = HorizontalAlignment.Left;
            stage.Children.Add(jumpPlate);
            var ruler = SingleLine("", 11);
            var bar = Surface(new Border(), "Ink", 1, false);
            bar.Height = 2;
            bar.VerticalAlignment = VerticalAlignment.Center;
            var length = Row(bar, ruler);
            var note = SingleLine("", 12);
            var caption = Pair(note, length);
            caption.ColumnSpacing = 8;
            if (footer.Child is StackPanel oldReadout) oldReadout.Children.Remove(detail);
            footer.Child = null;
            var readout = Stack(caption, detail);
            readout.Spacing = 0;
            footer.Child = readout;
            footer.Padding = new Thickness(8);
            footer.Margin = new Thickness(12, 0, 0, 12);
            footer.HorizontalAlignment = HorizontalAlignment.Left;
            note.Text = source.IsSave ? $"只读存档 {source.Version}" : source.IsSlime ? "史莱姆区块" : "种子预测";
            BuildWorldDrawer(source);
            syncControls = () =>
            {
                syncing = true;
                try
                {
                    dimensions.SelectedIndex = Array.IndexOf(Dimensions, view.Dimension);
                    var range = source.Height(view.Dimension);
                    slider.Minimum = range.Min;
                    slider.Maximum = range.Max;
                    slider.Value = view.Slice ?? range.Surface;
                    height.Content = $"Y {slider.Value:0}";
                    returnSurface.Content = $"当前 Y={slider.Value:0}  ·  回到地表";
                    rotation.Angle = -view.Yaw;
                    var steps = Math.Max(0, (int)Math.Ceiling(Math.Log(view.Scale / HybridMapCamera.Enter3D, HybridMapCamera.ZoomStep)));
                    jump.Content = steps == 0 ? "进入 3D" : $"距 3D 还剩 {steps} 格";
                    progress.Width = Math.Min(80, Math.Max(5, 80 - 7 * steps));
                    foreach (var (mode, button) in modes)
                    {
                        bool active = mode == cameraMode;
                        if (button.Classes.Contains("activeSegment") == active) continue;
                        button.Classes.Set("activeSegment", active);
                        button.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
                        if (active) button.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
                        else button.Background = Brushes.Transparent;
                    }
                    var blocks = 1;
                    double scale = view.Scale * view.Width / Math.Max(1, viewport.Bounds.Width);
                    while (blocks < 4096 && blocks / scale < 33) blocks *= 2;
                    ruler.Text = $"{blocks} 格";
                    bar.Width = Math.Min(86, blocks / scale);
                    status.Text = source.IsSave ? "存档实景" : source.IsSlime ? "史莱姆区块" : "种子预测";
                    detail.Text = $"X {Math.Floor(view.X)}   Z {Math.Floor(view.Z)}";
                    SyncWorldDrawer();
                    FitMapHud();
                }
                finally { syncing = false; }
            };
        }

        private bool NeedSurvey(WorldView camera, WorldPreviewSession source)
        {
            if (source.IsSlime) return false;
            double radius = source.IsSave ? 96 : 512;
            return lastSurvey is not { } previous || camera.Dimension != previous.Dimension ||
                camera.Slice != previous.Slice || Math.Abs(previous.X - camera.X) >= radius ||
                Math.Abs(previous.Z - camera.Z) >= radius;
        }

        private void UpdateMapStatus(bool empty)
        {
            if (mapStatus?.Child is TextBlock label && session is { } map)
                label.Text = empty ? "此处没有可见方块" : map.IsSave ? "存档实景" : map.IsSlime ? "史莱姆区块" : "种子预测";
            if (!empty) detail.Text = $"X {Math.Floor(view.X)}   Y {view.Slice?.ToString() ?? "~"}   Z {Math.Floor(view.Z)}";
        }

        private void ProbeAt(Point point, WorldPreviewSession map)
        {
            pendingProbe = point;
            if (probing || token.IsCancellationRequested) return;
            _ = SampleLatest(map);
        }

        private async Task SampleLatest(WorldPreviewSession map)
        {
            probing = true;
            try
            {
                while (pendingProbe.HasValue && session == map && !token.IsCancellationRequested)
                {
                    await Task.Delay(40, token);
                    if (pendingProbe is not { } pixel || session != map || loading) break;
                    pendingProbe = null;
                    var camera = view;
                    var u = pixel.X / Math.Max(1, viewport.Bounds.Width);
                    var v = pixel.Y / Math.Max(1, viewport.Bounds.Height);
                    var result = await Task.Run(() => map.Probe(camera, u, v, token), token);
                    if (result == null || token.IsCancellationRequested || session != map || camera != view) continue;
                    var label = string.Join(" · ", new[] { result.Block, result.Biome }
                        .Where(s => !string.IsNullOrEmpty(s)).Select(BiomeKey.Short));
                    detail.Text = $"X {result.X}   Y {result.Y?.ToString() ?? "~"}   Z {result.Z}   {label}";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested && session == map)
                    ToolTip.SetTip(detail, error.GetBaseException().Message);
            }
            finally { probing = false; }
        }

        private async Task ExportPreview()
        {
            if (image.Source is not Bitmap || TopLevel.GetTopLevel(host.deck) is not TopLevel owner) return;
            var file = await owner.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "保存预览图", SuggestedFileName = $"Minecraft-{DateTime.Now:yyyyMMdd-HHmmss}.png",
                DefaultExtension = "png", FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
            });
            if (file == null || token.IsCancellationRequested || image.Source is not Bitmap frame) return;
            if (!file.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择 PNG 文件。");
            // Freeze the current frame before yielding: a render can replace and dispose it.
            using var encoded = new MemoryStream();
            frame.Save(encoded, new PngBitmapEncoderOptions());
            encoded.Position = 0;
            await using var output = await file.OpenWriteAsync();
            output.SetLength(0);
            await encoded.CopyToAsync(output);
        }
    }
}
