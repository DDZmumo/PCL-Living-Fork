// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class SettingsPages : WorkspacePage
{
    private static readonly (int Id, string Name)[] BackgroundFits =
    [
        (0, "自动"), (4, "平铺"), (1, "居中"), (3, "拉伸"),
        (5, "左上 (保持长宽比)"), (9, "左中 (保持长宽比)"), (7, "左下 (保持长宽比)"),
        (11, "中上 (保持长宽比)"), (2, "居中 (保持长宽比)"), (12, "中下 (保持长宽比)"),
        (6, "右上 (保持长宽比)"), (10, "右中 (保持长宽比)"), (8, "右下 (保持长宽比)")
    ];

    private void AppearancePage()
    {
        var expanded = Toggle("展开导航栏", vm.Expanded, v => vm.Expanded = v);
        expanded.Bind(ToggleButton.IsCheckedProperty, new ReflectionBinding(nameof(vm.Expanded)) { Mode = BindingMode.TwoWay });
        var themes = Choice([LauncherText.Get("浅色"), LauncherText.Get("深色")], vm.Dark ? 1 : 0, i =>
        {
            if (vm.Dark != (i == 1)) vm.ThemeCommand.Execute(null);
        });
        AutomationProperties.SetName(themes, LauncherText.Get("外观主题"));
        themes.Bind(ComboBox.SelectedIndexProperty, new ReflectionBinding(nameof(vm.Dark))
        {
            Mode = BindingMode.OneWay, Converter = new Avalonia.Data.Converters.FuncValueConverter<bool, int>(v => v ? 1 : 0)
        });
        var motion = Toggle("页面切换动画", Data.Motion && Data.VisualMode != 2, v => Data.Motion = v);
        motion.IsEnabled = Data.VisualMode != 2;
        // GlassPersonalizationPage only shows the shell picker on hosts that can switch.
        if (vm.OpenWindowsShell != null && vm.SupportsWorkbenchPreview) Add(WorkbenchChoices());
        Protect(themes, PackFeature.Theme);
        Protect(expanded, PackFeature.Custom);
        Protect(motion, PackFeature.Custom);
        Add(Protect(VisualProfilesCard(), PackFeature.Custom),
            SectionBox("基础",
                Setting("外观主题", "启动器使用浅色或深色界面。", themes),
                Setting("跳过启动和关闭动画", "打开或退出启动器时跳过窗口动画。",
                    Toggle("跳过启动和关闭动画", Data.SkipWindowAnimations, v => Data.SkipWindowAnimations = v)),
                Setting("面板不透明度", "降低不透明度可更清楚地看到窗后的磨砂背景。文字和图标仍保持清晰。",
                    AppearanceSlider("面板不透明度", (int)Math.Round(vm.PanelOpacity * 1000), 1000,
                        v => vm.PanelOpacity = Data.Opacity = v / 1000d), 300),
                Setting("展开导航栏", "同时显示图标和页面名称。", expanded),
                Setting("页面切换动画", "控制页面、列表与面板的过渡。", motion)),
            Protect(WallpaperSettings(), PackFeature.Background));
        Add(Protect(SidebarColorSettings(), PackFeature.Theme));
        AddAppearanceDetails();
    }

    private Control WorkbenchChoices()
    {
        var tiles = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 10 };
        AddTile(0, "WPF 现代版", "磨砂分栏", PCLCS.Applications.ShellKind.Modern);
        AddTile(1, "PCL 经典版", "顶部导航", PCLCS.Applications.ShellKind.Classic);
        AddTile(2, "Avalonia", "正在使用", null);
        var picker = Lines(10, tiles, Hint("预览版与 WPF 分别保存设置和账号。可在目标窗口的「个性化」中切回。"));
        picker.Margin = new Thickness(0, 14);
        return SectionBox("界面样式", picker);

        void AddTile(int index, string name, string description, PCLCS.Applications.ShellKind? target)
        {
            bool current = target == null;
            var tile = new Button {
                Classes = { "row" }, Padding = default, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch, Focusable = !current
            };
            AutomationProperties.SetName(tile, name);
            AutomationProperties.SetAutomationId(tile, "Workbench." + (target?.ToString() ?? "Avalonia"));
            AutomationProperties.SetItemStatus(tile, current ? LauncherText.Get("正在使用") : "");
            var diagram = new Canvas { Width = PCL.ShellStyleLayout.Width, Height = PCL.ShellStyleLayout.Height };
            var palette = new PCL.ShellStylePalette("GlassTrack", "Picked", "GlassAccent", "GlassFocusEdge");
            PCL.ShellStyleLayout.Draw(target == PCLCS.Applications.ShellKind.Classic, palette, (x, y, w, h, r, key) =>
            {
                var block = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(r) };
                block.Bind(Border.BackgroundProperty, new DynamicResourceExtension(key));
                Canvas.SetLeft(block, x);
                Canvas.SetTop(block, y);
                diagram.Children.Add(block);
            });
            var page = new Viewbox { Child = diagram, Height = 94, Stretch = Avalonia.Media.Stretch.Uniform,
                IsHitTestVisible = false };
            var frame = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10),
                BorderThickness = new Thickness(1.5), Child = Lines(6, page, Text(name, 14, true), Hint(description)) };
            frame.Bind(Border.BackgroundProperty, new DynamicResourceExtension("Field"));
            frame.Bind(Border.BorderBrushProperty, new DynamicResourceExtension(current ? "GlassAccent" : "Picked"));
            tile.Content = frame;
            if (target is { } kind) tile.Click += (_, _) => vm.OpenWindowsShell?.Invoke(kind);
            Grid.SetColumn(tile, index);
            tiles.Children.Add(tile);
        }
    }

    // These three sections can contain several hundred visuals. Most visits to
    // the theme/profile controls never scroll that far. Keep one page lifetime
    // and realize them together, including for keyboard and UI Automation.
    private double detailsEstimate = 1470;

    private sealed class AppearanceDetails : StackPanel
    {
        internal Action? Realize { get; set; }
        protected override AutomationPeer OnCreateAutomationPeer()
        {
            Realize?.Invoke();
            return new ControlAutomationPeer(this);
        }
    }

    private void AddAppearanceDetails()
    {
        var scroll = viewer;
        var page = Token;
        var details = new AppearanceDetails { Spacing = body.Spacing, MinHeight = detailsEstimate };
        void Realize()
        {
            if (details.Realize == null) return;
            details.Realize = null;
            scroll.ScrollChanged -= Scrolled;
            scroll.GotFocus -= Focus;
            details.EffectiveViewportChanged -= Visible;
            if (page.IsCancellationRequested || !ReferenceEquals(scroll, viewer)) return;
            bool atEnd = scroll.Offset.Y > 0 && scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 1;
            details.MinHeight = 0;
            details.Children.AddRange([
                Protect(Pages.Media.MusicSettings(), PackFeature.Custom),
                Protect(Pages.Home.CustomHomeSettings(), PackFeature.Home),
                Protect(VisibilitySettings(), PackFeature.Custom)
            ]);
            details.SizeChanged += (_, e) =>
            {
                if (!page.IsCancellationRequested && e.NewSize.Height > 0) detailsEstimate = e.NewSize.Height;
            };
            if (atEnd) Dispatcher.UIThread.Post(() =>
            {
                if (!page.IsCancellationRequested && ReferenceEquals(scroll, viewer)) scroll.ScrollToEnd();
            }, DispatcherPriority.Loaded);
        }
        void Focus(object? sender, FocusChangedEventArgs e) => Realize();
        void Visible(object? sender, EffectiveViewportChangedEventArgs e)
        {
            if (e.EffectiveViewport.Bottom >= 0 && e.EffectiveViewport.Height > 0) Realize();
        }
        void Scrolled(object? sender, ScrollChangedEventArgs e)
        {
            if (scroll.Offset.Y > 0) Realize();
        }

        details.Realize = Realize;
        scroll.ScrollChanged += Scrolled;
        scroll.GotFocus += Focus;
        details.EffectiveViewportChanged += Visible;
        Add(details);
        if (changingVisibility != null) Realize();
    }

    private int? refocusProfile;

    private Control VisualProfilesCard()
    {
        var look = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 8 };
        string[] names = ["极致视觉", "均衡模式", "性能模式"];
        string[] icons =
        [
            "M9,1 Q9,8 1,10 Q9,11 9,19 Q10,11 17,10 Q10,8 9,1 Z M16,1 V6 M13.5,3.5 H18.5",
            "M2,5 H7 M11,5 H18 M2,15 H11 M15,15 H18 M7,5 A2,2 0 1 1 11,5 A2,2 0 1 1 7,5 M11,15 A2,2 0 1 1 15,15 A2,2 0 1 1 11,15",
            "M11.5,1 L3,11 H9 L8.5,19 L17,8.5 H11 Z"
        ];
        string[] notes =
        [
            "完整磨砂与动效，动态壁纸和音乐频谱最高 60 帧。适合追求细节的设备。",
            "保留磨砂、切页和列表动效，动态壁纸和音乐频谱最高 30 帧。推荐日常使用。",
            "关闭面板磨砂和频谱，暂停动态壁纸，精简界面动效。背景音乐仍可播放。"
        ];
        int selected = Data.VisualMode is >= 0 and <= 2 ? Data.VisualMode : 1;
        void SelectProfile(int index, bool keyboard = false)
        {
            if (Data.VisualMode == index) return;
            var previous = (Data.VisualMode, Data.Motion);
            Data.VisualMode = index;
            Data.Motion = index != 2;
            if (!vm.TrySave()) { (Data.VisualMode, Data.Motion) = previous; return; }
            Wallpaper.Scene(vm)?.Refresh();
            refocusProfile = keyboard ? index : null;
            ReopenAppearance();
        }
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            bool active = selected == index;
            var item = Btn(names[i], () => SelectProfile(index), active);
            var glyph = Glyph(icons[i]);
            glyph.Width = glyph.Height = 20;
            glyph.Margin = default;
            var label = SingleLine(names[i], 14, true);
            var face = Row(glyph, label);
            face.Spacing = 7;
            item.Content = face;
            if (active)
            {
                item.Bind(Button.BackgroundProperty, new DynamicResourceExtension("GlassAccent"));
                label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("GlassOnAccent"));
                glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension("GlassOnAccent"));
            }
            item.HorizontalAlignment = HorizontalAlignment.Stretch;
            item.Padding = new Thickness(4);
            item.Height = 40;
            item.CornerRadius = new CornerRadius(9);
            AutomationProperties.SetName(item, LauncherText.Get(names[i]));
            AutomationProperties.SetHelpText(item, LauncherText.Get(notes[i]));
            AutomationProperties.SetItemStatus(item, active ? LauncherText.Get("正在使用") : "");
            var feedback = new Motion(item, 1, .16, 1, value => item.Opacity = Motion.Unit(value));
            item.PropertyChanged += (_, e) =>
            {
                if (e.Property == Button.IsPressedProperty)
                    feedback.To(item.IsPressed ? .78 : 1, !Pages.Launch.AnimateSettings);
            };
            if (refocusProfile == index)
            {
                var page = Token;
                refocusProfile = null;
                item.Loaded += (_, _) =>
                {
                    if (!page.IsCancellationRequested && TopLevel.GetTopLevel(item) is Window { IsActive: true })
                        item.Focus();
                };
            }
            ToolTip.SetTip(item, LauncherText.Get(notes[i]));
            item.KeyDown += (_, e) =>
            {
                int step = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
                if (step == 0) return;
                e.Handled = true;
                SelectProfile((index + step + names.Length) % names.Length, true);
            };
            Grid.SetColumn(item, i);
            look.Children.Add(item);
        }
        var note = Hint(notes[selected]);
        note.FontSize = 12.5;
        note.Margin = new Thickness(1, 0);
        var picker = Stack(look, note);
        picker.Margin = new Thickness(0, 16, 0, 14);
        return SectionBox("视觉效果", picker);
    }

    private void ReopenAppearance()
    {
        var offset = viewer.Offset;
        vm.Redraw();
        var next = viewer;
        next.Loaded += (_, _) => next.Offset = offset;
    }

    private Control AppearanceSlider(string name, int value, int maximum, Action<int> apply)
    {
        var label = Hint("");
        label.MinWidth = 52;
        label.TextAlignment = Avalonia.Media.TextAlignment.Right;
        var slider = new Slider
        {
            Minimum = 0, Maximum = maximum, Value = Math.Clamp(value, 0, maximum),
            SmallChange = maximum == 1000 ? 10 : 1, LargeChange = maximum / 10d,
            TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(slider, LauncherText.Get(name));
        Pages.Launch.SettingDragHint(slider, () => $"{slider.Value * 100 / maximum:0.#}%");
        void Display() => label.Text = $"{slider.Value * 100 / maximum:0.#}%";
        Display();
        var save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        void Flush()
        {
            if (!save.IsEnabled) return;
            save.Stop();
            vm.Save();
        }
        save.Tick += (_, _) => Flush();
        slider.ValueChanged += (_, _) =>
        {
            Display();
            apply((int)Math.Round(slider.Value));
            save.Stop();
            save.Start();
        };
        slider.LostFocus += (_, _) => Flush();
        slider.DetachedFromVisualTree += (_, _) => Flush();
        var host = Pair(slider, label);
        host.ColumnSpacing = 0;
        return host;
    }

    private Control WallpaperSettings()
    {
        bool selected = !string.IsNullOrWhiteSpace(Data.Wallpaper);
        bool overridden = vm.BackgroundPath != null && vm.BackgroundPath != Data.Wallpaper;
        var name = SingleLine(selected ? Path.GetFileName(Data.Wallpaper) : LauncherText.Get("默认日夜背景"), 12);
        name.Classes.Add("muted");
        if (selected) ToolTip.SetTip(name, Data.Wallpaper);
        var clear = Btn("清除", () => ChangeWallpaper(""));
        clear.IsEnabled = selected;
        AutomationProperties.SetName(clear, LauncherText.Get("清除启动器壁纸"));
        var choose = AsyncBtn("选择文件…", async () =>
        {
            var token = Token;
            if (await Pick("选择启动器壁纸图片或视频", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp",
                "*.mp4", "*.m4v", "*.mov", "*.webm", "*.mkv", "*.avi", "*.wmv") is not { } path) return;
            if (!MediaWallpaper.IsVideo(path)) await Wallpaper.ValidateImageAsync(path, token);
            token.ThrowIfCancellationRequested();
            ChangeWallpaper(path);
        });
        AutomationProperties.SetName(choose, LauncherText.Get("选择启动器壁纸图片或视频"));
        clear.MinWidth = choose.MinWidth = 72;
        var captions = Stack(Text("启动器壁纸"), name);
        captions.Spacing = 2;
        var actions = Row(clear, choose);
        actions.Spacing = 8;
        var heading = Pair(captions, actions);
        heading.ColumnSpacing = 16;
        heading.Margin = new Thickness(0, 12);
        var rows = new List<Control> { heading };
        if (overridden) rows.Add(Hint("当前实例使用单独设置的背景。选择「跟随全局设置」后会显示这里的壁纸。"));
        else if (selected && vm.BackgroundPath == null) rows.Add(Hint("找不到壁纸文件，已显示默认背景。请重新选择文件。"));
        // Built-in wallpaper follows the same contrast and layout controls.
        {
            var fits = BackgroundFits;
            bool video = MediaWallpaper.IsVideo(vm.BackgroundPath);
            var fit = Choice(fits.Select(x => LauncherText.Get(x.Name)).ToArray(),
                Array.FindIndex(fits, x => x.Id == Data.BackgroundSuit), i =>
                {
                    Data.BackgroundSuit = fits[i].Id;
                    Wallpaper.Scene(vm)?.ApplySettings();
                });
            AutomationProperties.SetName(fit, LauncherText.Get("自适应方式"));
            rows.Add(Setting("自适应方式", video ? "视频除拉伸外均保持长宽比并居中铺满。" : "背景图片如何填充窗口。", fit));
            rows.Add(Setting("背景图片不透明度", "数值越低，背景图片越淡。",
                AppearanceSlider("背景图片不透明度", Data.BackgroundOpacity, 1000, v =>
                {
                    Data.BackgroundOpacity = v;
                    Wallpaper.Scene(vm)?.ApplySettings();
                }), 300));
            var blur = AppearanceSlider("背景模糊", Data.BackgroundBlur, 40, v =>
            {
                Data.BackgroundBlur = v;
                Wallpaper.Scene(vm)?.ApplySettings();
            });
            blur.IsEnabled = Data.VisualMode != 2;
            rows.Add(Setting("背景模糊", blur.IsEnabled ? "模糊背景图片，让前景内容更易阅读。" : "性能模式下暂停背景模糊，保留设置值。", blur, 300));
        }
        return SectionBox("背景图片", rows.ToArray());
    }

    private void ChangeWallpaper(string path)
    {
        string previous = Data.Wallpaper;
        Data.Wallpaper = path;
        if (!vm.TrySave()) { Data.Wallpaper = previous; return; }
        string? active = vm.BackgroundPath;
        vm.ApplyGamePreferences();
        if (active == path && active == vm.BackgroundPath) Wallpaper.Scene(vm)?.Refresh(force: true);
        ReopenAppearance();
    }

    private void ResetAppearance()
    {
        var defaults = new WorkspaceData();
        Data.SkipWindowAnimations = defaults.SkipWindowAnimations;
        Data.BackgroundSuit = defaults.BackgroundSuit;
        Data.BackgroundOpacity = defaults.BackgroundOpacity;
        Data.BackgroundBlur = defaults.BackgroundBlur;
        Data.SidebarColor = defaults.SidebarColor;
        Data.SidebarStrength = defaults.SidebarStrength;
        Data.ResetMusicSettings();
        Data.Home = new();
        Pages.Home.RefreshCustomHome();
        if (vm.Dark) vm.ThemeCommand.Execute(null);
        Wallpaper.Scene(vm)?.Refresh();
    }
}
