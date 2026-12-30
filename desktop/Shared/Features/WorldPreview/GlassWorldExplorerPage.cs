// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;
using PCLLF.WorldPreview.Core;
using PCLLF.WorldPreview.Core.Worker;
using PCLLF.WorldPreview.Wpf;
using Instance = PCL.ModMinecraft.McInstance;

namespace PCL;

internal sealed record WorldPreviewStyle(double CardRadius, double ControlRadius,
    Func<UIElement, Thickness, FrameworkElement> Card);

/// <summary>Shared full-page stage for a read-only save or an independent seed.</summary>
internal partial class GlassWorldExplorerPage : Grid, IDisposable
{
    readonly GlassPageResources theme;
    readonly WrapPanel header = new();
    readonly GlassVoxelStage stage;
    readonly bool compact;
    Grid scene => stage.Scene;
    readonly TextBlock title, status, probe, sourceNote;
    readonly TextBox seed = GlassDialogControls.TextBox("0");
    readonly ComboBox version, dimension;
    readonly WorldPreviewInstance? owner;
    readonly PreviewSelection? entry;
    readonly WorldSeedRequest? request;
    readonly Func<WorldSeedRequest, bool>? explore;
    readonly Action? close;
    readonly CancellationTokenSource lifetime = new();
    readonly WorldPinStore pinStore = new();
    readonly CheckBox overlay = GlassDialogControls.Check(LauncherText.Get("叠加未探索种子"), false);
    readonly List<WorldFeaturePin> found = [];
    readonly Button spawnButton;
    Button? exploreButton;
    TextBlock? versionChip;
    WorldMetadataInfo? metadata;
    WorldFeaturePin? player, spawn;
    WorldDimension playerDim, spawnDim;
    HybridMapViewport? map;
    SeedWorldSource? forecast;
    CompositeWorldTileSource? composite;
    WorldDimension Dim => dimension.SelectedIndex switch { 1 => WorldDimension.Nether, 2 => WorldDimension.End, _ => WorldDimension.Overworld };
    bool started, disposed, changing, usePackData, runLoader;
    int generation;
    string sourceKey = "";
    string GameRoot => stage.Configuration.GameRoot;
    string versionName = "";
    string? warning;

    internal GlassWorldExplorerPage(Instance owner, InstanceResourceEntry entry, Action close, Func<WorldSeedRequest, bool>? explore = null)
        : this(PreviewSettings.Select(owner, entry), close, explore: explore) { }

