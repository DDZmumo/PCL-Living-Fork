// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

/// <summary>Edits launcher personalization settings.</summary>
internal sealed partial class GlassPersonalizationPage : ContentControl, IDisposable {
    private readonly GlassPageResources _resources;
    private readonly List<Action> _readers = new();
    private readonly List<IDisposable> _lifetimes = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly StackPanel _sections = new() { Margin = new Thickness(0, 10, 0, 10) };
    private readonly bool _musicOnly;
    private bool _active, _syncing;
    internal ScrollViewer Scroll { get; }

    private GlassPersonalizationPage(bool musicOnly) {
        _musicOnly = musicOnly;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(GlassPageResources.GetSharedResources());
        _resources = new GlassPageResources(this);
        Scroll = new ScrollViewer { Content = _sections, Style = _resources.Style("GlassPresentationScrollViewer"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SmoothScroll.SetIsEnabled(Scroll, true);
        Content = new ScrollEdgeFade(Scroll);
        Loaded += (_, _) => Refresh();
    }

    internal static GlassPersonalizationPage CreateMusicSettings(Func<IReadOnlyList<Color>> readWallpaperColors, Action? refreshLibrary = null) {
        var page = new GlassPersonalizationPage(musicOnly: true);
        page.BuildMusicSettings(readWallpaperColors, refreshLibrary);
        // The music board already adapts its column count. Keep its outer
        // edge aligned with the library toolbar, even in a wide window.
        GlassPageLayout.AlignSettingsColumn(page._sections, page.Scroll, double.PositiveInfinity);
        // Nested in the music page, this editor bypasses SetPageContent's usual layout pass.
        GlassPageLayout.Attach(page);
        return page;
    }

    internal GlassPersonalizationPage(Action chooseWallpaper, Action clearWallpaper, Func<GlassWallpaperStatus> readWallpaper,
        Func<IReadOnlyList<Color>> readWallpaperColors) : this(musicOnly: false) {
#if NEURO_SCENE
        BuildWallpaper(chooseWallpaper, clearWallpaper, readWallpaper);
#endif
        var profiles = GlassSettingRows.Group(_sections, LauncherText.Get("视觉效果"));
        var profile = new VisualProfilePicker { Margin = new Thickness(0, 16, 0, 14) };
        profiles.Children.Add(profile);
        _keys.Add(PCLCS.VisualProfiles.Key);
        _readers.Add(profile.Refresh);
        var basic = GlassSettingRows.Group(_sections, LauncherText.Get("基础"));
        GlassSettingRows.Row(basic, LauncherText.Get("外观主题"), LauncherText.Get("启动器使用浅色或深色界面。"), Choice("UiLauncherColorMode", (0, "浅色"), (1, "深色")));
        GlassSettingRows.Row(basic, LauncherText.Get("跳过启动和关闭动画"), LauncherText.Get("启动时直接显示加载进度，退出时跳过关闭动画。"),
            Toggle("UiSkipWindowAnimations"));
        GlassSettingRows.Row(basic, LauncherText.Get("面板不透明度"), LauncherText.Get("降低不透明度可更清楚地看到窗后的磨砂背景。文字和图标仍保持清晰。"),
            Valued(SliderEditor("UiPanelOpacity", 1000, value => $"{value / 10:0.#}%"), value => $"{value / 10:0.#}%"));
        // Apply immediately, including the unblurred panel contrast.
        GlassSettingRows.Row(basic, LauncherText.Get("投影与地图预览强制使用 CPU"), LauncherText.Get("重新打开预览后生效。遇到显卡兼容问题时可开启，可能降低 3D 预览帧率。"),
            Toggle("UiPreviewForceCpu"));

#if NEURO_SCENE
        if (NeuroSceneOptions.Enabled) {
            var parallax = Toggle(Settings.NeuroParallaxKey);
            AutomationProperties.SetAutomationId(parallax, "Neuro.Parallax");
            GlassSettingRows.Row(basic, "鼠标视差", "让预设壁纸和界面随鼠标轻微移动。关闭后仍会播放壁纸动画。", parallax);
        }
        if (NeuroSceneOptions.Enabled && System.IO.Directory.Exists(System.IO.Path.Combine(NeuroSceneOptions.Assets, "Companions")))
            GlassSettingRows.Row(basic, "双子桌宠", "Neuro 和 Evil 会在主页散步。点击互动，把她们拖到一起就能抱抱。",
                Toggle("UiNeuroCompanions"));
#else
        BuildWallpaper(chooseWallpaper, clearWallpaper, readWallpaper);
#endif
        BuildSidebarPalette(readWallpaperColors, () => readWallpaper().CanClear);
#if !NEURO_SCENE
        BuildMusicSettings(readWallpaperColors);
#endif
        BuildHomepageSettings();
        BuildVisibilitySettings();
    }

    private void BuildWallpaper(Action chooseWallpaper, Action clearWallpaper, Func<GlassWallpaperStatus> readWallpaper) {
#if NEURO_SCENE
        var wallpaper = GlassSettingRows.Group(_sections, LauncherText.Get("背景"));
        BuildNeuroPresets(wallpaper, readWallpaper, clearWallpaper);
#else
        var wallpaper = GlassSettingRows.Group(_sections, LauncherText.Get("背景图片"));
#endif
        var wallpaperRow = new GlassWallpaperSettingRow(chooseWallpaper, clearWallpaper, readWallpaper) { Margin = new Thickness(0, 12, 0, 12) };
        wallpaper.Children.Add(wallpaperRow);
#if NEURO_SCENE
        if (NeuroSceneOptions.Enabled) BuildNeuroCardSide(wallpaper, readWallpaper);
#endif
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
        _readers.Add(() => {
            wallpaperRow.Refresh();
            var visibility = Visible(readWallpaper().CanClear);
            foreach (var row in wallpaperOptions) row.Visibility = visibility;
        });
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(wallpaper, "UiGlassWallpaperPath"));
    }

    private void BuildMusicSettings(Func<IReadOnlyList<Color>> readWallpaperColors, Action? refreshLibrary = null) {
        TextBlock? musicTitle = null;
        var music = _musicOnly ? new GlassSettingRowStack() : GlassSettingRows.Group(_sections, LauncherText.Get("背景音乐"), out musicTitle);
        var visuals = _musicOnly ? new GlassSettingRowStack() : music;
        var folders = _musicOnly ? new GlassSettingRowStack() : music;
        var policy = new ComboBox { Style = _resources.Style("GlassPresentationComboBox"),
            ItemsSource = _musicOnly ? new[] { "保持播放状态", "进入播放，退出暂停", "进入暂停，退出恢复" } :
                new[] { LauncherText.Get("保持播放状态"), LauncherText.Get("游戏启动后播放，退出后暂停"), LauncherText.Get("游戏启动后暂停，退出后播放") } };
        AutomationProperties.SetName(policy, LauncherText.Get("游戏启动与退出"));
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
            _musicOnly ? GlassSettingRows.Row(music, LauncherText.Get("播放模式"), null, PlaybackMode()) :
                GlassSettingRows.Row(music, LauncherText.Get("随机播放"), LauncherText.Get("按随机顺序播放音乐文件夹中的曲目。"), Toggle("UiMusicRandom")),
            GlassSettingRows.Row(music, LauncherText.Get("随启动器自动播放"), _musicOnly ? null : LauncherText.Get("打开启动器时开始播放。"), Toggle("UiMusicAuto")),
            GlassSettingRows.Row(music, _musicOnly ? "游戏联动" : LauncherText.Get("游戏启动与退出"), _musicOnly ? null : LauncherText.Get("游戏运行期间背景音乐的行为。"), policy)
        };
        var visualizer = Toggle("UiMusicVisualizerEnabled");
        AutomationProperties.SetAutomationId(visualizer, "UiMusicVisualizerEnabled");
        var style = Choice("UiMusicVisualizerStyle", (0, "柱状"), (1, "线式"));
        style.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = visualizer });
        string visualizerNote = _musicOnly ? "随音乐节奏变化" : LauncherText.Get("播放时在界面上显示随音乐跳动的波形。");
        var visualizerRow = GlassSettingRows.Row(visuals, _musicOnly ? "显示频谱" : LauncherText.Get("音频可视化"), visualizerNote, visualizer);
        GlassSettingRows.Row(visuals, _musicOnly ? "频谱样式" : LauncherText.Get("可视化样式"), null, style);
        // Performance mode switches the spectrum off and keeps it off: shown unchecked and locked (the setting is kept).
        _readers.Add(() => {
            bool on = PerformanceOn;
            visualizer.IsEnabled = !on && !PCLCS.PackGuard.ProtectsSetting("UiMusicVisualizerEnabled");
            visualizerRow.Description.Text = on ? LauncherText.Get("性能模式已开启，音频可视化不可用。") : visualizerNote;
        });
        var musicActions = new WrapPanel();
        musicActions.Children.Add(ActionButton(_musicOnly ? "打开" : LauncherText.Get("打开文件夹"), LauncherAppearanceSettings.OpenMusic));
        var refresh = ActionButton(_musicOnly ? "刷新曲库" : LauncherText.Get("刷新背景音乐"),
            refreshLibrary ?? LauncherAppearanceSettings.RefreshMusic);
        if (_musicOnly) AutomationProperties.SetAutomationId(refresh, "Neuro.Music.RefreshLibrary");
        musicActions.Children.Add(refresh);
        Button clear = ActionButton(_musicOnly ? "清空文件夹" : LauncherText.Get("清空背景音乐"), () => {
            if (!PCLCS.PackGuard.ProtectsSetting("UiMusicStart")) LauncherAppearanceSettings.ClearMusic();
        }, GlassControls.Tone.Danger);
        musicActions.Children.Add(clear);
        foreach (Button action in musicActions.Children) action.Margin = new Thickness(0, 0, 8, 0);
        var libraryRow = GlassSettingRows.Row(folders, _musicOnly ? "本地音乐" : LauncherText.Get("音乐文件夹"),
            _musicOnly ? @"启动器目录\PCL\Musics" : LauncherText.Get("把音乐文件放进 PCL 文件夹下的 Musics 文件夹即可播放。"), null);
        libraryRow.AddBelow(musicActions);
        _readers.Add(() => {
            int count = _musicOnly ? ModMusic.MusicAllList?.Count ?? 0 : ModMusic.MusicCount;
            if (_musicOnly) libraryRow.Title.Text = $"本地音乐  ·  {count} 首";
            else musicTitle!.Text = count == 0 ? LauncherText.Get("背景音乐") : PCLCS.LauncherText.Format("背景音乐（{0} 首）", count);
            foreach (var row in playback) row.Visibility = Visible(_musicOnly || count > 0);
            clear.Visibility = Visible(count > 0);
        });
        // Capture each control's enabled state before its parent can disable it.
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(music, "UiMusicStart"));

