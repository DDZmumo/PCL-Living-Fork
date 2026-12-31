// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private Control InstanceServerSettings(GameSettings local)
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

    private Control MemorySettings(GameSettings? local)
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
        var meter = new Grid { ColumnDefinitions = new("*,*,*"), Height = 8, ColumnSpacing = 2 };
        var allocation = Surface(new Border(), "Action", 4, false);
        Grid.SetColumn(allocation, 1);
        var usedBar = Surface(new Border(), "Muted", 4, false);
        usedBar.Opacity = .32;
        meter.Children.AddRange([usedBar, allocation]);
        var info = Hint("");
        var legend = new WrapPanel();
        var used = Hint(""); var reserved = Text("", 12, true); var remaining = Hint("");
        foreach (var item in new[] { used, reserved, remaining })
        {
            item.Margin = new Thickness(0, 0, 12, 0);
            legend.Children.Add(item);
        }
        var warning = Hint("游戏分配超过了当前剩余可用内存，启动时可能需要使用虚拟内存。");
        var detail = Stack(Text("内存使用"), Surface(meter, "Field", 4, false), Pair(legend, info), warning);
        detail.Margin = new Thickness(0, 12, 0, 15);
        detail.Spacing = 10;
        ToolTip.SetTip(meter, "根据运行时最近一次垃圾回收时记录的内存负载估算。");
        void RefreshMemory(bool commit)
        {
            int mib = WorkspaceData.RamMiB((int)Math.Round(memory.Value));
            amount.Text = $"{mib / 1024d:0.##} GB";
            ToolTip.SetTip(memory, amount.Text);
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
            meter.ColumnDefinitions[0].Width = new GridLength(load, GridUnitType.Star);
            meter.ColumnDefinitions[1].Width = new GridLength(Math.Min(total - load, allocated), GridUnitType.Star);
            meter.ColumnDefinitions[2].Width = new GridLength(free, GridUnitType.Star);
            used.Text = $"已使用 {load:F1} GB";
            reserved.Text = $"游戏分配 {allocated:F1} GB";
            remaining.Text = $"剩余可用 {free:F1} GB";
            info.Text = $"共 {total:F1} GB";
            warning.IsVisible = total > 0 && load + allocated > total + .05;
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
        memory.PointerCaptureLost += (_, _) => vm.Save();
        memory.LostFocus += (_, _) => vm.Save();
        var modes = Setting("分配方式", "自动配置会根据系统剩余内存和游戏需要分配。", method);
        method.MaxWidth = 300;
        modes.SizeChanged += (_, e) => method.MaxWidth = Math.Clamp(e.NewSize.Width - 126, 120, 300);
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => { if (TopLevel.GetTopLevel(detail) is Window { IsActive: true }) RefreshMemory(false); };
        detail.Loaded += (_, _) => timer.Start();
        detail.Unloaded += (_, _) => timer.Stop();
        Control optimize = local is null
            ? Toggle("启动前优化内存", Data.CompactBeforeLaunch, v => Data.CompactBeforeLaunch = v)
            : Choice(["跟随全局设置", "开启", "不启用"], local.CompactBeforeLaunch switch { true => 1, false => 2, _ => 0 },
                i => local.CompactBeforeLaunch = i switch { 1 => true, 2 => false, _ => null });
        return SectionBox("内存分配", modes, manual, Setting("启动前优化内存",
            "整理启动器自身的内存后再启动游戏，可能延长启动时间。", optimize), detail);
    }

    private Control AdvancedSettings(GameSettings? local)
    {
        var fields = Stack();
        fields.Margin = new Thickness(18, 0, 18, 14);
        var jvm = Edit(local == null ? "默认" : "跟随全局设置", local?.JvmArguments ?? Data.JvmArguments);
        jvm.AcceptsReturn = true;
        jvm.TextWrapping = TextWrapping.Wrap;
        jvm.MinHeight = 82;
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
        fields.Children.Add(Pair(Text("Java 虚拟机参数"), reset));
        fields.Children.Add(Hint(AdvancedLaunchOptions.JvmHelp));
        fields.Children.Add(jvm);
        fields.Children.Add(Text("游戏参数"));
        fields.Children.Add(Hint(AdvancedLaunchOptions.GameHelp));
        fields.Children.Add(game);
        fields.Children.Add(Pair(validation, Btn("应用", Apply, true)));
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
        fields.Children.Add(Setting("内存管理", "Java 使用的垃圾回收器。OpenJ9 沿用虚拟机的默认策略。", gc));
        if (local != null)
        {
            fields.Children.Add(Setting("禁止更新 Mod", "检查更新时跳过此版本的 Mod。",
                Toggle("禁止更新 Mod", local.DisableModUpdates, disabled => local.DisableModUpdates = disabled)));
            fields.Children.Add(Setting("显示模式", "仅对此实例生效。",
                Choice(["跟随全局", "全屏", "窗口"], local.Fullscreen switch { true => 1, false => 2, _ => 0 },
                    v => local.Fullscreen = v switch { 1 => true, 2 => false, _ => null })));
        }
        return FoldSection("高级选项", local == null ? 3 : 5, fields, false);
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

    private void ExperimentalSettings()
    {
        Add(SectionBox("启动性能",
            Setting("启动流程加速", "并行校验部分游戏文件。可能增加磁盘负载，启动异常时请关闭后重试。",
                ExperimentalToggle("启动流程加速", "LaunchFastPrepare", Data.FastPrepare, v => Data.FastPrepare = v)),
            Setting("启动性能分析", "在启动日志中记录从点击启动到创建游戏进程的用时。",
                ExperimentalToggle("启动性能分析", "LaunchTiming", Data.Timing, v => Data.Timing = v))));
        if (DesktopTarget.Current.Linux)
            Add(SectionBox("界面渲染",
                Setting("原生 Wayland", "在 Wayland 会话中以 --wayland 参数启动。默认使用 X11 或 XWayland。", Text(DesktopTarget.Current.Session)),
                Setting("软件渲染", "在 X11 下以 --software 参数启动，适合虚拟机或图形加速不可用的环境。",
                    Text(Environment.GetCommandLineArgs().Contains("--software") ? "已请求软件渲染" : "自动"))));
    }
}
