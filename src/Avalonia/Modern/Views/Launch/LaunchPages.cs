// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.SettingsPages;

namespace PCLLF.Modern;

internal sealed partial class LaunchPages : WorkspacePage
{
    internal LaunchPages(WorkspacePages pages) : base(pages) { }

    internal bool AnimateSettings => Data.Motion && Data.VisualMode != 2;

    // Each settings card owns its header. Body motion is shared with the other workspaces.
    internal Control SettingsFold(string title, StackPanel content, bool open = false,
        Control? summary = null, Action<bool>? changed = null)
    {
        var token = Token;
        var label = Text(title, 15, true);
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.Opacity = .92;
        label.RenderTransformOrigin = new RelativePoint(0, .5, RelativeUnit.Relative);
        var scale = new ScaleTransform();
        label.RenderTransform = scale;
        var glyph = Glyph("M1,1 L5,5 9,1");
        glyph.Width = 10;
        glyph.Height = 5.5;
        glyph.Margin = new Thickness(0, 1, 0, 0);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        var rotation = new RotateTransform(open ? 0 : -90);
        glyph.RenderTransform = rotation;
        var circle = Surface(new Border(), "GlassTrack", 13, false);
        circle.Opacity = .55;
        var chevron = new Grid { Width = 26, Height = 26, Children = { circle, glyph } };
        var rule = Divider();
        rule.Margin = new Thickness(16, 0, 16, 8);
        rule.Opacity = open ? 1 : 0;
        var inside = Stack(rule, content);
        inside.Spacing = 0;
        inside.VerticalAlignment = VerticalAlignment.Top;
        var viewport = new Border { Child = inside, ClipToBounds = true };
        Reveal(viewport, open, snap: true);
        var turn = new Motion(glyph, open ? 1 : 0, .31, .73, p => rotation.Angle = 90 * (p - 1));
        var line = new Motion(rule, open ? 1 : 0, .2, 1, p => rule.Opacity = Motion.Unit(p));
        Button header = null!;
        header = Btn(title, () =>
        {
            if (token.IsCancellationRequested) return;
            open = !open;
            Avalonia.Automation.AutomationProperties.SetItemStatus(header, LauncherText.Get(open ? "已展开" : "已收起"));
            changed?.Invoke(open);
            Reveal(viewport, open);
            turn.To(open ? 1 : 0, !AnimateSettings);
            line.To(open ? 1 : 0, !AnimateSettings);
            if (open && AnimateSettings) Cascade(content.Children.Where(item => item is Grid or StackPanel).Take(16));
        });
        header.Classes.Clear();
        header.Classes.Add("row");
        header.MinHeight = summary == null ? 53 : 57;
        header.Padding = new Thickness(summary == null ? 16 : 18, 4);
        header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        header.Content = Pair(label, chevron);
        Avalonia.Automation.AutomationProperties.SetName(header, LauncherText.Get(title));
        Avalonia.Automation.AutomationProperties.SetItemStatus(header, LauncherText.Get(open ? "已展开" : "已收起"));
        var hover = new Motion(header, 0, .18, 1, p =>
        {
            label.Opacity = .92 + .08 * Motion.Unit(p);
            circle.Opacity = .55 + .45 * Motion.Unit(p);
        });
        void Highlight()
        {
            bool pressed = header.IsPressed;
            scale.ScaleX = scale.ScaleY = pressed && AnimateSettings ? .985 : 1;
            hover.To(pressed ? .44 : header.IsPointerOver || header.IsKeyboardFocusWithin ? 1 : 0, !AnimateSettings);
        }
        header.PropertyChanged += (_, e) =>
        {
            if (e.Property == Button.IsPressedProperty || e.Property == InputElement.IsPointerOverProperty ||
                e.Property == InputElement.IsKeyboardFocusWithinProperty) Highlight();
        };
        var bar = new Grid { Children = { header } };
        if (summary != null)
        {
            summary.HorizontalAlignment = HorizontalAlignment.Right;
            summary.VerticalAlignment = VerticalAlignment.Center;
            summary.Margin = new Thickness(0, 0, 54, 0);
            summary.IsHitTestVisible = summary is CheckBox;
            bar.Children.Add(summary);
            bar.SizeChanged += (_, e) =>
            {
                // Keep the category checkbox reachable at narrow widths.
                label.MaxWidth = Math.Max(50, e.NewSize.Width - summary.Bounds.Width - 90);
            };
        }
        var group = Stack(bar, viewport);
        group.Spacing = 0;
        return new GlassPanel { Child = group, Padding = default };
    }