    internal GlassWorldExplorerPage(PreviewSelection? entry = null, Action? close = null,
        WorldSeedRequest? request = null, Func<WorldSeedRequest, bool>? explore = null, WorldPreviewStyle? style = null)
    {
        compact = style != null;
        stage = new GlassVoxelStage(style?.CardRadius ?? 14, style?.ControlRadius ?? 12,
            entry?.Configuration ?? request?.Configuration);
        owner = entry?.Instance ?? request?.Instance;
        this.close = close;
        this.entry = entry;
        this.request = request;
        this.explore = explore;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        theme = new(this);
        Margin = new Thickness(0, 10, 0, 14);
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        title = Label(entry?.Name ?? "种子探索器", compact ? 15 : 18);
        title.MaxWidth = 175;
        title.FontWeight = FontWeights.SemiBold;
        probe = Label(LauncherText.Get("移动鼠标查看方块和群系"), 12);
        status = Label(LauncherText.Get("正在读取…"), 12);
        sourceNote = Label("", 12);
        if (close != null) Add(header, Icon("M15,4 L7,12 L15,20", "返回存档列表", close));
        Add(header, title);
        if (entry != null)
        {
            versionChip = Label("", 12);
            versionChip.Opacity = .78;
            Add(header, versionChip);
        }
        var versions = SeedWorldSource.Versions.Concat(WorldGenRuntime.Versions).Distinct()
            .OrderByDescending(s => Version.Parse(s)).ToList();
        if (request?.Version is { Length: > 0 } v && !versions.Contains(v)) versions.Insert(0, v);
        version = Picker("Java 版本", compact ? 106 : 114, versions);
        version.SelectedItem = SeedWorldSource.Versions[0];
        if (entry == null)
        {
            seed.Width = compact ? 150 : 182;
            if (compact) header.SizeChanged += (_, args) =>
            {
                double width = Math.Clamp(args.NewSize.Width - 448, 115, 182);
                if (Math.Abs(seed.Width - width) >= 1) seed.Width = width;
            };
            seed.MaxLength = 256;
            seed.Text = request?.Seed.ToString() ?? "0";
            AutomationProperties.SetName(seed, LauncherText.Get("世界种子"));
            seed.ToolTip = "数字或文本种子，按 Enter 生成";
            seed.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Generate(); } };
            Add(header, seed);
            Add(header, version);
            if (request?.Version is { Length: > 0 } preferred) version.SelectedItem = preferred;
            var run = Command("生成", () => Generate());
            run.Style = theme.Style("GlassPresentationAccentButton");
            Add(header, run);
        }
        dimension = Picker("维度", 103, ["主世界", "下界", "末地"]);
        Add(header, dimension);
        spawnButton = Icon("M3,11 L12,3 L21,11 M5,10 V21 H10 V15 H14 V21 H19 V10", "世界出生点", GoSpawn);
        Add(header, spawnButton);
        if (entry != null)
        {
            overlay.IsEnabled = false;
            overlay.Click += (_, _) => ToggleOverlay();
            Add(header, overlay);
            exploreButton = Command("种子探索器", Explore);
            exploreButton.IsEnabled = false;
            exploreButton.ToolTip = LauncherText.Get("用此种子打开探索器");
            Add(header, exploreButton);
            Add(header, Icon("M20,4 V10 H14 M19.5,10 A7,7 0 1 0 20,15", "刷新存档", () => ReadSave(true)));
        }
        var bar = style?.Card(header, new Thickness(12, 8, 12, 8)) ?? Plate(header, new Thickness(9, 6, 9, 6));
        bar.Margin = new(0, 0, 0, compact ? 15 : 10);
        Children.Add(bar);
        var body = style?.Card(stage, new Thickness(0)) ?? Plate(stage, new Thickness(0));
        SetRow(body, 1);
        Children.Add(body);
        stage.SizeChanged += (_, e) => FitHud(e.NewSize);
        BuildHud();
        dimension.SelectionChanged += (_, _) => { if (!changing) ResetPosition(); };
        Loaded += (_, _) =>
        {
            if (started || disposed) return;
            started = true;
            if (entry == null)
            {
                AddInstalledVersions();
                Generate();
            }
            else ReadSave(false);
        };
    }

    async void AddInstalledVersions()
    {
        var token = lifetime.Token;
        var original = version.SelectedItem;
        string? instanceName = owner?.Name ?? stage.Configuration.SelectedInstanceName;
        try
        {
            var local = await Task.Run(() =>
            {
                if (string.IsNullOrEmpty(GameRoot)) return Array.Empty<string>();
                string folder = Path.Combine(GameRoot, "versions");
                if (!Directory.Exists(folder)) return Array.Empty<string>();
                return Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>()
                    .Where(s => Version.TryParse(s, out _) && File.Exists(Path.Combine(folder, s, s + ".jar")))
                    .OrderByDescending(s => Version.Parse(s)).ToArray();
            }, token);
            if (disposed || local.Length == 0) return;
            var selected = version.SelectedItem;
            version.ItemsSource = local.Concat(version.Items.Cast<string>()).Distinct().ToArray();
            string? installed = local.Contains(instanceName) ? instanceName : local.FirstOrDefault(s => Version.TryParse(s, out var value) && value >= new Version(1, 20));
            bool preferLocal = request == null && generation == 1 && installed != null && Equals(original, selected) &&
                !version.IsDropDownOpen && !seed.IsKeyboardFocusWithin && !Equals(selected, installed);
            version.SelectedItem = preferLocal ? installed : selected;
            if (preferLocal) Generate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { }
    }
    void ChooseDim(WorldDimension dim)
    {
        changing = true;
        dimension.SelectedIndex = dim switch { WorldDimension.Nether => 1, WorldDimension.End => 2, _ => 0 };
        changing = false;
    }
    async void ReadSave(bool refresh)
    {
        int id = ++generation;
        try
        {
            string folder = entry!.FullPath;
            var token = lifetime.Token;
            var data = await Task.Run(() => entry.ReadSave(token), token);
            if (disposed || generation != id) return;
            metadata = data;
            versionName = data?.VersionName ?? "";
            if (versionChip != null) versionChip.Text = versionName;
            title.Text = data?.Name ?? entry.Name ?? "存档地图";
            title.ToolTip = title.Text + " · " + versionName;
            playerDim = (WorldDimension)PreviewSelection.Dimension(data?.PlayerDimension);
            spawnDim = (WorldDimension)PreviewSelection.Dimension(data?.SpawnDimension);
            player = data?.PlayerX is int x && data.PlayerZ is int z ? new(x, z, "玩家", -1) : null;
            spawn = data?.SpawnX is int sx && data.SpawnZ is int sz ? new(sx, sz, "出生点") : null;
            var save = new SaveWorldSource(folder, player, spawn, playerDim, data?.DataVersion is < 2844, null, spawnDim);
            overlay.IsEnabled = data?.Seed != null;
            exploreButton!.IsEnabled = overlay.IsEnabled && explore != null;
            forecast = data?.Seed is long value ? new(value, SeedWorldSource.ResolveVersion(versionName)) : null;
            composite = forecast == null ? null : new(save, forecast) { Overlay = overlay.IsChecked == true, Opacity = overlayDensity };
            if (!refresh) ChooseDim(player != null ? playerDim : spawnDim);
            SetMap((IWorldTileSource?)composite ?? save, refresh);
        }
        catch (Exception e) { if (!disposed && id == generation) Fail(e); }
    }
    void Explore()
    {
        if (disposed || entry == null || explore == null || close == null || exploreButton?.IsEnabled != true) return;
        exploreButton.IsEnabled = false;
        bool opened = false;
        try
        {
            opened = entry.TryExplore(metadata, explore, () => { if (!disposed) close(); });
            if (!opened && !disposed)
                status.Text = LauncherText.Get("无法打开种子探索器，请检查页面是否已隐藏。");
        }
        catch (Exception ex) { Fail(ex); }
        finally { if (!opened && !disposed) exploreButton.IsEnabled = true; }
    }
    void ToggleOverlay()
    {
        if (map == null || composite == null) return;
        composite.Overlay = overlay.IsChecked == true;
        UpdateNote();
        map.Refresh();
    }
    async void Generate(bool preserve = false)
    {
        if (disposed || version.SelectedItem is not string selected) return;
        int id = ++generation;
        if (runLoader && request?.Version != selected) runLoader = false;
        var typed = seed.Text.Trim();
        if (typed.Length == 0) seed.Text = typed = Random.Shared.NextInt64().ToString();
        var generator = new SeedWorldSource(SeedWorldSource.ParseSeed(typed), SeedWorldSource.ResolveVersion(selected));
        status.Text = LauncherText.Get("正在计算出生点…");
        try
        {
            bool fromSave = request != null && generator.Seed == request.Seed &&
                selected == (string.IsNullOrEmpty(request.Version) ? SeedWorldSource.Versions[0] : request.Version);
            var origin = fromSave && request!.SpawnX is int sx && request.SpawnZ is int sz
                ? new WorldFeaturePin(sx, sz, "出生点") : await Task.Run(generator.Spawn, lifetime.Token);
            if (disposed || id != generation) { generator.Dispose(); return; }
            versionName = selected;
            forecast = generator;
            spawn = origin;
            spawnDim = fromSave && request!.SaveFolder != null ? (WorldDimension)request.Dimension : WorldDimension.Overworld;
            if (!preserve && fromSave) ChooseDim((WorldDimension)request!.Dimension);
            SetMap(generator, preserve);
            if (fromSave && request!.FocusX is int bx && request.FocusZ is int bz) map?.Navigate(Dim, bx, bz, map.Limits.Surface);
        }
        catch (Exception ex)
        {
            generator.Dispose();
            if (!disposed && id == generation) Fail(ex);
        }
    }
    void SetMap(IWorldTileSource source, bool preserve)
    {
        search?.Cancel();
        found.Clear();
        var last = map;
        var runtime = new LauncherWorldApplication(owner, GameRoot, versionName, forecast?.Seed ?? 0, usePackData, request, runLoader);
        map = new(source, runtime.Assets, entry == null ? runtime.WorkerAsync : null, forceCpu: stage.ForceCpu) { Animations = MotionPreferences.AllowsAnimation };
        WindowActivity.Watch(map, map.SetSleeping);
        scene.Children.Clear();
        stage.Bind(map);
        scene.Children.Add(map);
        sourceKey = WorldPinStore.SourceKey(source is SeedWorldSource ? source.SourceId + "/" + versionName : source.SourceId);
        map.Status += message => { status.Text = message; status.ToolTip = message; };
        map.Coordinates += message => { probe.Text = message; probe.ToolTip = message; };
        map.CameraChanged += CameraChanged;
        map.SelectionChanged += ShowSelection;
        map.SliceRequested += y => slice.Value = y;
        if (preserve && last != null)
        {
            map.Navigate(Dim, last.X, last.Z, last.Slice, last.Scale);
            map.SelectMode(last.Mode);
            map.ResetHeading(last.Heading);
        }
        else ResetPosition();
        last?.Dispose();
        spawnButton.IsEnabled = spawn != null;
        UpdateNote();
        ApplyDisplay();
        ShowSelection();
        LoadBookmarks();
        LoadBiomes();
        map.Focus();
    }
    void UpdateNote()
    {
        warning = null;
        if (forecast != null && (entry == null || composite?.Overlay == true))
        {
            string approx = forecast.TargetVersion == versionName ? "" : " · 对齐 " + forecast.VersionLabel;
            warning = (entry != null ? "未探索区域预测" : "种子预测") + (forecast.Experimental ? "（实验）" : "") + approx;
        }
        sourceNote.Text = runLoader ? "模组预览 · 预测仅供参考" :
            usePackData ? "数据包预览 · 群系与结构仅供参考" : warning ?? ("只读存档  " + versionName);
        sourceNote.ToolTip = sourceNote.Text;
    }
    void GoSpawn()
    {
        if (spawn is not { } origin || map == null) return;
        if (Dim != spawnDim) { ChooseDim(spawnDim); ResetPosition(); }
        map.FlyTo(origin.X, origin.Z, Math.Min(1, map.Scale));
        map.Focus();
    }
    void ResetPosition()
    {
        if (map == null) return;
        var point = player != null && Dim == playerDim ? player : Dim == spawnDim ? spawn : null;
        var range = map.Save?.Height(Dim) ?? WorldHeight.For(Dim, forecast?.LegacyHeight == true);
        map.SetSelection(null);
        map.ResetOrbit();
        map.Navigate(Dim, point?.X ?? 0, point?.Z ?? 0, range.Surface,
            map.Mode is WorldCameraMode.ThreeD or WorldCameraMode.Free ? .35 : entry == null ? 4 : .6);
        search?.Cancel();
        found.Clear();
        if (openPanel != null) RefreshDrawer();
        map.Focus();
    }
    void Fail(Exception ex)
    {
        if (disposed || ex is OperationCanceledException) return;
        status.Text = ex.GetBaseException().Message;
        status.ToolTip = status.Text;
    }
    internal void PaletteChanged() { theme.ApplyPalette(); stage.Refresh(); }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        generation++;
        lifetime.Cancel(); lifetime.Dispose();
        search?.Cancel(); search?.Dispose();
        stage.Dispose();
        drawerMotion?.Dispose();
        map = null;
        forecast = null;
        composite = null;
        metadata = null;
        found.Clear();
        scene.Children.Clear();
    }
}