#if NEURO_SCENE
        if (_musicOnly) {
            _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(visuals, "UiMusicStart"));
            _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(libraryRow, "UiMusicStart"));
            BuildMusicStorageSettings(music, folders, visuals);
        }
#endif
        BuildVisualizerPalette(readWallpaperColors);
    }

    private ComboBox PlaybackMode() {
        const string shuffle = "UiMusicRandom", repeat = "UiMusicRepeatOne";
        var mode = new ComboBox { Style = _resources.Style("GlassPresentationComboBox"),
            ItemsSource = new[] { LauncherText.Get("顺序播放"), LauncherText.Get("随机播放"), LauncherText.Get("单曲循环") } };
        AutomationProperties.SetAutomationId(mode, "Neuro.Music.PlaybackMode");
        AutomationProperties.SetName(mode, LauncherText.Get("播放模式"));
        _keys.Add(shuffle);
        mode.SelectionChanged += (_, _) => {
            if (!_active || _syncing || !mode.IsEnabled || mode.SelectedIndex < 0) return;
            int index = mode.SelectedIndex;
            Settings.Set(repeat, index == 2);
            Settings.Set(shuffle, index == 1);
            ModMusic.MusicReshuffle();
            Refresh();
        };
        _readers.Add(() => {
            mode.SelectedIndex = Settings.Get<bool>(shuffle) ? 1 : Settings.Get<bool>(repeat) ? 2 : 0;
            PCLCS.PackPolicyPanel.ApplySetting(mode, shuffle);
        });
        return mode;
    }

    private void BuildVisibilitySettings()
    {
        var section = new StackPanel();
        _sections.Children.Add(section);
        var rows = GlassSettingRows.Group(section, LauncherText.Get("功能隐藏"), out var heading);
        var help = new DockPanel { Margin = new Thickness(0, 13, 0, 13) };
        var shortcut = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0) };
        var key = new Border { Child = _resources.Text("F12"), Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1, 1, 1, 2), Margin = new Thickness(0, 0, 7, 0) };
        key.SetResourceReference(Border.BackgroundProperty, "GlassPresentationField");
        key.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        shortcut.Children.Add(key);
        var reveal = _resources.Note("", 12);
        reveal.VerticalAlignment = VerticalAlignment.Center;
        shortcut.Children.Add(reveal);
        DockPanel.SetDock(shortcut, Dock.Right);
        help.Children.Add(shortcut);
        var description = _resources.Note(LauncherText.Get("点击项目即可隐藏，再次点击恢复。"), 13);
        description.TextWrapping = TextWrapping.Wrap;
        description.VerticalAlignment = VerticalAlignment.Center;
        help.Children.Add(description);
        rows.Children.Add(help);
        Add("主页面", PCLCS.LauncherVisibility.Main);
        Add("设置子页面", PCLCS.LauncherVisibility.Setup);
        Add("更多子页面", PCLCS.LauncherVisibility.More);
        Add("特定功能", PCLCS.LauncherVisibility.Features);
        _readers.Add(() => {
            section.Visibility = Visible(!LauncherAppearanceSettings.Hidden("UiHiddenFunctionHidden"));
            bool forced = LauncherAppearanceSettings.HiddenForceShow;
            heading.Text = LauncherText.Get(forced ? "功能隐藏 · 暂时显示中" : "功能隐藏");
            reveal.Text = LauncherText.Get(forced ? "恢复隐藏" : "暂时显示");
            description.Text = LauncherText.Get(ModModpackMode.Enabled
                ? "整合包限制仍然生效。" : "点击项目即可隐藏，再次点击恢复。");
        });

        void Add(string name, IReadOnlyList<PCLCS.LauncherVisibility.Option> options)
        {
            var title = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var count = _resources.Note("", 12);
            DockPanel.SetDock(count, Dock.Right);
            count.VerticalAlignment = VerticalAlignment.Center;
            title.Children.Add(count);
            var label = _resources.Text(LauncherText.Get(name));
            label.FontWeight = FontWeights.SemiBold;
            title.Children.Add(label);
            var choices = new WrapPanel { Margin = new Thickness(0, 0, -8, 0) };
            foreach (var option in options) {
                var check = Toggle(option.Key);
                check.Style = _resources.Style("GlassVisibilityChoice");
                check.Content = LauncherText.Get(option.Label);
                check.Tag = option.Key;
                check.DataContext = Geometry.Parse(VisibilityGlyph(option.Key));
                AutomationProperties.SetName(check, (string)check.Content);
                if (option.Hint is not null) check.ToolTip = LauncherText.Get(option.Hint);
                choices.Children.Add(check);
            }
            _readers.Add(() => {
                int hidden = 0;
                foreach (CheckBox check in choices.Children) if (check.IsChecked == true) hidden++;
                count.Text = LauncherText.Format("已隐藏 {0} / {1}", hidden, options.Count);
            });
            rows.Children.Add(new StackPanel { Margin = new Thickness(0, 14, 0, 6), Children = { title, choices } });
        }
    }

    // 16 DIP outline glyphs. Keep the icon slot fixed when it changes to the crossed eye.
    private static string VisibilityGlyph(string key) => key switch {
        "UiHiddenPageDownload" => "M8,1.5 V10 M4.5,6.5 L8,10 11.5,6.5 M2,10 V14 H14 V10",
        "UiHiddenPageFavorites" => "M8,14 L2.5,8.5 C-1,4.2 4,0 8,4.1 C12,0 17,4.2 13.5,8.5 Z",
        "UiHiddenPageLink" => "M5.5,6 L9,2.5 A3.2,3.2 0 0 1 13.5,7 L11.8,8.7 M10.5,10 L7,13.5 A3.2,3.2 0 0 1 2.5,9 L4.2,7.3 M6,10 L10,6",
        "UiHiddenPageSetup" => "M8,1 L14,4.5 V11.5 L8,15 2,11.5 V4.5 Z M5.5,8 A2.5,2.5 0 1 0 10.5,8 A2.5,2.5 0 1 0 5.5,8",
        "UiHiddenPageOther" => "M2,8 h1 M7.5,8 h1 M13,8 h1",
        "UiHiddenSetupLaunch" => "M4,2 L14,8 4,14 Z",
        "UiHiddenSetupJava" => "M2,6 H12 V9 Q12,14 7,14 Q2,14 2,9 Z M12,7 H13 A2,2 0 0 1 13,11 H12 M5,1 V3 M9,1 V3",
        "UiHiddenSetupPersonal" => "M1.5,4 H14 L11,1 M14.5,12 H2 L5,15 M6,8 H10",
        "UiHiddenSetupDownload" => "M2,5 H14 V14 H2 Z M1,2 H15 V5 H1 Z M6,8 H10",
        "UiHiddenSetupBackup" => "M2,6 A6.2,6.2 0 1 1 2.5,11 M1.5,2.5 V6 H5 M8,4.5 V8 L11,10",
        "UiHiddenSetupUi" => "M2,10 L10.5,1.5 14.5,5.5 6,14 1.5,14.5 Z M8.5,3.5 L12.5,7.5",
        "UiHiddenSetupSystem" => "M2,4 H14 M2,12 H14 M5,2 V6 M11,10 V14",
        "UiHiddenSetupLanguage" => "M1.5,8 A6.5,6.5 0 1 1 14.5,8 A6.5,6.5 0 1 1 1.5,8 M1.5,8 H14.5 M8,1.5 Q2,8 8,14.5 Q14,8 8,1.5",
        "UiHiddenSetupExperiments" => "M5,1.5 H11 M6,2 V6 L2,13 Q2,14.5 4,14.5 H12 Q14,14.5 14,13 L10,6 V2 M4.5,9 H11.5",
        "UiHiddenSetupUpdate" => "M2,6 A6,6 0 0 1 13.5,5 L14,6 M14,2 V6 H10 M14,10 A6,6 0 0 1 2,10 M2,14 V10 H6",
        "UiHiddenOtherAgent" => "M7,1 Q7,7 1,8 Q7,9 7,15 Q8,9 14,8 Q8,7 7,1 M13,1 V5 M11,3 H15",
        "UiHiddenOtherSchematics" => "M1.5,4.5 L8,1 14.5,4.5 V11.5 L8,15 1.5,11.5 Z M1.5,4.5 L8,8 14.5,4.5 M8,8 V15",
        "UiHiddenOtherWorldExplorer" => "M1.5,3 L6,1.5 10,3 14.5,1.5 V13 L10,14.5 6,13 1.5,14.5 Z M6,1.5 V13 M10,3 V14.5",
        "UiHiddenOtherTest" => "M2,5 H14 V14 H2 Z M5,5 V2 H11 V5 M2,8.5 H14 M8,7 V10",
        "UiHiddenOtherLogs" => "M2,1.5 H14 V14.5 H2 Z M5,5 H11 M5,8 H11 M5,11 H8",
        "UiHiddenOtherLinks" => "M6,5 L8.5,2.5 A3.5,3.5 0 0 1 13.5,7.5 L11,10 M10,11 L7.5,13.5 A3.5,3.5 0 0 1 2.5,8.5 L5,6 M5.5,10.5 L10.5,5.5",
        "UiLauncherEmail" => "M1.5,3 H14.5 V13 H1.5 Z M1.5,3 L8,8.5 14.5,3",
        "UiHiddenFunctionSelect" => "M2,2 H6.5 V6.5 H2 Z M9.5,2 H14 V6.5 H9.5 Z M2,9.5 H6.5 V14 H2 Z M9.5,9.5 H14 V14 H9.5 Z",
        "UiHiddenFunctionInstanceModify" => "M9,6 A4,4 0 0 1 13,1.5 L10.5,4 12,5.5 14.5,3 A4,4 0 0 1 10,8 L4,14 A1.5,1.5 0 0 1 2,12 Z",
        "UiHiddenFunctionModUpdate" => "M2,11 V14 H14 V11 M8,11 V2 M4,6 L8,2 12,6",
        "UiHiddenFunctionHidden" => "M1,8 Q8,-2 15,8 Q8,18 1,8 Z M6,8 A2,2 0 1 0 10,8 A2,2 0 1 0 6,8",
        "UiHiddenOtherHelp" => "M1.5,8 A6.5,6.5 0 1 1 14.5,8 A6.5,6.5 0 1 1 1.5,8 M6,6 A2,2 0 1 1 9,7.7 Q8,8 8,9.5 M8,12 v.1",
        _ => "M1.5,8 A6.5,6.5 0 1 1 14.5,8 A6.5,6.5 0 1 1 1.5,8 M8,7 V11.5 M8,4.5 v.1"
    };

    private static bool PerformanceOn => PCLLF.Wpf.Motion.MotionPreferences.Profile == PCLCS.VisualProfile.Performance;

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
                GlassPageLayout.PrepareSettingsEditor(this, editor);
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
                GlassPageLayout.PrepareSettingsEditor(this, editor);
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

    internal void Open() {
        _active = true;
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
        if (_musicOnly) return;
        if (ModMain.MyMsgBox(PCLCS.LauncherText.Get("是否要初始化个性化设置？背景图片、背景音乐和主页文件会保留。"),
            PCLCS.LauncherText.Get("初始化确认"), PCLCS.LauncherText.Get("初始化"), PCLCS.LauncherText.Get("取消"), IsWarn: true) != 1) return;
        foreach (string key in _keys) Settings.Reset(key);
        Settings.Reset("UiLauncherTheme");
        ModMain.Hint(LauncherText.Get("已初始化个性化设置"), ModMain.HintType.Green);
        Refresh();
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
        _readers.Add(() => control.IsChecked = (key != "UiMusicVisualizerEnabled" || !PerformanceOn) && Settings.Get<bool>(key));
        _readers.Add(() => PCLCS.PackPolicyPanel.ApplySetting(control, key));
        return control;
    }

    private ComboBox Choice(string key, params (int Id, string Label)[] options) {
        var control = new ComboBox { Style = _resources.Style("GlassPresentationComboBox"), MaxDropDownHeight = 260 };
        foreach (var option in options)
            control.Items.Add(new ComboBoxItem { Content = LauncherText.Get(option.Label), Tag = option.Id, Style = _resources.Style("GlassPresentationComboItem") });
        control.SelectionChanged += (_, _) => {
            if (control.SelectedItem is not ComboBoxItem { Tag: int value }) return;
            Write(key, value);
        };
        _keys.Add(key);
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