    // A ToolTip in the document uses the same Glass template as a hover tip,
    // but the drag owns its position and lifetime, independent of the hover timer.
    internal void SettingDragHint(Slider slider, Func<string> format)
    {
        var layer = documentHost;
        var token = Token;
        var move = new TranslateTransform();
        var bubble = new ToolTip
        {
            Classes = { "sliderDragHint" }, RenderTransform = move, ZIndex = 40,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, Focusable = false
        };
        Thumb? thumb = null;
        Window? owner = null;
        IPointer? dragging = null;
        void Place(object? sender, EventArgs args)
        {
            if (thumb == null) return;
            if (token.IsCancellationRequested || !slider.IsEffectivelyVisible || !slider.IsEffectivelyEnabled ||
                thumb.TranslatePoint(default, layer) is not { } point)
            {
                Close();
                return;
            }
            // Track has now arranged the thumb with snapping and pixel rounding.
            // Use the rendered extent so the gap stays at 5 DIP when the text changes.
            var size = bubble.Bounds.Size;
            bubble.Opacity = point.Y + thumb.Bounds.Height > 0 && point.Y < layer.Bounds.Height ? 1 : 0;
            move.X = Math.Clamp(point.X + (thumb.Bounds.Width - size.Width) / 2, 0, Math.Max(0, layer.Bounds.Width - size.Width));
            move.Y = point.Y >= size.Height + 5 ? point.Y - size.Height - 5 : point.Y + thumb.Bounds.Height + 5;
        }
        void Close()
        {
            if (dragging == null) return;
            dragging = null;
            if (owner != null) owner.Deactivated -= Blur;
            owner = null;
            slider.LayoutUpdated -= Place;
            thumb = null;
            layer.Children.Remove(bubble);
        }
        void Blur(object? sender, EventArgs args) => Close();
        slider.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!slider.IsEffectivelyEnabled || !slider.IsEffectivelyVisible || token.IsCancellationRequested || dragging != null ||
                !e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed) return;
            thumb = slider.GetVisualDescendants().OfType<Thumb>().FirstOrDefault();
            if (thumb == null) return;
            dragging = e.Pointer;
            owner = TopLevel.GetTopLevel(slider) as Window;
            if (owner != null) owner.Deactivated += Blur;
            bubble.Content = format();
            slider.LayoutUpdated += Place;
            layer.Children.Add(bubble);
        }, RoutingStrategies.Tunnel, true);
        slider.ValueChanged += (_, _) =>
        {
            if (dragging != null) bubble.Content = format();
        };
        slider.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer == dragging) Close();
        }, RoutingStrategies.Tunnel, true);
        slider.PointerCaptureLost += (_, e) => { if (e.Pointer == dragging) Close(); };
        slider.PropertyChanged += (_, e) =>
        {
            if (dragging != null && e.Property == InputElement.IsEffectivelyEnabledProperty && !slider.IsEffectivelyEnabled)
                Close();
        };
        slider.DetachedFromVisualTree += (_, _) => Close();
    }

    internal Control InstanceServerSettings(GameSettings local)
    {
        var server = Edit("", local.AutoServer);
        server.MaxLength = 260;
        bool supported = vm.Selected is { } game && QuickPlayWorldRules.Supported(new McVersion(game.Version));
        server.IsEnabled = supported;
        Avalonia.Automation.AutomationProperties.SetName(server, "自动进入服务器");
        ToolTip.SetTip(server, "仅适用于 Minecraft 1.20 及以上版本和已验证的正版账号。继续游玩或指定联机目标时优先使用该目标。");
        void Commit()
        {
            if (!supported || local.AutoServer == server.Text) return;
            string before = local.AutoServer;
            try
            {
                local.AutoServer = GameSettings.ValidateServer(server.Text);
                if (!vm.TrySave()) local.AutoServer = before;
            }
            catch (InvalidDataException error) { vm.Notify(error.Message); }
            server.Text = local.AutoServer;
        }
        Enter(server, () => { Commit(); return Task.CompletedTask; });
        server.LostFocus += (_, _) => Commit();
        return SectionBox("服务器", Setting("自动进入服务器", supported ? "启动后直接连接这个服务器地址，留空则不进入。" :
            "当前版本不支持快速进入服务器，需要 Minecraft 1.20 或更新版本。", server));
    }

    internal Control MemorySettings(GameSettings? local)
    {
        var memory = new Slider { Minimum = 0, Maximum = WorkspaceData.MaximumRamTick, TickFrequency = 1,
            SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true,
            Value = WorkspaceData.RamTick(local is { Memory: > 0 } ? local.Memory : Data.Memory) };
        Avalonia.Automation.AutomationProperties.SetName(memory, LauncherText.Get("自定义内存"));
        var amount = Text("", 13, true);
        amount.TextAlignment = TextAlignment.Right;
        amount.MinWidth = 64;
        var field = Pair(memory, amount);
        field.ColumnSpacing = 0;
        field.Classes.Add("memorySlider");
        var manual = Setting("自定义内存", "仅在分配方式为“自定义”时生效。", field, 300);
        // One clipped 8 DIP track. Only the fill transforms change on a frame,
        // so dragging never remeasures the whole settings column.
        var meter = new Grid { Height = 8, ClipToBounds = true };
        var loadFill = Surface(new Border(), "Muted", 0, false);
        loadFill.Opacity = .32;
        var dangerFill = Surface(new Border(), "DangerInk", 0, false);
        var gameFill = new Grid { Children = { Surface(new Border(), "GlassAccent", 0, false), dangerFill } };
        var loadTransform = new MatrixTransform();
        var gameTransform = new MatrixTransform();
        loadFill.RenderTransformOrigin = gameFill.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
        loadFill.RenderTransform = loadTransform;
        gameFill.RenderTransform = gameTransform;
        meter.Children.AddRange([loadFill, gameFill]);
        var track = Surface(meter, "GlassTrack", 4, false);
        track.ClipToBounds = true;
        var info = Hint("");
        var legend = new WrapPanel();
        TextBlock Legend(string caption, Border dot)
        {
            dot.Width = dot.Height = 8;
            dot.VerticalAlignment = VerticalAlignment.Center;
            var value = Text("", 13, true);
            var entry = Row(dot, Hint(caption), value);
            entry.Margin = new Thickness(0, 0, 18, 0);
            legend.Children.Add(entry);
            return value;
        }
        var usedDot = Surface(new Border(), "Muted", 4, false);
        usedDot.Opacity = .32;
        var dangerDot = Surface(new Border(), "DangerInk", 4, false);
        var used = Legend("已使用", usedDot);
        var reserved = Legend("游戏分配", Surface(dangerDot, "GlassAccent", 4, false));
        var remaining = Legend("剩余可用", Surface(new Border(), "GlassTrack", 4, false));
        var warning = Hint("游戏分配超过了当前剩余可用内存，启动时可能需要使用虚拟内存。");
        warning.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerInk"));
        var detail = Stack(Text("内存使用"), track, Pair(legend, info), warning);
        detail.Margin = new Thickness(0, 12, 0, 15);
        detail.Spacing = 10;
        ToolTip.SetTip(meter, "根据运行时最近一次垃圾回收时记录的内存负载估算。");
        double shownLoad = 0, shownGame = 0;
        double lastLoad = -1, lastGame = -1;
        bool? wasOver = null;
        void Paint()
        {
            double width = meter.Bounds.Width;
            if (width <= 0) return;
            double start = width * Motion.Unit(shownLoad);
            double length = Math.Clamp(width * shownGame, 0, Math.Max(0, width - start));
            loadTransform.Matrix = new Matrix(Math.Max(0, start - 2) / width, 0, 0, 1, 0, 0);
            gameTransform.Matrix = new Matrix(Math.Max(0, length - 2) / width, 0, 0, 1, start, 0);
        }
        var loadMotion = new Motion(meter, 0, .22, 1, p => { shownLoad = p; Paint(); });
        var gameMotion = new Motion(meter, 0, .22, 1, p => { shownGame = p; Paint(); });
        var tone = new Motion(meter, 0, .18, 1, p => dangerFill.Opacity = dangerDot.Opacity = Motion.Unit(p));
        meter.SizeChanged += (_, _) => Paint();
        void RefreshMemory(bool commit)
        {
            int mib = WorkspaceData.RamMiB((int)Math.Round(memory.Value));
            amount.Text = $"{mib / 1024d:0.##} GB";
            if (commit && manual.IsEnabled)
            {
                if (local == null) Data.Memory = mib;
                else local.Memory = mib;
            }
            var sample = GC.GetGCMemoryInfo();
            long limit = sample.TotalAvailableMemoryBytes;
            int heap = Data.ResolveMemory(local, limit);
            double total = Math.Max(0, limit / 1073741824d);
            double load = Math.Clamp(sample.MemoryLoadBytes / 1073741824d, 0, total);
            double allocated = heap / 1024d;
            double free = Math.Max(0, total - load - allocated);
            double usedRatio = total > 0 ? load / total : 0;
            double gameRatio = total > 0 ? Math.Min(total - load, allocated) / total : 0;
            bool snap = !AnimateSettings || !wasOver.HasValue;
            if (lastLoad != usedRatio) loadMotion.To(lastLoad = usedRatio, snap);
            if (lastGame != gameRatio) gameMotion.To(lastGame = gameRatio, snap);
            used.Text = $"{load:F1} GB";
            reserved.Text = $"{allocated:F1} GB";
            remaining.Text = $"{free:F1} GB";
            info.Text = $"共 {total:F1} GB";
            Avalonia.Automation.AutomationProperties.SetName(meter, $"内存：已使用 {used.Text}，游戏分配 {reserved.Text}，{info.Text}");
            bool over = total > 0 && load + allocated > total + .05;
            if (over != wasOver)
            {
                tone.To(over ? 1 : 0, snap);
                Reveal(warning, over, snap);
                wasOver = over;
            }
        }
        int mode = local == null ? Data.AutomaticMemory ? 0 : 1 :
            local.AutomaticMemory ? 2 : local.Memory > 0 ? 1 : 0;
        void SelectMode(int index)
        {
            manual.IsEnabled = index == 1;
            if (local == null) Data.AutomaticMemory = index == 0;
            else
            {
                local.AutomaticMemory = index == 2;
                if (index == 0) local.Memory = 0;
            }
            RefreshMemory(true);
            vm.Save();
        }
        var method = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        string group = "memory-" + Guid.NewGuid().ToString("N");
        void Mode(string name, int value)
        {
            var radio = new RadioButton { Content = LauncherText.Get(name), GroupName = group, IsChecked = mode == value,
                Margin = new Thickness(4, 0, 0, 0) };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) SelectMode(value); };
            method.Children.Add(radio);
        }
        if (local != null) Mode("跟随全局", 0);
        Mode("自动", local == null ? 0 : 2);
        Mode("自定义", 1);
        manual.IsEnabled = mode == 1;
        RefreshMemory(false);
        memory.ValueChanged += (_, _) => RefreshMemory(true);
        SettingDragHint(memory, () => amount.Text ?? "");
        memory.PointerCaptureLost += (_, _) => vm.Save();
        memory.LostFocus += (_, _) => vm.Save();
        var modes = Setting("分配方式", "自动配置会根据系统剩余内存和游戏需要分配。", method);
        method.MaxWidth = 300;
        modes.SizeChanged += (_, e) => method.MaxWidth = Math.Clamp(e.NewSize.Width - 126, 120, 300);
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var page = Token;
        Window? owner = null;
        void Resume(object? sender, EventArgs e)
        {
            if (page.IsCancellationRequested) return;
            RefreshMemory(false);
            timer.Start();
        }
        void Pause(object? sender, EventArgs e) => timer.Stop();
        timer.Tick += (_, _) =>
        {
            if (page.IsCancellationRequested) timer.Stop();
            else RefreshMemory(false);
        };
        detail.Loaded += (_, _) =>
        {
            owner = TopLevel.GetTopLevel(detail) as Window;
            if (owner == null) return;
            owner.Activated += Resume;
            owner.Deactivated += Pause;
            if (owner.IsActive) Resume(owner, EventArgs.Empty);
        };
        detail.Unloaded += (_, _) =>
        {
            timer.Stop();
            if (owner == null) return;
            owner.Activated -= Resume;
            owner.Deactivated -= Pause;
            owner = null;
        };
        Control optimize = local is null
            ? Toggle("启动前优化内存", Data.CompactBeforeLaunch, v => Data.CompactBeforeLaunch = v)
            : Choice(["跟随全局设置", "开启", "不启用"], local.CompactBeforeLaunch switch { true => 1, false => 2, _ => 0 },
                i => local.CompactBeforeLaunch = i switch { 1 => true, 2 => false, _ => null });
        return Protect(SectionBox("内存分配", modes, manual, Setting("启动前优化内存",
            "整理启动器自身的内存后再启动游戏，可能延长启动时间。", optimize), detail), PackFeature.Memory);
    }

    internal Control AdvancedSettings(GameSettings? local)
    {
        var fields = Stack();
        fields.Margin = new Thickness(16, 2, 16, 8);
        fields.Spacing = 0;
        var jvm = Edit(local == null ? "默认" : "跟随全局设置", local?.JvmArguments ?? Data.JvmArguments);
        jvm.AcceptsReturn = true;
        jvm.TextWrapping = TextWrapping.Wrap;
        ScrollViewer.SetVerticalScrollBarVisibility(jvm, ScrollBarVisibility.Auto);
        jvm.MinHeight = 92;
        jvm.MaxHeight = 160;
        var game = Edit(local == null ? "默认" : "跟随全局设置", local?.GameArguments ?? Data.GameArguments);
        jvm.MaxLength = game.MaxLength = 4000;
        Avalonia.Automation.AutomationProperties.SetName(jvm, LauncherText.Get("Java 虚拟机参数"));
        Avalonia.Automation.AutomationProperties.SetName(game, LauncherText.Get("游戏参数"));
        var validation = Hint("");
        var saved = (Java: jvm.Text ?? "", Game: game.Text ?? "");
        void SetArguments(string javaArgs, string gameArgs)
        {
            if (local == null) { Data.JvmArguments = javaArgs; Data.GameArguments = gameArgs; }
            else { local.JvmArguments = javaArgs; local.GameArguments = gameArgs; }
        }
        void Apply()
        {
            try
            {
                var javaArgs = string.Join(" ", AdvancedLaunchOptions.Parse(jvm.Text, true));
                var gameArgs = string.Join(" ", AdvancedLaunchOptions.Parse(game.Text, false));
                SetArguments(javaArgs, gameArgs);
                if (!vm.TrySave())
                {
                    SetArguments(saved.Java, saved.Game);
                    validation.Text = "设置未保存。";
                    return;
                }
                saved = (javaArgs, gameArgs);
                jvm.Text = javaArgs;
                game.Text = gameArgs;
                validation.Text = "已保存启动参数。";
            }
            catch (InvalidDataException e) { validation.Text = e.Message + " 未保存更改。"; }
        }
        void Changed()
        {
            if ((jvm.Text ?? "", game.Text ?? "") != saved)
                validation.Text = "参数修改后请点击“应用”。";
        }
        jvm.TextChanged += (_, _) => Changed();
        game.TextChanged += (_, _) => Changed();
        var reset = Btn("恢复默认", () => { jvm.Text = ""; Changed(); });
        Protect(jvm, PackFeature.Jvm);
        Protect(reset, PackFeature.Jvm);
        Protect(game, PackFeature.Arguments);
        fields.Children.Add(WithSettingDetail(Setting("Java 虚拟机参数", AdvancedLaunchOptions.JvmHelp, reset), jvm));
        fields.Children.Add(Divider());
        var gameEditor = Stack(game, Pair(validation, Btn("应用", Apply, true)));
        fields.Children.Add(WithSettingDetail(Setting("游戏参数", AdvancedLaunchOptions.GameHelp, new Border { IsVisible = false }), gameEditor));
        fields.Children.Add(Divider());
        string[] labels = ["尽量使用 ZGC", "尽量使用分代 ZGC", "标准 G1GC", "调优 G1GC", "不指定"];
        int[] values = [0, 1, 2, 4, 3];
        if (local != null)
        {
            labels = ["跟随全局设置", .. labels];
            values = [-1, .. values];
        }
        int selected = local == null ? Data.GarbageCollector : local.GarbageCollector ?? -1;
        var gc = Choice(labels, Array.IndexOf(values, selected), i =>
        {
            if (local == null) Data.GarbageCollector = values[i];
            else local.GarbageCollector = values[i] < 0 ? null : values[i];
        });
        Protect(gc, PackFeature.Jvm);
        fields.Children.Add(Setting("内存管理", "Java 使用的垃圾回收器。OpenJ9 沿用虚拟机的默认策略。", gc));
        if (local != null)
        {
            fields.Children.Add(Divider());
            fields.Children.Add(Setting("禁止更新 Mod", "检查更新时跳过此版本的 Mod。",
                Toggle("禁止更新 Mod", local.DisableModUpdates, disabled => local.DisableModUpdates = disabled)));
            fields.Children.Add(Divider());
            fields.Children.Add(Setting("显示模式", "仅对此实例生效。",
                Choice(["跟随全局", "全屏", "窗口"], local.Fullscreen switch { true => 1, false => 2, _ => 0 },
                    v => local.Fullscreen = v switch { 1 => true, 2 => false, _ => null })));
        }
        void Compatibility(string title, string detail, bool value, Action<bool> apply)
        {
            fields.Children.Add(Divider());
            fields.Children.Add(Setting(title, detail, Toggle(title, value, apply)));
        }
        Compatibility("禁用 Java Launch Wrapper", "全局或实例中任一处开启此选项，下次启动游戏时即禁用 JLW。旧版 Java 可能无法处理中文路径。",
            local?.DisableJavaWrapper ?? Data.DisableJavaWrapper,
            value => { if (local == null) Data.DisableJavaWrapper = value; else local.DisableJavaWrapper = value; });
        Compatibility("禁用模组键位保护补丁", "全局或实例中任一处开启此选项，下次启动游戏时即禁用补丁。部分 Forge 或 NeoForge 版本可能会重置模组键位。",
            local?.DisableKeybindPatch ?? Data.DisableKeybindPatch,
            value => { if (local == null) Data.DisableKeybindPatch = value; else local.DisableKeybindPatch = value; });
        Compatibility("禁用 LWJGL Unsafe Agent", "遇到启动兼容性问题时再开启。",
            local?.DisableLwjglAgent ?? Data.DisableLwjglAgent,
            value => { if (local == null) Data.DisableLwjglAgent = value; else local.DisableLwjglAgent = value; });
        return SettingsFold("高级选项", fields);
    }

    private Control ExperimentalToggle(string label, string key, bool initial, Action<bool> apply)
    {
        var toggle = new ToggleButton { IsChecked = initial, Classes = { "switch" } };
        Avalonia.Automation.AutomationProperties.SetName(toggle, LauncherText.Get(label));
        var token = Token;
        toggle.Click += async (_, _) => await Guard(async () =>
        {
            bool next = toggle.IsChecked == true;
            toggle.IsEnabled = false;
            try
            {
                if (next && !await vm.Confirm("启用实验性功能？", LegacySettingsDefinitions.LaunchExperimentWarning(key))) return;
                token.ThrowIfCancellationRequested();
                apply(next);
                if (vm.TrySave()) initial = next;
                else apply(initial);
            }
            finally
            {
                toggle.IsChecked = initial;
                toggle.IsEnabled = true;
            }
        });
        return toggle;
    }

    internal void ExperimentalSettings()
    {
        Add(SectionBox("启动性能",
            Setting("启动流程加速", "并行校验部分游戏文件。可能增加磁盘负载，启动异常时请关闭后重试。",
                ExperimentalToggle("启动流程加速", "LaunchFastPrepare", Data.FastPrepare, v => Data.FastPrepare = v)),
            Setting("启动性能分析", "在启动日志中记录从点击启动到创建游戏进程的用时。",
                ExperimentalToggle("启动性能分析", "LaunchTiming", Data.Timing, v => Data.Timing = v))));
        if (DesktopTarget.Current.Linux)
            Add(SectionBox("界面渲染",
                Setting("原生 Wayland", "在 Wayland 会话中以 --wayland 参数启动。默认使用 X11 或 XWayland。", Text(vm.Services.Capabilities.Session)),
                Setting("软件渲染", "在 X11 下以 --software 参数启动，适合虚拟机或图形加速不可用的环境。",
                    Text(Environment.GetCommandLineArgs().Contains("--software") ? "已请求软件渲染" : "自动"))));
    }
}
