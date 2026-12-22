// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Wpf;

namespace PCL;

internal partial class GlassWorldExplorerPage
{
    readonly HashSet<int> structureTypes = [5, 8, 9, 10, 13, 18, 19, 20, 24];
    IReadOnlyList<WorldPin> bookmarks = [];
    IReadOnlyList<string> biomes = [];
    CancellationTokenSource? search;
    string? highlight;
    bool slime, borders, gridLines, biomeLabels, watermark, shading = true, smoothLighting = true;
    double overlayDensity = .65;
    static readonly Dictionary<string, string> biomeText = new(StringComparer.Ordinal)
    {
        ["plains"] = "平原",
        ["sunflower_plains"] = "向日葵平原",
        ["forest"] = "森林",
        ["flower_forest"] = "繁花森林",
        ["desert"] = "沙漠",
        ["badlands"] = "恶地",
        ["wooded_badlands"] = "疏林恶地",
        ["eroded_badlands"] = "风蚀恶地",
        ["savanna"] = "热带草原",
        ["savanna_plateau"] = "热带高原",
        ["jungle"] = "丛林",
        ["bamboo_jungle"] = "竹林",
        ["sparse_jungle"] = "稀疏的丛林",
        ["swamp"] = "沼泽",
        ["mangrove_swamp"] = "红树林沼泽",
        ["taiga"] = "针叶林",
        ["snowy_taiga"] = "积雪的针叶林",
        ["snowy_plains"] = "积雪的平原",
        ["cherry_grove"] = "樱花树林",
        ["grove"] = "雪林",
        ["pale_garden"] = "苍白之园",
        ["dark_forest"] = "黑森林",
        ["birch_forest"] = "桦木森林",
        ["old_growth_birch_forest"] = "原始桦木森林",
        ["meadow"] = "草甸",
        ["mushroom_fields"] = "蘑菇岛",
        ["ocean"] = "海洋",
        ["deep_ocean"] = "深海",
        ["river"] = "河流",
        ["frozen_river"] = "冻河",
        ["beach"] = "沙滩",
        ["snowy_beach"] = "积雪的沙滩",
        ["warm_ocean"] = "暖水海洋",
        ["lukewarm_ocean"] = "温水海洋",
        ["cold_ocean"] = "冷水海洋",
        ["frozen_ocean"] = "冻洋",
        ["ice_spikes"] = "冰刺之地",
        ["stony_peaks"] = "裸岩山峰",
        ["frozen_peaks"] = "冰封山峰",
        ["jagged_peaks"] = "尖峭山峰",
        ["snowy_slopes"] = "积雪的山坡",
        ["dripstone_caves"] = "溶洞",
        ["lush_caves"] = "繁茂洞穴",
        ["deep_dark"] = "深暗之域",
        ["sulfur_caves"] = "硫磺洞穴",
        ["nether_wastes"] = "下界荒地",
        ["crimson_forest"] = "绯红森林",
        ["warped_forest"] = "诡异森林",
        ["basalt_deltas"] = "玄武岩三角洲",
        ["soul_sand_valley"] = "灵魂沙峡谷",
        ["the_end"] = "末地",
        ["end_highlands"] = "末地高地",
        ["end_midlands"] = "末地内陆",
        ["end_barrens"] = "末地荒地",
        ["small_end_islands"] = "末地小型岛屿"
    };
    static string Translated(string id) => biomeText.GetValueOrDefault(id, id.Replace('_', ' '));
    void BuildDrawer()
    {
        drawerTitle = Label("", 16);
        drawerTitle.FontWeight = FontWeights.SemiBold;
        var close = Icon("M5,5 L19,19 M5,19 L19,5", "收起工具", CloseDrawer, 30);
        DockPanel.SetDock(close, Dock.Right);
        var heading = new DockPanel { Margin = new(3, 0, 0, 7), Children = { close, drawerTitle } };
        DockPanel.SetDock(heading, Dock.Top);
        panel = new StackPanel { Margin = new(3, 0, 8, 4) };
        drawerScroll = GlassDialogControls.Scroll();
        drawerScroll.Content = panel;
        var body = new DockPanel { Children = { heading, drawerScroll } };
        drawer = Float(body, HorizontalAlignment.Left, VerticalAlignment.Stretch, new(64, 11, 0, 11), 12);
        drawer.Visibility = Visibility.Collapsed;
        var translate = new TranslateTransform();
        drawer.RenderTransform = translate;
        drawerMotion = new SpringMotion(this, 0, value =>
        {
            double k = Math.Clamp(value, 0, 1);
            drawer.Opacity = k;
            if (classic) translate.Y = -16 * (1 - k);
            else translate.X = -14 * (1 - k);
            if (openPanel == null && k <= MotionTokens.VisibilityThreshold) drawer.Visibility = Visibility.Collapsed;
        }, MotionTokens.Reveal);
    }
    void ToggleDrawer(string name)
    {
        if (map == null) return;
        if (name == openPanel) { CloseDrawer(); return; }
        search?.Cancel();
        openPanel = name;
        FitHud(stage.RenderSize);
        drawer.Visibility = Visibility.Visible;
        drawer.IsHitTestVisible = true;
        foreach (var button in rail)
        {
            if ((string)button.ToolTip == name) button.SetResourceReference(Control.BackgroundProperty, "GlassPresentationSelected");
            else button.Background = Brushes.Transparent;
        }
        RefreshDrawer();
        drawerMotion!.Retarget(1, !MotionPreferences.AllowsAnimation);
    }
    void CloseDrawer()
    {
        openPanel = null;
        FitHud(stage.RenderSize);
        search?.Cancel();
        foreach (var button in rail) button.Background = Brushes.Transparent;
        drawer.IsHitTestVisible = false;
        drawerMotion!.Retarget(0, !MotionPreferences.AllowsAnimation);
        map?.Focus();
    }
    void RefreshDrawer()
    {
        if (map == null || openPanel == null) return;
        panel.Children.Clear();
        drawerScroll.ScrollToHome();
        drawerTitle.Text = openPanel;
        switch (openPanel)
        {
            case "群系": Biomes(); break;
            case "结构": Structures(); break;
            case "查找": Search(); break;
            case "标记": Pins(); break;
            case "收藏": Bookmark(); break;
            case "显示": Display(); break;
            case "高度": Coordinates(true); break;
            case "前往": Coordinates(false); break;
        }
    }
    void Row(FrameworkElement child)
    {
        child.Margin = new(0, 3, 0, 5);
        panel.Children.Add(child);
    }
    void Note(string text)
    {
        var note = theme.Note(text, 12);
        note.TextWrapping = TextWrapping.Wrap;
        Row(note);
    }
    void Option(string text, bool value, Action<bool> setter)
    {
        var check = GlassDialogControls.Check(text, value);
        check.Click += (_, _) => { setter(check.IsChecked == true); ApplyDisplay(); };
        Row(check);
    }
    void ApplyDisplay()
    {
        if (map == null) return;
        map.GridLines = gridLines;
        map.BiomeLabels = biomeLabels;
        map.SetFilters(structureTypes, slime, borders, highlight == null ? 0 : BiomeKey.Of(highlight));
        map.SetLighting(shading, smoothLighting);
    }
    void Display()
    {
        Option("自动切换 2D / 3D", map!.Mode == WorldCameraMode.Auto, on => map.SelectMode(on ? WorldCameraMode.Auto : map.Is3D ? WorldCameraMode.ThreeD : WorldCameraMode.Plan));
        Option(LauncherText.Get("平滑光照"), smoothLighting, value => smoothLighting = value);
        Option(LauncherText.Get("方向阴影"), shading, value => shading = value);
        Option(LauncherText.Get("群系名称"), biomeLabels, value => biomeLabels = value);
        Option(LauncherText.Get("群系边界"), borders, value => borders = value);
        Option(LauncherText.Get("区块网格"), gridLines, value => gridLines = value);
        if (forecast != null) Option(LauncherText.Get("史莱姆区块（主世界）"), slime, value => slime = value);
        if (composite != null)
        {
            var label = Label($"预测层不透明度   {overlayDensity:P0}", 13); Row(label);
            var density = new TrackDragSlider { Style = theme.Style("GlassPresentationSlider"), Minimum = 0, Maximum = 100, Value = overlayDensity * 100 };
            density.ValueChanged += (_, e) =>
            {
                if (composite == null || map == null) return;
                overlayDensity = composite.Opacity = e.NewValue / 100;
                label.Text = $"预测层不透明度   {overlayDensity:P0}";
                if (composite.Overlay) map.Refresh(false);
            };
            Row(density);
        }
        Option(LauncherText.Get("截图附带种子和坐标"), watermark, value => watermark = value);
        if (entry == null && owner != null)
        {
            Option("加载存档与实例的世界生成数据（实验）", usePackData, value =>
            {
                usePackData = value;
                Generate(preserve: true);
            });
            Note("进入 3D 后会读取已启用的数据包和模组内的数据文件。依赖模组代码的自定义生成器可能无法还原。");
            if (request?.Version == versionName)
            {
                var loader = GlassDialogControls.Check(LauncherText.Get("运行实例模组（实验）"), runLoader);
                loader.Click += (_, _) =>
                {
                    bool enabled = loader.IsChecked == true;
                    if (enabled && AgentUi.MyMsgBox($"使用「{owner.Name}」的加载器和模组生成 3D 地形。\n" +
                        "这将运行第三方模组代码。临时世界与存档分开，但模组仍可使用你当前账户的文件和网络权限。仅在信任此实例时继续。\n" +
                        "适用于 Fabric 或使用 FML 10 及以上的 NeoForge 实例，关闭预览后失效。",
                        "运行实例模组？", "仅本次使用", "取消", IsWarn: true) != 1)
                    {
                        loader.IsChecked = false; return;
                    }
                    runLoader = enabled; Generate(preserve: true);
                };
                Row(loader);
            }
        }
        Note("左键平移，滚轮缩放，右键旋转。自由飞行时左键环绕、右键平移，WASD 移动，Q/E 升降，Shift 加速。");
    }
    async void LoadBiomes()
    {
        var current = map;
        var generator = forecast;
        try
        {
            var token = lifetime.Token;
            var names = generator == null ? biomeText.Keys.ToArray() : await Task.Run(() => generator.BiomeNames(token), token);
            if (disposed || current != map || current == null) return;
            biomes = names;
            current.BiomeLegend = names.Distinct().GroupBy(BiomeKey.Of).ToDictionary(g => g.Key, g => Translated(g.First()));
            if (openPanel is "群系" or "查找") RefreshDrawer();
        }
        catch (Exception ex) { if (current == map) Fail(ex); }
    }
    void Biomes()
    {
        var input = GlassDialogControls.TextBox();
        Row(GlassDialogControls.WithPlaceholder(input, LauncherText.Get("搜索名称或群系 ID")));
        var clear = Command("取消高亮", () => { highlight = null; ApplyDisplay(); });
        Row(clear);
        var list = new StackPanel();
        Row(list);
        void Filter()
        {
            list.Children.Clear();
            string value = input.Text.Trim();
            foreach (var id in biomes.Where(id => id.Contains(value, StringComparison.OrdinalIgnoreCase) || Translated(id).Contains(value)))
            {
                var row = new DockPanel();
                if (forecast != null)
                {
                    var find = Chip("最近", () => Find(id, 0));
                    DockPanel.SetDock(find, Dock.Right); row.Children.Add(find);
                }
                var show = Chip(Translated(id), () =>
                {
                    highlight = id;
                    if (map?.Is3D == true) map.SelectMode(WorldCameraMode.Plan);
                    ApplyDisplay();
                    clear.Content = "取消高亮 · " + Translated(id);
                });
                show.HorizontalContentAlignment = HorizontalAlignment.Left;
                show.ToolTip = id;
                row.Children.Add(show);
                list.Children.Add(row);
            }
        }
        input.TextChanged += (_, _) => Filter();
        Filter();
    }
    static int[] Types(WorldDimension dim) => Enumerable.Range(1, SeedWorldSource.Structures.Length - 1)
        .Where(i => SeedWorldSource.InDimension(i, dim)).ToArray();
    void EnsureProjection()
    {
        if (composite != null && !composite.Overlay) { overlay.IsChecked = true; ToggleOverlay(); }
    }
    void Structures()
    {
        if (forecast == null) { Note("存档未记录世界种子，无法预测结构。"); return; }
        Note("标记为种子预测的候选位置，可能与已建造或修改过的世界不同。");
        var presets = new WrapPanel();
        void Preset(int[] items)
        {
            EnsureProjection();
            structureTypes.Clear(); structureTypes.UnionWith(items);
            ApplyDisplay(); RefreshDrawer();
        }
        presets.Children.Add(Chip("默认", () => Preset([5, 8, 9, 10, 13, 18, 19, 20, 24])));
        presets.Children.Add(Chip("全部", () => Preset(Enumerable.Range(1, 25).ToArray())));
        presets.Children.Add(Chip("清空", () => Preset([])));
        Row(presets);
        foreach (int i in Types(Dim))
        {
            var check = GlassDialogControls.Check(SeedWorldSource.Structures[i], structureTypes.Contains(i));
            check.Click += (_, _) =>
            {
                EnsureProjection();
                if (check.IsChecked == true) structureTypes.Add(i); else structureTypes.Remove(i);
                ApplyDisplay();
            };
            var find = Chip("最近", () => Find(null, i));
            DockPanel.SetDock(find, Dock.Right);
            Row(new DockPanel { Children = { find, check } });
        }
    }
    void Search()
    {
        if (forecast == null) { Note("未找到种子，只能查看已生成的区块。"); return; }
        Note(map!.Selection != null ? LauncherText.Get("从选中位置开始查找") : LauncherText.Get("从视野中心开始查找"));
        var types = Types(Dim);
        var structure = Picker("结构", double.NaN, types.Select(i => SeedWorldSource.Structures[i]));
        Row(structure);
        Row(Command("查找附近的结构", () => { if (structure.SelectedIndex >= 0) Find(null, types[structure.SelectedIndex]); }));
        var biome = Picker("群系", double.NaN, biomes.Select(Translated));
        Row(biome);
        Row(Command("按当前高度查找群系", () => { if (biome.SelectedIndex >= 0) Find(biomes[biome.SelectedIndex], 0); }));
        foreach (var pin in found) Row(Command($"{pin.Label}   {pin.X}, {pin.Z}", () => Travel(pin.X, null, pin.Z, pin.Label)));
    }
    async void Find(string? biome, int type)
    {
        var generator = forecast;
        if (generator == null || map == null) return;
        EnsureProjection();
        search?.Cancel(); search?.Dispose();
        search = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = search.Token;
        var dim = Dim;
        int x = map.Selection?.X ?? map.X, z = map.Selection?.Z ?? map.Z;
        drawerTitle.Text = LauncherText.Get("正在查找…");
        try
        {
            var result = biome == null ? await generator.FindStructureAsync(dim, x, z, type, token)
                : await generator.FindBiomeAsync(dim, x, z, map.Slice, biome, token);
            if (token.IsCancellationRequested || dim != Dim || generator != forecast) return;
            if (result is not { } pin) { drawerTitle.Text = LauncherText.Get("附近未找到匹配项"); return; }
            if (biome != null) pin = pin with { Label = Translated(biome) };
            found.RemoveAll(p => p.Type == pin.Type && p.X == pin.X && p.Z == pin.Z);
            found.Insert(0, pin);
            if (found.Count > 8) found.RemoveAt(found.Count - 1);
            if (type > 0) structureTypes.Add(type);
            ApplyDisplay();
            Travel(pin.X, null, pin.Z, pin.Label);
        }
        catch (Exception ex) { if (!token.IsCancellationRequested) { drawerTitle.Text = LauncherText.Get("查找失败"); Fail(ex); } }
    }
    void Travel(int x, int? y, int z, string label)
    {
        if (map == null) return;
        CloseDrawer();
        if (y != null) slice.Value = y.Value;
        if (y.HasValue) map.SetSelection(new(x, y.Value, z, label));
        else map.SelectSurface(x, z, label);
        map.FlyTo(x, z, Math.Min(map.Scale, .9));
    }
    void Coordinates(bool onlyY)
    {
        if (map == null) return;
        TextBox Input(string name, int value)
        {
            Row(Label(name, 12)); var text = GlassDialogControls.TextBox(value.ToString());
            AutomationProperties.SetName(text, name); Row(text); return text;
        }
        var x = onlyY ? null : Input("X", map.X);
        var z = onlyY ? null : Input("Z", map.Z);
        var y = Input($"Y（{map.Limits.Min} 到 {map.Limits.Max}）", map.Slice);
        if (!onlyY) { y.Text = ""; y.ToolTip = LauncherText.Get("留空保留当前切片"); }
        void Commit()
        {
            int bx = 0, bz = 0, by = 0;
            if (map == null) return;
            if (!onlyY && (!int.TryParse(x!.Text, out bx) || !int.TryParse(z!.Text, out bz) ||
               Math.Abs((long)bx) > 29999984 || Math.Abs((long)bz) > 29999984)) { drawerTitle.Text = "X / Z 超出地图范围"; return; }
            if ((onlyY || y.Text.Length != 0) && (!int.TryParse(y.Text, out by) || by < map.Limits.Min || by > map.Limits.Max))
            {
                drawerTitle.Text = LauncherText.Get("请检查高度范围"); return;
            }
            if (onlyY) { slice.Value = by; CloseDrawer(); }
            else Travel(bx, y.Text.Length == 0 ? null : by, bz, "目标");
        }
        foreach (var field in new[] { x, y, z }) if (field != null) field.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        Row(Command(onlyY ? "确定" : "前往", Commit));
    }
    async void LoadBookmarks()
    {
        string id = sourceKey;
        try
        {
            var pins = await Task.Run(() => pinStore.Load(id));
            if (disposed || sourceKey != id) return;
            bookmarks = pins;
            map?.SetPins(pins);
            if (openPanel == "标记") RefreshDrawer();
        }
        catch (Exception e) { Fail(e); }
    }
    async void Store(WorldPin point, bool remove)
    {
        try
        {
            await Task.Run(() => pinStore.Save(point, remove));
            if (disposed) return;
            if (!remove) CloseDrawer();
            LoadBookmarks();
        }
        catch (Exception e) { Fail(e); }
    }
    void Bookmark()
    {
        if (map == null) return;
        var p = map.Selection ?? new MapSelection(map.X, map.GroundY, map.Z, "地图中心");
        Note($"X {p.X}   Y {p.Y}   Z {p.Z}");
        var note = GlassDialogControls.TextBox(p.Name); note.MaxLength = 80; Row(note);
        Row(Command("保存到本地", () => Store(new(sourceKey, Dim, p.X, p.Y, p.Z,
            string.IsNullOrWhiteSpace(note.Text) ? "标记" : note.Text.Trim()), false)));
    }
    void Pins()
    {
        Row(Command("收藏当前坐标", () => ToggleDrawer("收藏")));
        if (bookmarks.Count == 0) Note("点击地图选中位置，在这里保存备注和坐标。");
        foreach (var pin in bookmarks)
        {
            var go = Chip(pin.Note, () =>
            {
                if (Dim != pin.Dimension) { ChooseDim(pin.Dimension); ResetPosition(); }
                Travel(pin.X, null, pin.Z, pin.Note);
                map?.SetSelection(new(pin.X, pin.Y, pin.Z, pin.Note));
            });
            go.HorizontalContentAlignment = HorizontalAlignment.Left;
            go.ToolTip = $"{pin.Note} · {pin.Dimension} · {pin.X} {pin.Y} {pin.Z}";
            var remove = Chip("移除", () => Store(pin, true));
            DockPanel.SetDock(remove, Dock.Right);
            Row(new DockPanel { Children = { remove, go } });
            Note($"{pin.X}   {pin.Y}   {pin.Z}");
        }
    }
    void CopyPosition()
    {
        if (map?.Selection is not { } p) return;
        try { Clipboard.SetText($"/tp {p.X} {p.Y} {p.Z}"); picked.Text = LauncherText.Get("坐标已复制"); }
        catch (Exception e) { Fail(e); }
    }
    async void Capture()
    {
        if (map == null || scene.ActualWidth < 1) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG 图片|*.png", FileName = $"地图-{DateTime.Now:yyyyMMdd-HHmmss}.png" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || disposed || map == null) return;
        try
        {
            double scale = Math.Min(2, VisualTreeHelper.GetDpi(this).DpiScaleX);
            int width = (int)Math.Ceiling(scene.ActualWidth * scale), rows = (int)Math.Ceiling(scene.ActualHeight * scale);
            var bitmap = new RenderTargetBitmap(width, rows, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(scene);
            if (watermark)
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    var legend = new FormattedText($"Seed {forecast?.Seed.ToString() ?? "—"}    X {map.X}   Y {map.Slice}   Z {map.Z}",
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, Brushes.White, scale);
                    dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(10, scene.ActualHeight - 40, legend.Width + 20, 30), 6, 6);
                    dc.DrawText(legend, new Point(20, scene.ActualHeight - 35));
                }
                bitmap.Render(visual);
            }
            bitmap.Freeze();
            string path = dialog.FileName;
            await Task.Run(() =>
            {
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(path); encoder.Save(stream);
            });
            if (!disposed) status.Text = LauncherText.Get("截图已保存");
        }
        catch (Exception ex) { Fail(ex); }
    }
}
