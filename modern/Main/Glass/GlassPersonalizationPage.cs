// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>Edits launcher personalization settings for both shell layouts.</summary>
internal sealed class GlassPersonalizationPage : ContentControl, IDisposable {
    private readonly GlassPageResources _resources;
    private readonly List<Action> _readers = new();
    private readonly List<IDisposable> _lifetimes = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 10) };
    private bool _active, _syncing;
    internal ScrollViewer Scroll { get; }

    internal GlassPersonalizationPage(Action chooseWallpaper, Action clearWallpaper, Func<GlassWallpaperStatus> readWallpaper,
        Func<IReadOnlyList<Color>> readWallpaperColors) {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        Scroll = new ScrollViewer { Content = _sections, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SmoothScroll.SetIsEnabled(Scroll, true);
        Content = new ScrollEdgeFade(Scroll);

        BuildShellStyleChoice();
        var basic = GlassSettingRows.Group(_sections, LauncherText.Get("基础"));
        GlassSettingRows.Row(basic, LauncherText.Get("外观主题"), LauncherText.Get("启动器使用浅色或深色界面。"), Choice("UiLauncherColorMode", (0, "浅色"), (1, "深色")));
        var navigationPlacement = Choice(GlassNavigationPlacement.SettingKey, (0, "侧边栏"), (1, "顶部栏"));
        navigationPlacement.SelectionChanged += (_, _) => { if (_active && !_syncing) ApplyShellNow(); };
        GlassSettingRows.Row(basic, LauncherText.Get("主导航位置"), LauncherText.Get("选择新版工作台的主导航显示在左侧边栏或顶部栏。切换后立即生效。"), navigationPlacement);
        var navigationIntegration = Choice(GlassNavigationPlacement.IntegrationSettingKey,
            (GlassNavigationPlacement.Independent, "独立卡片"),
            (GlassNavigationPlacement.Integrated, "一体融合"),
            (GlassNavigationPlacement.IntegratedWithDivider, "融合并显示分隔线"));
        navigationIntegration.SelectionChanged += (_, _) => { if (_active && !_syncing) ApplyShellNow(); };
        GlassSettingRows.Row(basic, LauncherText.Get("顶部栏与主面板"),
            LauncherText.Get("一体融合会让顶部栏与主面板共用连续背景和圆角，可选细分隔线。浮动侧边栏、展开动画与账户卡片保持独立，避免破坏现有交互。"), navigationIntegration);
        GlassSettingRows.Row(basic, LauncherText.Get("跳过启动和关闭动画"), LauncherText.Get("启动时直接显示加载进度，退出时跳过关闭动画。经典界面也会跳过关闭动画。"),
            Toggle("UiSkipWindowAnimations"));
        GlassSettingRows.Row(basic, LauncherText.Get("面板不透明度"), LauncherText.Get("降低不透明度可更清楚地看到窗后的磨砂背景。文字和图标仍保持清晰。"),
            Valued(SliderEditor("UiPanelOpacity", 1000, value => $"{value / 10:0.#}%"), value => $"{value / 10:0.#}%"));
        // Apply immediately, including the unblurred panel contrast.
        var performance = Toggle(GlassShellIntegration.PerformanceModeKey);
        performance.Checked += (_, _) => ApplyShellNow();
        performance.Unchecked += (_, _) => ApplyShellNow();
        GlassSettingRows.Row(basic, LauncherText.Get("性能模式"), LauncherText.Get("启动时仅显示加载进度，跳过开场动画。关闭日常动效、面板模糊和音频可视化，暂停动态壁纸。"),
            performance);
        GlassSettingRows.Row(basic, LauncherText.Get("投影与地图预览强制使用 CPU"), LauncherText.Get("重新打开预览后生效。遇到显卡兼容问题时可开启，可能降低 3D 预览帧率。"),
            Toggle("UiPreviewForceCpu"));

        var ipv6Download = GlassSettingRows.Group(_sections, LauncherText.Get("IPv6 分片下载 · Beta"));
        GlassSettingRows.Row(ipv6Download, LauncherText.Get("优先使用公网 IPv6 分片"),
            LauncherText.Get("默认开启。只有每个分片绑定到不同的本机公网源地址，才会计为真正的多公网 IP 下载；仅多线程但源地址相同会明确显示为降级。"), Toggle(Ipv6SettingKeys.DownloadEnabled));
        GlassSettingRows.Row(ipv6Download, LauncherText.Get("分片数量"),
            LauncherText.Get("每个分片只重试失败的字节区间，不会重新下载整个文件。可用公网源地址少于分片数时，同一地址可能承担多个分片。"),
            Choice(Ipv6SettingKeys.DownloadShards, (2, "2 个"), (4, "4 个"), (8, "8 个"), (16, "16 个")));
        GlassSettingRows.Row(ipv6Download, LauncherText.Get("每连接超时"),
            LauncherText.Get("单个分片连接或读取超时后仅重试该分片。"),
            Choice(Ipv6SettingKeys.DownloadTimeout, (10, "10 秒"), (20, "20 秒"), (30, "30 秒"), (60, "60 秒"), (120, "120 秒")));
        GlassSettingRows.Row(ipv6Download, LauncherText.Get("强制使用 IPv6"),
            LauncherText.Get("开启且允许回退 IPv4 关闭时，没有可用公网 IPv6 会直接提示并停止，不会偷偷改用 IPv4。"), Toggle(Ipv6SettingKeys.DownloadForceIpv6));
        GlassSettingRows.Row(ipv6Download, LauncherText.Get("允许回退 IPv4"),
            LauncherText.Get("IPv6 不可用时尝试本机公网 IPv4。多数家庭网络没有可绑定的公网 IPv4，因此失败时会明确提示。手动源地址在“更多 → IPv6 网络 · Beta”中配置。"), Toggle(Ipv6SettingKeys.DownloadAllowIpv4Fallback));

        var wallpaper = GlassSettingRows.Group(_sections, LauncherText.Get("背景图片"));
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(wallpaper, "UiGlassWallpaperPath"));
        var wallpaperRow = new GlassWallpaperSettingRow(chooseWallpaper, clearWallpaper, readWallpaper) { Margin = new Thickness(0, 12, 0, 12) };
        wallpaper.Children.Add(wallpaperRow);
        var wallpaperOptions = new[] {
            GlassSettingRows.Row(wallpaper, LauncherText.Get("自适应方式"), LauncherText.Get("背景图片如何填充窗口。"), Choice("UiBackgroundSuit", (0, "自动"), (4, "平铺"), (1, "居中"),
                (3, "拉伸"), (5, "左上 (保持长宽比)"), (9, "左中 (保持长宽比)"), (7, "左下 (保持长宽比)"),
                (11, "中上 (保持长宽比)"), (2, "居中 (保持长宽比)"), (12, "中下 (保持长宽比)"),
                (6, "右上 (保持长宽比)"), (10, "右中 (保持长宽比)"), (8, "右下 (保持长宽比)"))),
            GlassSettingRows.Row(wallpaper, LauncherText.Get("背景图片不透明度"), LauncherText.Get("数值越低，背景图片越淡。"),
                Valued(SliderEditor("UiBackgroundOpacity", 1000, value => $"{value / 10:0.#}%"), value => $"{value / 10:0.#}%")),
            GlassSettingRows.Row(wallpaper, LauncherText.Get("背景模糊"), LauncherText.Get("模糊背景图片，让前景内容更易阅读。"),
                Valued(SliderEditor("UiBackgroundBlur", 40, value => $"{value * 2.5:0.#}%"), value => $"{value * 2.5:0.#}%"))
        };
        BuildSidebarPalette(readWallpaperColors, () => readWallpaper().CanClear);
        _readers.Add(() => {
            wallpaperRow.Refresh();
            var visibility = Visible(readWallpaper().CanClear);
            foreach (var row in wallpaperOptions) row.Visibility = visibility;
        });

        var music = GlassSettingRows.Group(_sections, LauncherText.Get("背景音乐"), out var musicTitle);
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(music, "UiMusicStart"));
        var policy = new ComboBox { Style = _resources.Style("GlassPresentationComboBox"),
            ItemsSource = new[] { LauncherText.Get("保持播放状态"), LauncherText.Get("游戏启动后播放，退出后暂停"), LauncherText.Get("游戏启动后暂停，退出后播放") } };
        policy.SelectionChanged += (_, _) => {
            if (!_active || _syncing || policy.SelectedIndex < 0) return;
            Settings.Set("UiMusicStart", policy.SelectedIndex == 1);
            Settings.Set("UiMusicStop", policy.SelectedIndex == 2);
        };
        _keys.Add("UiMusicStart");
        _keys.Add("UiMusicStop");
        _keys.Add("UiMusicRepeatOne");
        _readers.Add(() => policy.SelectedIndex = Settings.Get<bool>("UiMusicStop") ? 2 : Settings.Get<bool>("UiMusicStart") ? 1 : 0);
        var playback = new[] {
            GlassSettingRows.Row(music, LauncherText.Get("音量"), null, Valued(SliderEditor("UiMusicVolume", 1000, value => $"{value / 10:0.#}%"), value => $"{value / 10:0.#}%")),
            GlassSettingRows.Row(music, LauncherText.Get("随机播放"), LauncherText.Get("按随机顺序播放音乐文件夹中的曲目。"), Toggle("UiMusicRandom")),
            GlassSettingRows.Row(music, LauncherText.Get("随启动器自动播放"), LauncherText.Get("打开启动器时开始播放。"), Toggle("UiMusicAuto")),
            GlassSettingRows.Row(music, LauncherText.Get("游戏启动与退出"), LauncherText.Get("游戏运行期间背景音乐的行为。"), policy)
        };
        var visualizer = Toggle("UiMusicVisualizerEnabled");
        var style = Choice("UiMusicVisualizerStyle", (0, "柱状"), (1, "线式"));
        style.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = visualizer });
        string visualizerNote = LauncherText.Get("播放时在界面上显示随音乐跳动的波形。");
        var visualizerRow = GlassSettingRows.Row(music, LauncherText.Get("音频可视化"), visualizerNote, visualizer);
        GlassSettingRows.Row(music, LauncherText.Get("可视化样式"), null, style);
        // Performance mode switches the spectrum off and keeps it off: shown unchecked and locked (the setting is kept).
        _readers.Add(() => {
            bool on = PerformanceOn;
            visualizer.IsEnabled = !on;
            if (on) visualizer.IsChecked = false;
            visualizerRow.Description.Text = on ? LauncherText.Get("性能模式已开启，音频可视化不可用。") : visualizerNote;
        });
        var musicActions = new WrapPanel();
        musicActions.Children.Add(ActionButton(LauncherText.Get("打开文件夹"), LauncherAppearanceSettings.OpenMusic));
        musicActions.Children.Add(ActionButton(LauncherText.Get("刷新背景音乐"), LauncherAppearanceSettings.RefreshMusic));
        Button clear = ActionButton(LauncherText.Get("清空背景音乐"), LauncherAppearanceSettings.ClearMusic, GlassControls.Tone.Danger);
        musicActions.Children.Add(clear);
        foreach (Button action in musicActions.Children) action.Margin = new Thickness(0, 0, 8, 0);
        GlassSettingRows.Row(music, LauncherText.Get("音乐文件夹"), LauncherText.Get("把音乐文件放进 PCL 文件夹下的 Musics 文件夹即可播放。"), null).AddBelow(musicActions);
        _readers.Add(() => {
            int count = ModMusic.MusicCount;
            musicTitle.Text = count == 0 ? LauncherText.Get("背景音乐") : $"背景音乐（{count} 首）";
            foreach (var row in playback) row.Visibility = Visible(count > 0);
            clear.Visibility = Visible(count > 0);
        });

        BuildVisualizerPalette(readWallpaperColors);

        BuildHomepageSettings();
        Loaded += (_, _) => Refresh();
    }

    private static bool PerformanceOn => Settings.Get<bool>(GlassShellIntegration.PerformanceModeKey);

    // The workbench refreshes on a short timer; a performance-mode switch is applied at once instead.
    private void ApplyShellNow()
    {
        if (_active && !_syncing) ModMain.FrmMain?.RefreshGlassShell();
    }

    // 音频可视化配色: the rail's colour editor, colouring the spectrum (follow the wallpaper, the theme's colour, or one's own).
    private void BuildVisualizerPalette(Func<IReadOnlyList<Color>> readColors)
    {
        var section = new StackPanel();
        _sections.Children.Add(section);
        var rows = GlassSettingRows.Group(section, LauncherText.Get("音频可视化配色"));
        GlassSidebarColorEditor? editor = null;
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(rows, GlassVisualizerPalette.SettingKey));
        _keys.Add(GlassVisualizerPalette.SettingKey);
        _readers.Add(() => {
            bool visible = Settings.Get<bool>("UiMusicVisualizerEnabled") && !PerformanceOn;
            section.Visibility = Visible(visible);
            if (!visible) return;
            if (editor == null) {
                editor = new GlassSidebarColorEditor(_resources, value => Write(GlassVisualizerPalette.SettingKey, value),
                    use: GlassSidebarColorEditor.Use.Visualizer) { Margin = new Thickness(0, 14, 0, 12) };
                rows.Children.Add(editor);
            }
            editor.Refresh(Settings.Get<string>(GlassVisualizerPalette.SettingKey), readColors());
        });
    }

    private void BuildSidebarPalette(Func<IReadOnlyList<Color>> readColors, Func<bool> hasWallpaper)
    {
        var section = new StackPanel();
        _sections.Children.Add(section);
        var rows = GlassSettingRows.Group(section, LauncherText.Get("导航栏配色"));
        // Do not build the picker or generate its visual palette for a hidden section.
        // Once created keep it on this page so a temporary mode change retains the draft.
        GlassSidebarColorEditor? editor = null;
        var strength = SliderEditor(GlassSidebarPalette.StrengthKey, 100, value => $"{value:0}%");
        strength.SmallChange = 1;
        strength.LargeChange = 10;
        var intensity = GlassSettingRows.Row(rows, LauncherText.Get("染色强度"), LauncherText.Get("从主题原色逐渐过渡到所选颜色。"), Valued(strength, value => $"{value:0}%"), wide: true);
        AutomationProperties.SetName(strength, LauncherText.Get("导航栏染色强度"));
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(rows, GlassSidebarPalette.SettingKey));
        _keys.Add(GlassSidebarPalette.SettingKey);
        _readers.Add(() =>
        {
            bool visible = hasWallpaper();
            section.Visibility = Visible(visible);
            if (!visible) return;
            if (editor == null) {
                editor = new GlassSidebarColorEditor(_resources, color => Write(GlassSidebarPalette.SettingKey, color),
                    color => { if (_active) ModMain.FrmMain?.GlassView?.SetSidebarPalette(color, Settings.Get<int>(GlassSidebarPalette.StrengthKey)); }) {
                    Margin = new Thickness(0, 14, 0, 12)
                };
                rows.Children.Insert(0, editor);
            }
            string value = Settings.Get<string>(GlassSidebarPalette.SettingKey);
            editor.Refresh(value, readColors());
            intensity.Visibility = Visible(!string.Equals(value, GlassSidebarPalette.Default, StringComparison.OrdinalIgnoreCase));
        });
    }

    private void BuildHomepageSettings()
    {
        var homepage = GlassSettingRows.Group(_sections, LauncherText.Get("主页"));
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(homepage, "UiCustomType"));
        var homeModes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (id, name) in new[] { (0, "空白"), (3, "预设"), (1, "本地文件"), (2, "联网更新") }) {
            var radio = new RadioButton { Content = LauncherText.Get(name), Style = _resources.Style("GlassPresentationRadioButton"), Margin = new Thickness(4, 0, 0, 0) };
            AutomationProperties.SetName(radio, LauncherText.Get(name));
            radio.Checked += (_, _) => Write("UiCustomType", id);
            _readers.Add(() => radio.IsChecked = Settings.Get<int>("UiCustomType") == id);
            homeModes.Children.Add(radio);
        }
        _keys.Add("UiCustomType");
        var modeRow = GlassSettingRows.Row(homepage, LauncherText.Get("主页内容"), LauncherText.Get("启动页右侧显示的内容。"), homeModes);
        var warning = new GlassHint(LauncherText.Get("请谨慎使用陌生人提供的主页，恶意代码可能会造成损害！"), GlassHint.Tone.Warning, "HintCustomWarn");
        modeRow.AddBelow(warning);

        var presetChoice = Choice("UiCustomPreset", HomepagePresets);
        presetChoice.SelectionChanged += (_, _) => presetChoice.ToolTip = presetChoice.SelectedItem is ComboBoxItem { Content: string text }
            ? new ToolTip { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 } }
            : null;
        var preset = GlassSettingRows.Row(homepage, LauncherText.Get("主页预设"), LauncherText.Get("从社区作者制作的主页中选择一个。"), presetChoice);

        var localActions = new WrapPanel();
        var refresh = ActionButton(LauncherText.Get("刷新主页"), LauncherAppearanceSettings.RefreshCustom, GlassControls.Tone.Primary);
        localActions.Children.Add(refresh);
        localActions.Children.Add(ActionButton(LauncherText.Get("生成教学文件"), LauncherAppearanceSettings.CreateCustomFile));
        localActions.Children.Add(ActionButton(LauncherText.Get("查看教程"), LauncherAppearanceSettings.CustomTutorial));
        localActions.Children.Add(ActionButton(LauncherText.Get("打开主页文件夹"), LauncherAppearanceSettings.OpenCustomFolder));
        foreach (Button button in localActions.Children) button.Margin = new Thickness(0, 0, 8, 0);
        var local = GlassSettingRows.Row(homepage, LauncherText.Get("本地主页文件"),
            LauncherText.Get("读取 PCL 文件夹下的 Custom.xaml。可以在其中添加文本、图片、常用网站和快捷启动。"), null);
        local.AddBelow(localActions);

        string addressHelp = LauncherText.Get("你可以用替换标记动态改变网址，以传入参数或变量。\n在 更多 → 帮助 中搜索“替换标记”以了解用法。");
        var address = GlassDialogControls.TextBox();
        address.ToolTip = addressHelp;
        AutomationProperties.SetName(address, LauncherText.Get("下载地址"));
        var addressError = _resources.Note(string.Empty, 11);
        addressError.Margin = new Thickness(3, 6, 3, 0);
        addressError.Visibility = Visibility.Collapsed;
        addressError.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationDangerText");
        var validate = new ValidateHttp();
        address.TextChanged += (_, _) => {
            string error = address.Text.Length == 0 ? string.Empty : validate.Validate(address.Text) ?? string.Empty;
            addressError.Text = error;
            addressError.Visibility = Visible(error.Length > 0);
            address.ToolTip = error.Length == 0 ? addressHelp : error;
            if (error.Length == 0) Write("UiCustomNet", address.Text);
        };
        _keys.Add("UiCustomNet");
        _readers.Add(() => { if (!address.IsKeyboardFocusWithin) address.Text = Settings.Get<string>("UiCustomNet"); });
        var onlineHelp = ActionButton(LauncherText.Get("投稿联网主页"), () => ModBase.OpenWebsite("https://github.com/Meloong-Git/PCL/discussions/2528"));
        onlineHelp.Margin = new Thickness();
        var online = GlassSettingRows.Row(homepage, LauncherText.Get("联网主页地址"), LauncherText.Get("从这个网址获取主页内容，服主也可以用来发布公告。"),
            new StackPanel { Width = GlassSettingRows.ControlWidth, Children = { address, addressError } });
        online.AddBelow(onlineHelp);

        GlassSettingRows.Row(homepage, LauncherText.Get("显示最近游玩的存档"), LauncherText.Get("在主页列出最近进入的存档，需要支持 Quick Play 的 1.20 及以上版本。记录仅保存在本机。"),
            Toggle("LaunchRecentWorlds"));
        _readers.Add(() => {
            int mode = Settings.Get<int>("UiCustomType");
            local.Visibility = Visible(mode == 1);
            online.Visibility = Visible(mode == 2);
            preset.Visibility = Visible(mode == 3);
            modeRow.Below.Visibility = warning.Visibility = Visible((mode is 1 or 2) && !Settings.Get<bool>("HintCustomWarn"));
        });
    }

    // 界面样式: the two layouts side by side (workbench left, classic right), each with an abstract picture of its
    // layout; the one in use is outlined, choosing the other switches at once.
    private void BuildShellStyleChoice()
    {
        var group = GlassSettingRows.Group(_sections, LauncherText.Get("界面样式"));
        var palette = new ShellStylePalette("GlassPresentationTrack", "GlassPresentationEdge", "GlassPresentationAccent", "GlassPresentationSecondary");
        var choices = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 6) };
        foreach (var (id, title, note) in new[] { (1, "现代工作台", "窄导航栏、磨砂面板与分栏布局"), (0, "经典界面", "顶部标题栏、左侧栏与卡片布局") }) {
            var frame = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5), Padding = new Thickness(14, 14, 14, 12) };
            frame.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
            var picture = ShellStyleThumbnail.Build(id == 0, palette);
            picture.Height = 104;
            var name = _resources.Text(LauncherText.Get(title));
            name.FontSize = 14; name.FontWeight = FontWeights.SemiBold; name.Margin = new Thickness(2, 12, 0, 0);
            var caption = _resources.Note(LauncherText.Get(note), 12);
            caption.Margin = new Thickness(2, 2, 0, 0);
            caption.TextWrapping = TextWrapping.NoWrap;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            var badgeText = _resources.Note(LauncherText.Get("正在使用"), 11);
            badgeText.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationAccent");
            var badge = new Border { Child = badgeText, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 3),
                BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 12, 0, 0) };
            badge.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationAccent");
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, badge } };
            frame.Child = new StackPanel { Children = { picture, heading, caption } };
            var tile = new Button { Content = frame, Style = _resources.Style("GlassPresentationRowButton"), Padding = new Thickness(0),
                Margin = new Thickness(id == 1 ? 0 : 6, 0, id == 1 ? 6 : 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(tile, LauncherText.Get(title));
            int value = id;
            // The page lives in the workbench, so the workbench is the style in use.
            _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(tile, "UiShellStyle"));
            tile.Click += (_, _) => { if (_active && value != 1) LauncherShellSession.RequestSwitch(value); };
            // This view only exists in the modern shell. DynamicResource already tracks theme changes.
            bool current = value == 1;
            frame.SetResourceReference(Border.BorderBrushProperty, current ? "GlassPresentationAccent" : "GlassPresentationEdge");
            badge.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            choices.Children.Add(tile);
        }
        group.Children.Add(choices);
    }

    internal void Open() {
        _active = true;
        LauncherShellSession.OfferSwitchPreparation(classicMode: true);
        Scroll.ScrollToTop();
        Refresh();
    }

    internal void Leave() => _active = false;

    internal void Refresh() {
        if (!_active || _syncing) return;
        _syncing = true;
        try {
            RefreshPalette();
            foreach (Action read in _readers) read();
        } finally { _syncing = false; }
    }

    internal void RefreshPalette() => _resources.ApplyPalette();

    internal void Reset() {
        if (ModMain.MyMsgBox("是否要初始化个性化设置？背景图片、背景音乐和主页文件会保留。",
            "初始化确认", "初始化", "取消", IsWarn: true) != 1) return;
        foreach (string key in _keys) Settings.Reset(key);
        Settings.Reset("UiLauncherTheme");
        ModMain.Hint(LauncherText.Get("已初始化个性化设置"), ModMain.HintType.Green);
        Refresh();
        ApplyShellNow();
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void Write<T>(string key, T value) {
        if (!_active || _syncing || EqualityComparer<T>.Default.Equals(Settings.Get<T>(key), value)) return;
        Settings.Set(key, value);
        if (key == "UiMusicRandom") {
            Settings.Set("UiMusicRepeatOne", false);
            ModMusic.MusicReshuffle();
        }
        Refresh();
    }

    // A slider with its current value shown at its right end.
    private FrameworkElement Valued(Slider slider, Func<double, string> format)
    {
        var value = _resources.Text("");
        value.MinWidth = 52;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        value.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
        void Update() => value.Text = format(slider.Value);
        slider.ValueChanged += (_, _) => Update();
        Update();
        slider.VerticalAlignment = VerticalAlignment.Center;
        var host = new DockPanel { Width = 300, LastChildFill = true };
        DockPanel.SetDock(value, Dock.Right);
        host.Children.Add(value);
        host.Children.Add(slider);
        return host;
    }

    private Button ActionButton(string text, Action invoke, GlassControls.Tone tone = GlassControls.Tone.Normal) {
        var button = GlassControls.Command(text, () => { if (_active) { invoke(); Refresh(); } }, tone);
        button.Margin = new Thickness(0, 5, 8, 3);
        return button;
    }

    private CheckBox Toggle(string key) {
        var control = new CheckBox { Style = _resources.Style("GlassPresentationSwitch") };
        control.Checked += (_, _) => Write(key, true);
        control.Unchecked += (_, _) => Write(key, false);
        _keys.Add(key);
        _readers.Add(() => control.IsChecked = Settings.Get<bool>(key));
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(control, key));
        return control;
    }

    private ComboBox Choice(string key, params (int Id, string Label)[] options) {
        var control = new ComboBox { Style = _resources.Style("GlassPresentationComboBox"), MaxDropDownHeight = 260 };
        foreach (var option in options)
            control.Items.Add(new ComboBoxItem { Content = LauncherText.Get(option.Label), Tag = option.Id, Style = _resources.Style("GlassPresentationComboItem") });
        control.SelectionChanged += (_, _) => {
            if (control.SelectedItem is not ComboBoxItem { Tag: int value }) return;
            if (key == "UiShellStyle") {
                if (_active && !_syncing) LauncherShellSession.RequestSwitch(value);
            } else Write(key, value);
        };
        if (key != "UiShellStyle") _keys.Add(key);
        _readers.Add(() => {
            int value = Settings.Get<int>(key);
            int index = Array.FindIndex(options, option => option.Id == value);
            control.SelectedIndex = index < 0 ? 0 : index;
        });
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(control, key));
        return control;
    }

    private Slider SliderEditor(string key, int max, Func<double, string> format) {
        var control = new TrackDragSlider { Style = _resources.Style("GlassPresentationSlider"), Maximum = max,
            SmallChange = max == 40 ? 1 : 10, LargeChange = max == 40 ? 5 : 50 };
        var hint = new GlassPageResources.SliderDragHint(control);
        _lifetimes.Add(hint);
        control.ValueChanged += (_, _) => {
            hint.SetText(format(control.Value));
            Write(key, (int)Math.Round(control.Value));
        };
        hint.SetText(format(control.Value));
        _keys.Add(key);
        _readers.Add(() => { if (!control.IsMouseCaptureWithin) control.Value = Settings.Get<int>(key); });
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(control, key));
        return control;
    }

    public void Dispose() {
        Leave();
        foreach (IDisposable lifetime in _lifetimes) lifetime.Dispose();
    }

    private static readonly (int Id, string Label)[] HomepagePresets = [
        (0, "你知道吗？"),
        (2, "Minecraft 新闻（作者：最亮的信标）"),
        (4, "每日整合包推荐（作者：wkea）"),
        (5, "Minecraft 皮肤推荐（作者：wkea）"),
        (6, "OpenBMCLAPI 仪表盘 Lite（作者：Silverteal、Mxmilu666）"),
        (9, "PCL 新功能说明书（作者：WForst-Breeze）"),
        (11, "杂志主页（作者：CreeperIsASpy）"),
        (12, "PCL GitHub 仪表盘（作者：Deep-Dark-Forest）"),
        (13, "Minecraft 更新摘要（作者：pynickle）"),
        (14, "今日新闻热点（作者：EYicheng）"),
        (15, "Minecraft 芝士站（作者：awaEric233）"),
        (16, "整合包推荐引擎（作者：CHMYGZ）"),
        (17, "Bangumi 番剧主页（作者：wzyaeu）"),
        (18, "Bilibili 热门（作者：wzyaeu）"),
        (19, "Music 云音乐热门（作者：wzyaeu）"),
        (20, "模组推荐（作者：llsgllsg）"),
        (21, "每日游戏推荐（作者：llsgllsg）"),
        (22, "Wallpaper 每日壁纸（作者：wzyaeu）"),
        (23, "Weather 天气预报（作者：wzyaeu）"),
        (24, "新一代狗屁王大杂烩主页（作者：llsgllsg）")
    ];
}
