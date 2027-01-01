// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using PCLLF.WorldPreview.Core;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    private sealed partial class WorldViewer
    {
        private WorldDrawer? worldDrawer;
        private bool WorldDrawerOpen => worldDrawer?.Open != null;
        private void OpenWorldTravel() => worldDrawer?.Toggle("前往");
        private bool DismissWorldDrawer() => worldDrawer?.Dismiss() == true;
        private void SyncWorldDrawer()
        {
            worldDrawer?.Sync();
            FitMapHud();
        }
        private void UpdateWorldDrawer(WorldSurvey survey, WorldView camera) => worldDrawer?.Results(survey, camera);

        private void BuildWorldDrawer(WorldPreviewSession source)
        {
            worldDrawer?.Detach();
            worldDrawer = source.IsSchematic ? null : new WorldDrawer(this, source);
            worldDrawer?.Attach();
        }

        // A new seed has its own query results and bookmarks. Never apply a late
        // bookmark read to another world, even when both use the same viewer.
        private sealed class WorldDrawer
        {
            private static readonly (string Id, string Name, string Icon)[] Tools =
            [
                ("Biomes", "群系", "M20,3 C19,8 23,20 10,20 C3,20 2,12 7,8 C10,5 17,7 20,3 M3,22 L14,11"),
                ("Structures", "结构", "M3,20 H21 M5,20 V10 L12,4 L19,10 V20 M10,20 V14 H14 V20 M3,11 L12,3 L21,11"),
                ("Search", "查找", "M17,10 A7,7 0 1 1 3,10 A7,7 0 1 1 17,10 M15,15 L21,21"),
                ("Pins", "标记", "M12,22 C12,22 4,14 4,9 A8,8 0 1 1 20,9 C20,14 12,22 12,22 M15,9 A3,3 0 1 1 9,9 A3,3 0 1 1 15,9"),
                ("Display", "显示", "M3,6 H7 M11,6 H21 M3,17 H13 M17,17 H21 M11,6 A2,2 0 1 1 7,6 A2,2 0 1 1 11,6 M17,17 A2,2 0 1 1 13,17 A2,2 0 1 1 17,17"),
                ("Travel", "前往", "M21,3 L4,10 L11,13 L14,20 Z")
            ];
            private readonly WorldViewer owner;
            private readonly WorkspaceLayout host;
            private readonly WorldPreviewSession source;
            private readonly string sourceKey;
            private readonly WorldPinStore store = new(Path.Combine(DesktopPaths.Data, "WorldPreview", "pins.json"));
            private readonly GridLines gridLines = new() { IsVisible = false, IsHitTestVisible = false, ClipToBounds = true };
            private readonly Canvas markers = Identify(new Canvas { IsHitTestVisible = false, ClipToBounds = true }, "Markers");
            private readonly StackPanel icons = Stack(), body = Stack();
            private readonly TextBlock title = SingleLine("", 16, true);
            private readonly MapPlate rail, drawer;
            private readonly ScrollViewer scroll;
            private readonly Motion reveal;
            private readonly HashSet<string> hiddenStructures = [];
            private IReadOnlyList<WorldPin> pins = [];
            private WorldSurvey? results;
            private WorldView surveyed;
            private int pinRead;
            private bool showPins = true, showStructures = true, showBiomes;
            private Action? refresh;
            private WorldView Camera => owner.view;
            private bool Current => owner.worldDrawer == this && !owner.token.IsCancellationRequested && owner.session == source;
            internal string? Open { get; private set; }

            internal WorldDrawer(WorldViewer owner, WorldPreviewSession source)
            {
                this.owner = owner;
                host = owner.host;
                this.source = source;
                sourceKey = WorldPinStore.SourceKey(source.PinSource);
                DefaultStructures();
                icons.Spacing = 0;
                foreach (var tool in Tools)
                {
                    var button = Identify(host.Symbol(tool.Icon, tool.Name, () => Toggle(tool.Name)), tool.Id);
                    button.Width = 34;
                    button.MinHeight = 0;
                    button.CornerRadius = new(9);
                    icons.Children.Add(button);
                }
                rail = Identify(owner.Hud(icons), "Rail");
                rail.HorizontalAlignment = HorizontalAlignment.Left;
                rail.VerticalAlignment = VerticalAlignment.Center;
                rail.ZIndex = 20;
                var close = Identify(host.Symbol("M5,5 L19,19 M5,19 L19,5", "收起工具", () => Dismiss()), "CloseDrawer");
                close.Width = close.Height = 30;
                body.VerticalAlignment = VerticalAlignment.Top;
                body.Spacing = 7;
                body.Margin = new Thickness(0, 0, 6, 4);
                scroll = Scroll(body);
                Grid.SetRow(scroll, 1);
                var layout = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 7, Children = { Pair(title, close), scroll } };
                drawer = Identify(owner.Hud(layout, 12), "Drawer");
                drawer.ZIndex = 21;
                drawer.HorizontalAlignment = HorizontalAlignment.Left;
                drawer.Margin = new Thickness(64, 11, 0, 11);
                drawer.IsVisible = false;
                var shift = new TranslateTransform();
                drawer.RenderTransform = shift;
                reveal = new Motion(drawer, 0, .26, .92, t =>
                {
                    drawer.Opacity = Motion.Unit(t);
                    shift.X = -14 * (1 - t);
                    if (Open == null && t <= 0) drawer.IsVisible = false;
                });
                reveal.To(0, true);
            }

            internal void Attach()
            {
                // Keep labels underneath the HUD and move them with the bitmap while dragging.
                gridLines.RenderTransform = markers.RenderTransform = owner.image.RenderTransform;
                owner.stage.SizeChanged += StageChanged;
                int layer = owner.stage.Children.IndexOf(owner.viewport) + 1;
                owner.stage.Children.Insert(layer, gridLines);
                owner.stage.Children.Insert(layer + 1, markers);
                owner.stage.Children.AddRange([rail, drawer]);
                Sync();
                _ = host.Guard(() => LoadPins());
            }

            internal void Detach()
            {
                owner.stage.SizeChanged -= StageChanged;
                owner.stage.Children.Remove(gridLines);
                owner.stage.Children.Remove(markers);
                owner.stage.Children.Remove(rail);
                owner.stage.Children.Remove(drawer);
            }

            private void StageChanged(object? sender, SizeChangedEventArgs e) => Sync();

            internal void Sync()
            {
                if (!Current) return;
                double h = owner.stage.Bounds.Height;
                double w = owner.stage.Bounds.Width;
                rail.Margin = new Thickness(12, 48, 0, h < 360 ? 60 : 65);
                foreach (var button in icons.Children) button.Height = Math.Clamp(Math.Floor((h - 122) / Tools.Length), 18, 36);
                drawer.Width = Math.Clamp(w - 148, 170, 308);
                if (results != null && (surveyed.Dimension != Camera.Dimension || surveyed.Slice != Camera.Slice))
                {
                    results = null;
                    refresh?.Invoke();
                }
                DrawMarkers();
            }

            internal void Results(WorldSurvey survey, WorldView camera)
            {
                if (!Current || camera.Dimension != Camera.Dimension || camera.Slice != Camera.Slice) return;
                results = survey;
                surveyed = camera;
                DrawMarkers();
                if (Open is "群系" or "结构" or "查找") refresh?.Invoke();
            }

            private void SelectTool()
            {
                for (int i = 0; i < Tools.Length; i++)
                {
                    var button = (Button)icons.Children[i];
                    if (Open == Tools[i].Name)
                        button.Bind(Button.BackgroundProperty, new DynamicResourceExtension("Picked"));
                    else button.Background = Brushes.Transparent;
                }
            }

            internal void Toggle(string name)
            {
                if (!Current || owner.loading) return;
                if (name == Open) { Dismiss(); return; }
                Open = name;
                title.Text = PCLCS.LauncherText.Get(name);
                drawer.IsVisible = drawer.IsHitTestVisible = drawer.IsEnabled = true;
                SelectTool();
                refresh = null;
                scroll.Offset = default;
                body.Children.Clear();
                switch (name)
                {
                    case "群系" or "结构" or "查找": Search(); break;
                    case "标记": Bookmarks(); break;
                    case "显示": Display(); break;
                    case "前往": Travel(); break;
                }
                reveal.To(1, !host.ResourceMotion);
                owner.FitMapHud();
            }

            internal bool Dismiss()
            {
                if (Open == null) return false;
                Open = null;
                refresh = null;
                drawer.IsHitTestVisible = drawer.IsEnabled = false;
                SelectTool();
                reveal.To(0, !host.ResourceMotion);
                owner.FitMapHud();
                if (TopLevel.GetTopLevel(host.deck) is MainWindow { IsActive: true }) owner.viewport.Focus();
                return true;
            }

            private void Jump(int x, int z, int? slice, WorldDimension dimension)
            {
                if (!Current || !InRange(x, z)) return;
                Dismiss();
                owner.view = Camera with { X = x, Z = z, Slice = slice, Dimension = dimension };
                owner.Schedule();
            }

            private static bool InRange(int x, int z) => Math.Abs((long)x) <= WorldView.Limit && Math.Abs((long)z) <= WorldView.Limit;
            private static bool Biome(WorldLocation place) => place.Label.StartsWith("群系 · ", StringComparison.Ordinal);
            private static string Name(WorldLocation place) =>
                Biome(place) || place.Label.StartsWith("结构 · ", StringComparison.Ordinal) ? place.Label[5..] : place.Label;

            private void DefaultStructures()
            {
                showStructures = true;
                hiddenStructures.Clear();
                if (source.IsSave) return;
                for (int i = 1; i < SeedWorldSource.Structures.Length; i++)
                    if (i is not (5 or 8 or 9 or 10 or 13 or 18 or 19 or 20 or 24))
                        hiddenStructures.Add(SeedWorldSource.Structures[i]);
            }

            private Button Small(string label, Action action)
            {
                var button = host.Btn(label, action);
                button.Padding = new Thickness(8, 0);
                button.MinHeight = 30;
                button.FontSize = 12.5;
                return button;
            }

            private void Search()
            {
                if (source.IsSlime)
                {
                    body.Children.Add(Hint("史莱姆区块地图不包含群系和结构数据。"));
                    return;
                }
                var input = Identify(Edit(Open == "群系" ? "搜索名称或群系 ID" : "搜索名称或坐标"), "SearchInput");
                var summary = Hint("");
                var list = Stack();
                list.Spacing = 4;
                var tools = new WrapPanel { ItemSpacing = 4, LineSpacing = 4 };
                var survey = Identify(host.AsyncBtn("查找附近", async () =>
                {
                    // A survey shares the render queue. Do not cancel the only
                    // outstanding first frame and leave the user with an empty map.
                    if (owner.image.Source == null) await owner.work;
                    if (Current && owner.image.Source != null) owner.Schedule(survey: true);
                }), "Survey");
                survey.Padding = new Thickness(8, 0);
                tools.Children.Add(survey);
                if (Open == "群系") tools.Children.Add(Small("取消高亮", () =>
                {
                    owner.view = Camera with { HighlightBiome = null };
                    owner.Schedule();
                }));
                if (Open == "结构")
                {
                    tools.Children.Add(Small("默认", () => { DefaultStructures(); DrawMarkers(); refresh?.Invoke(); }));
                    tools.Children.Add(Small("全部", () => { showStructures = true; hiddenStructures.Clear(); DrawMarkers(); refresh?.Invoke(); }));
                    tools.Children.Add(Small("清空", () => { showStructures = false; DrawMarkers(); refresh?.Invoke(); }));
                }
                body.Children.AddRange([input, tools, summary, list]);
                void Fill()
                {
                    list.Children.Clear();
                    var term = input.Text?.Trim() ?? "";
                    summary.Text = results == null ? "从视野中心开始查找。" :
                        $"{results.Summary} · X {Math.Floor(surveyed.X)}  Z {Math.Floor(surveyed.Z)}";
                    if (results == null) return;
                    var places = results.Places.Where(p => p.Dimension == Camera.Dimension && InRange(p.X, p.Z) &&
                        (Open == "查找" || Biome(p) == (Open == "群系")) &&
                        $"{p.Label} {p.X} {p.Z}".Contains(term, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(p => Math.Pow(p.X - Camera.X, 2) + Math.Pow(p.Z - Camera.Z, 2));
                    foreach (var place in Open == "查找" ? places.AsEnumerable() : places.DistinctBy(Name))
                    {
                        string name = Name(place);
                        void Go() => Jump(place.X, place.Z, Camera.Slice, place.Dimension);
                        Control row;
                        if (Open == "查找")
                        {
                            var jump = Small(place.Label, Go);
                            jump.HorizontalAlignment = HorizontalAlignment.Stretch;
                            jump.HorizontalContentAlignment = HorizontalAlignment.Left;
                            jump.Content = Stack(SingleLine(place.Label, 13), Hint($"X {place.X}   Z {place.Z}"));
                            jump.Height = 52;
                            row = jump;
                        }
                        else if (Open == "结构")
                        {
                            var check = Option(name, showStructures && !hiddenStructures.Contains(name), on =>
                            {
                                if (!showStructures && on)
                                {
                                    showStructures = true;
                                    hiddenStructures.UnionWith(results!.Places.Where(p => !Biome(p)).Select(Name));
                                }
                                if (on) hiddenStructures.Remove(name); else hiddenStructures.Add(name);
                                DrawMarkers();
                            });
                            row = Pair(check, Small("最近", Go));
                        }
                        else
                        {
                            var highlight = Small(name, () =>
                            {
                                owner.view = Camera with { HighlightBiome = name };
                                showBiomes = true;
                                Go();
                            });
                            highlight.Content = SingleLine(name, 12);
                            highlight.HorizontalAlignment = HorizontalAlignment.Stretch;
                            row = Pair(highlight, Small("最近", Go));
                        }
                        ToolTip.SetTip(row, $"{place.Label} · X {place.X} · Z {place.Z}");
                        list.Children.Add(row);
                    }
                    if (list.Children.Count == 0) list.Children.Add(Hint("附近未找到匹配项。"));
                }
                Action apply = Fill;
                refresh = apply;
                input.TextChanged += (_, _) => { if (refresh == apply) Fill(); };
                Fill();
            }

            private static CheckBox Option(string label, bool value, Action<bool> set)
            {
                var check = new CheckBox { Content = SingleLine(label, 13), IsChecked = value };
                AutomationProperties.SetName(check, label);
                check.IsCheckedChanged += (_, _) => set(check.IsChecked == true);
                return check;
            }

            private void Display()
            {
                if (!source.IsSlime)
                {
                    body.Children.Add(Option("平滑光照", Camera.SmoothLighting, on =>
                    {
                        owner.view = Camera with { SmoothLighting = on };
                        if (Camera.ThreeD) owner.Schedule();
                    }));
                    body.Children.Add(Option("方向阴影", Camera.DirectionalShadows, on =>
                    {
                        owner.view = Camera with { DirectionalShadows = on };
                        if (Camera.ThreeD) owner.Schedule();
                    }));
                }
                body.Children.Add(Option("标记与出生点", showPins, on => { showPins = on; DrawMarkers(); }));
                body.Children.Add(Option("区块网格", gridLines.Enabled, on => { gridLines.Enabled = on; DrawMarkers(); }));
                if (!source.IsSlime)
                {
                    body.Children.Add(Option("结构名称", showStructures, on => { showStructures = on; DrawMarkers(); }));
                    body.Children.Add(Option("群系名称", showBiomes, on => { showBiomes = on; DrawMarkers(); }));
                    body.Children.Add(Option("群系边界", Camera.BiomeBorders, on =>
                    {
                        owner.view = Camera with { BiomeBorders = on };
                        owner.Schedule();
                    }));
                    if (source.Seed.HasValue)
                        body.Children.Add(Identify(Option("史莱姆区块（主世界）", Camera.SlimeOverlay, on =>
                        {
                            owner.view = Camera with { SlimeOverlay = on };
                            owner.Schedule();
                        }), "SlimeOverlay"));
                    if (source.CanOverlaySeed)
                    {
                        var label = Hint($"预测层不透明度   {Camera.OverlayOpacity:P0}");
                        var opacity = Identify(new Slider { Minimum = 0, Maximum = 100, Value = Camera.OverlayOpacity * 100,
                            TickFrequency = 1, IsSnapToTickEnabled = true }, "OverlayOpacity");
                        AutomationProperties.SetName(opacity, "预测层不透明度");
                        opacity.ValueChanged += (_, _) =>
                        {
                            owner.view = Camera with { OverlayOpacity = opacity.Value / 100 };
                            label.Text = $"预测层不透明度   {Camera.OverlayOpacity:P0}";
                            if (Camera.SeedOverlay && !Camera.ThreeD) owner.Schedule(debounce: true);
                        };
                        body.Children.AddRange([label, opacity]);
                    }
                }
                body.Children.Add(Hint("标注仅在 2D 地图上显示。"));
            }

            private void Travel()
            {
                TextBox Input(string label, string text)
                {
                    var field = Identify(Edit(label, text), "Travel" + label);
                    field.MaxLength = 9;
                    AutomationProperties.SetName(field, label);
                    body.Children.Add(Leading(Text(label, 13, true), field, 8));
                    return field;
                }
                var x = Input("X", Math.Floor(Camera.X).ToString());
                var z = Input("Z", Math.Floor(Camera.Z).ToString());
                var y = source.IsSlime ? null : Input("Y", Camera.Slice?.ToString() ?? "");
                var heightNote = Hint("");
                if (y != null)
                {
                    refresh = () =>
                    {
                        var range = source.Height(Camera.Dimension);
                        heightNote.Text = $"Y 范围 {range.Min} 到 {range.Max}，留空保留当前切片。";
                    };
                    refresh();
                    body.Children.Add(heightNote);
                }
                void Go()
                {
                    if (!int.TryParse(x.Text, out int bx) || !int.TryParse(z.Text, out int bz) || !InRange(bx, bz))
                    { title.Text = "请检查 X 和 Z"; return; }
                    int? slice = Camera.Slice;
                    string? typedY = y?.Text;
                    if (!string.IsNullOrWhiteSpace(typedY))
                    {
                        var range = source.Height(Camera.Dimension);
                        if (!int.TryParse(typedY, out int by) || by < range.Min || by > range.Max)
                        { title.Text = "请检查高度范围"; return; }
                        slice = by;
                    }
                    Jump(bx, bz, slice, Camera.Dimension);
                }
                foreach (var field in new[] { x, z, y }.OfType<TextBox>())
                    host.Enter(field, () => { Go(); return Task.CompletedTask; });
                body.Children.Add(Identify(host.Btn("前往", Go, true), "TravelGo"));
                body.Children.Add(host.AsyncBtn("复制坐标", () => host.Copy($"{Math.Floor(Camera.X)} {Camera.Slice?.ToString() ?? "~"} {Math.Floor(Camera.Z)}")));
                foreach (var point in source.Locations)
                    body.Children.Add(Small($"{point.Label} · {point.X}, {point.Z}", () => Jump(point.X, point.Z, null, point.Dimension)));
            }

            private async Task LoadPins(WorldPin? point = null, bool remove = false)
            {
                var version = ++pinRead;
                var value = await Task.Run(() =>
                {
                    if (point != null) store.Save(point, remove);
                    return store.Load(sourceKey);
                });
                if (!Current || pinRead != version) return;
                pins = value;
                DrawMarkers();
                if (Open == "标记") refresh?.Invoke();
            }

            private void Bookmarks()
            {
                var current = Camera;
                int x = (int)Math.Floor(current.X), z = (int)Math.Floor(current.Z);
                int y = source.IsSlime ? 0 : current.Slice ?? source.Height(current.Dimension).Surface;
                var note = Identify(Edit("标记名称"), "PinName");
                note.MaxLength = 80;
                var add = Identify(host.AsyncBtn("收藏当前坐标", () => LoadPins(new(sourceKey, current.Dimension, x, y, z,
                    string.IsNullOrWhiteSpace(note.Text) ? "标记" : note.Text.Trim()))), "AddPin");
                var list = new ViewportList<WorldPin>(pin =>
                {
                    var range = source.Height(pin.Dimension);
                    var jump = Small(pin.Note, () => Jump(pin.X, pin.Z,
                        source.IsSlime ? null : Math.Clamp(pin.Y, range.Min, range.Max), pin.Dimension));
                    jump.HorizontalAlignment = HorizontalAlignment.Stretch;
                    jump.HorizontalContentAlignment = HorizontalAlignment.Left;
                    jump.Content = Stack(SingleLine(pin.Note, 13), SingleLine($"{pin.X}, {pin.Y}, {pin.Z}", 12));
                    jump.Height = 52;
                    var delete = host.Symbol("M5,5 L19,19 M5,19 L19,5", "删除标记", () => _ = host.Guard(() => LoadPins(pin, true)));
                    delete.Width = delete.Height = 28;
                    return Pair(jump, delete);
                }, 4);
                body.Children.AddRange([Hint(source.IsSlime ? $"X {x}   Z {z}" : $"X {x}   Y {y}   Z {z}"), note, add, list]);
                refresh = () => list.ItemsSource = pins.Where(p => InRange(p.X, p.Z) && Enum.IsDefined(p.Dimension)).Reverse().ToArray();
                refresh();
            }

            private static readonly IBrush StructureColor = Brush.Parse("#FFCF58"), PinColor = Brush.Parse("#75D6FF"),
                BiomeColor = Brush.Parse("#B3F19C"), MarkerInk = Brush.Parse("#C4131921");
            private readonly List<(StackPanel Row, Border Dot, TextBlock Label)> pool = [];

            private sealed class GridLines : Control
            {
                private static readonly Pen Line = new(Brush.Parse("#60FFFFFF"), 1);
                internal bool Enabled;
                internal WorldView Camera;

                public override void Render(DrawingContext context)
                {
                    base.Render(context);
                    double width = Bounds.Width, height = Bounds.Height;
                    double sx = Camera.Width * Camera.Scale, sz = Camera.Height * Camera.Scale;
                    if (sx <= 0 || sz <= 0 || width * 16 / sx < 5 || height * 16 / sz < 5) return;
                    double left = Camera.X - sx / 2, top = Camera.Z - sz / 2;
                    for (double x = Math.Ceiling(left / 16) * 16; x <= left + sx; x += 16)
                    {
                        double u = (x - left) / sx * width;
                        context.DrawLine(Line, new(u, 0), new(u, height));
                    }
                    for (double z = Math.Ceiling(top / 16) * 16; z <= top + sz; z += 16)
                    {
                        double v = (z - top) / sz * height;
                        context.DrawLine(Line, new(0, v), new(width, v));
                    }
                }
            }

            private void DrawMarkers()
            {
                var camera = Camera;
                var size = owner.stage.Bounds.Size;
                gridLines.IsVisible = gridLines.Enabled && !camera.ThreeD;
                gridLines.Camera = camera;
                if (gridLines.IsVisible) gridLines.InvalidateVisual();
                markers.IsVisible = !camera.ThreeD;
                if (camera.ThreeD || size.Width <= 0 || size.Height <= 0 || camera.Scale <= 0) return;
                int count = 0;
                void Place(int x, int z, string text, IBrush color)
                {
                    double left = (.5 + (x - camera.X) / (camera.Width * camera.Scale)) * size.Width;
                    double top = (.5 + (z - camera.Z) / (camera.Height * camera.Scale)) * size.Height;
                    if (left < 0 || top < 0 || left > size.Width || top > size.Height || count >= 128) return;
                    if (count == pool.Count)
                    {
                        var dot = new Border { Width = 11, Height = 11, CornerRadius = new(6),
                            BorderBrush = MarkerInk, BorderThickness = new(1.5), VerticalAlignment = VerticalAlignment.Center };
                        var label = SingleLine("", 12);
                        label.Foreground = Brushes.White;
                        label.MaxWidth = 148;
                        var badge = new Border { Child = label, Height = 22, Background = MarkerInk,
                            CornerRadius = new(5), Padding = new Thickness(5, 0) };
                        var row = Row(dot, badge);
                        row.Spacing = 3;
                        markers.Children.Add(row);
                        pool.Add((row, dot, label));
                    }
                    var item = pool[count++];
                    item.Row.IsVisible = true;
                    item.Dot.Background = color;
                    item.Label.Text = text;
                    Canvas.SetLeft(item.Row, left - 5.5);
                    Canvas.SetTop(item.Row, top - 11);
                }

                // Keep the number of visual nodes independent of the size of the pin file.
                // Seed and save positions take precedence over survey results.
                if (showPins)
                {
                    foreach (var point in source.Locations)
                        if (point.Dimension == camera.Dimension) Place(point.X, point.Z, point.Label, Brushes.White);
                    foreach (var pin in pins)
                    {
                        if (count >= 96) break;
                        if (pin.Dimension == camera.Dimension) Place(pin.X, pin.Z, pin.Note, PinColor);
                    }
                }
                if (results != null)
                {
                    foreach (var place in results.Places)
                    {
                        if (place.Dimension != camera.Dimension) continue;
                        if (Biome(place))
                        {
                            if (showBiomes) Place(place.X, place.Z, Name(place), BiomeColor);
                        }
                        else if (showStructures && !hiddenStructures.Contains(Name(place)))
                            Place(place.X, place.Z, Name(place), StructureColor);
                    }
                }
                for (int i = count; i < pool.Count; i++) pool[i].Row.IsVisible = false;
            }
        }
    }
}
