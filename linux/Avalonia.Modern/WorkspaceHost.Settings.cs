// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private const string Repository = "https://github.com/DDZmumo/PCL-Living-Fork";

    private ComboBox LauncherVisibilityChoice()
    {
        string[] modes = ["游戏启动后立即关闭", "游戏启动后隐藏，游戏退出后自动关闭", "游戏启动后隐藏，游戏退出后重新打开",
            "游戏启动后最小化", "游戏启动后仍保持不变"];
        int first = OperatingSystem.IsWindows() ? 0 : 1;
        int selected = Math.Clamp(Data.Visibility ?? (Data.Minimize ? 3 : 4), first, 4);
        var picker = Combo(modes.Skip(first).Select(PCLCS.LauncherText.Get), PCLCS.LauncherText.Get(modes[selected]));
        Avalonia.Automation.AutomationProperties.SetAutomationId(picker, "Launch.Visibility");
        var page = Token;
        bool choosing = false;
        picker.SelectionChanged += async (_, _) =>
        {
            if (choosing || picker.SelectedIndex < 0 || page.IsCancellationRequested) return;
            choosing = true;
            int next = picker.SelectedIndex + first;
            try
            {
                if (next == 0 && !await vm.Confirm("启动器可见性",
                        "游戏启动后立即关闭启动器会关闭崩溃检测和更改游戏窗口标题等功能。")) return;
                if (page.IsCancellationRequested) return;
                int? previous = Data.Visibility;
                Data.Visibility = next;
                if (vm.TrySave()) selected = next;
                else Data.Visibility = previous;
            }
            finally
            {
                if (!page.IsCancellationRequested) picker.SelectedIndex = selected - first;
                choosing = false;
            }
        };
        return picker;
    }

    private static GlassPanel SettingsHero(Route icon, Control labels, Control action, Control? footer = null)
    {
        var glyph = Glyph(Icon(icon));
        glyph.Width = glyph.Height = 24;
        glyph.Margin = default;
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        var disc = Surface(glyph, "Picked", 26);
        disc.Width = disc.Height = 52;
        var header = new Grid { ColumnDefinitions = new("52,*,Auto"), ColumnSpacing = 16 };
        Grid.SetColumn(labels, 1);
        Grid.SetColumn(action, 2);
        header.Children.AddRange([disc, labels, action]);
        var content = Stack(header);
        content.Spacing = 0;
        if (footer != null)
        {
            var rule = Divider();
            rule.Margin = new Thickness(0, 18, 0, 14);
            content.Children.Add(rule);
            content.Children.Add(footer);
        }
        return new GlassPanel { CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 20), Child = content };
    }

    // GlassSettingRow.AddBelow spans the control and description columns without
    // introducing a second setting title, separator or minimum-height row.
    private static Grid WithSettingDetail(Grid row, Control detail)
    {
        Grid.SetRow(detail, 1);
        Grid.SetColumnSpan(detail, 2);
        detail.Margin = new Thickness(0, 10, 0, 0);
        row.Children.Add(detail);
        return row;
    }

    private void LaunchSettings(GameSettings? local)
    {
        if (local == null)
        {
            var isolate = Choice(["不启用", "隔离可安装 Mod 的版本", "隔离非正式版", "隔离可安装 Mod 的版本与非正式版", "隔离所有版本"],
                Data.Isolation, v => { Data.Isolation = v; vm.Notify("此设置应用于之后新安装的版本。"); });
            var title = SettingField("默认", Data.WindowTitle, v => Data.WindowTitle = v);
            title.IsEnabled = DesktopTarget.Current.SupportsGameTitle;
            ToolTip.SetTip(title, DesktopTarget.Current.TitleHelp + "支持 {name}、{version}、{user}。");
            var info = SettingField("", Data.Information, v => Data.Information = v);
            var visibility = LauncherVisibilityChoice();
            var priority = Choice(["高（优先保证游戏运行）", "中（平衡）", "低（优先保证其他程序运行）"], Data.Priority, v => Data.Priority = v);
            TextBox Dimension(string name, Func<int> current, Action<int> set)
            {
                var field = Edit(name, current().ToString());
                Avalonia.Automation.AutomationProperties.SetName(field, name);
                field.MaxLength = 5;
                void Commit()
                {
                    if (!int.TryParse(field.Text, out int pixels) || pixels is <= 0 or > 99999)
                        vm.Notify("窗口尺寸必须为 1 到 99999 的整数。");
                    else if (pixels != current())
                    {
                        int previous = current();
                        set(pixels);
                        if (!vm.TrySave()) set(previous);
                    }
                    field.Text = current().ToString();
                }
                field.LostFocus += (_, _) => Commit();
                Enter(field, () => { Commit(); return Task.CompletedTask; });
                return field;
            }
            var size = new Grid { ColumnDefinitions = new("70,Auto,70"), ColumnSpacing = 10,
                HorizontalAlignment = HorizontalAlignment.Right };
            var width = Dimension("宽", () => Data.WindowWidth, w => Data.WindowWidth = w);
            var height = Dimension("高", () => Data.WindowHeight, h => Data.WindowHeight = h);
            var times = Text("×");
            Grid.SetColumn(times, 1);
            Grid.SetColumn(height, 2);
            size.Children.AddRange([width, times, height]);
            size.IsVisible = !Data.Fullscreen && Data.WindowMode == 3;
            string[] sizing = OperatingSystem.IsWindows()
                ? ["全屏", "默认", "与启动器尺寸一致", "自定义尺寸", "最大化"]
                : ["全屏", "默认", "与启动器尺寸一致", "自定义尺寸"];
            var mode = Choice(sizing.Select(PCLCS.LauncherText.Get).ToArray(), Data.Fullscreen ? 0 : Data.WindowMode,
                v => { Data.Fullscreen = v == 0; Data.WindowMode = v; Reveal(size, v == 3); });
            Add(SectionBox("启动选项",
                Setting("默认版本隔离", "新安装的版本据此决定存档、Mod 等是否与其他版本分开存放。", isolate),
                Setting("游戏窗口标题", "留空则不修改。可以使用替换标记，详见“更多 → 帮助”。", title),
                Setting("自定义信息", "显示在游戏主界面左下角和 F3 界面。Minecraft 26.1 起不再支持。", info),
                Setting("启动器可见性", "游戏运行期间启动器窗口如何处理。", visibility),
                Setting("显示启动日志", "启动游戏时，在独立窗口中查看启动过程和 Minecraft 的实时输出。", Toggle("显示启动日志", vm.ShowLog, v => vm.ShowLog = v)),
                Setting("进程优先级", "游戏进程占用处理器的优先程度。", priority),
                WithSettingDetail(Setting("窗口大小", "游戏窗口打开时的尺寸。", mode), size)));
        }
        else
        {
            Add(SectionBox("个人游戏设置", Setting("个人设置同步", "关闭后，此版本保留自己的按键、鼠标、视野和字幕等设置。", PersonalPolicy(local))));
            var title = SettingField("跟随全局设置", local.WindowTitle, value => local.WindowTitle = value);
            title.IsEnabled = DesktopTarget.Current.SupportsGameTitle;
            ToolTip.SetTip(title, DesktopTarget.Current.TitleHelp);
            Add(SectionBox("启动选项",
                GameDirectorySection(vm.Selected!),
                Setting("游戏窗口标题", "留空则不修改。可以使用替换标记，详见“更多 → 帮助”。", title),
                Setting("自定义信息", "显示在游戏主界面左下角和 F3 界面。Minecraft 26.1 起不再支持。",
                    SettingField("跟随全局设置", local.Information, value => local.Information = value))));
        }

        Add(MemorySettings(local));
        if (local == null)
        {
            var dependencies = Setting("自动补全依赖", "通过 Modrinth 文件哈希查询并安装必需的依赖。", Toggle("自动补全依赖", vm.AutoFill, v => vm.AutoFill = v));
            dependencies.IsVisible = vm.CheckMods;
            Add(SectionBox("启动前检查",
                Setting("检查模组依赖", "按当前实例的加载器检查模组依赖。", Toggle("检查模组依赖", vm.CheckMods, v => { vm.CheckMods = v; Reveal(dependencies, v); })),
                dependencies, Setting("强制结束游戏前确认", "避免丢失未保存的游戏进度。", Toggle("强制结束游戏前确认", Data.ConfirmStop, v => Data.ConfirmStop = v))));
        }
        if (local != null) Add(InstanceServerSettings(local));
        Add(AdvancedSettings(local));
        if (local != null ? !vm.IsPageHidden(Route.Launch) : vm.CanConfigure && !vm.IsFeatureHidden("UiHiddenFunctionSelect"))
        {
            var caption = local == null ? "版本独立设置" : "全局设置";
            var jump = Nav(caption, local == null ? Route.GameOptions : Route.Launch);
            jump.HorizontalAlignment = HorizontalAlignment.Center;
            jump.Content = Row(Text(caption), Glyph("M4,12 H20 M14,6 L20,12 14,18"));
            jump.Margin = new Thickness(0, 4, 0, 6);
            Add(Stack(jump));
        }
    }

    private void SyncPage(Instance? destination = null)
    {
        PersonalOptionsPage(destination);
        if (destination != null) return;
        var games = vm.Versions.Where(g => g.HasDataDirectory && File.Exists(Path.Combine(g.Data, "options.txt")))
            .DistinctBy(g => g.Data, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        var names = games.Select(g => g.Id).ToArray();
        var from = Combo(names, vm.Selected?.Id);
        var to = Combo(names, names.FirstOrDefault(n => n != (string?)from.SelectedItem));
        var token = Token;
        var sync = AsyncBtn("立即同步", async () =>
        {
            RequireIdle();
            if (from.SelectedIndex < 0 || to.SelectedIndex < 0) throw new IOException("请选择来源与目标实例。");
            var source = games[from.SelectedIndex];
            var target = games[to.SelectedIndex];
            if (source == target) throw new IOException("请选择不同的实例。");
            if (!await vm.Confirm("游戏设置同步", $"将 {source.Id} 的基础设置同步到 {target.Id}？目标的 options.txt 会保留一份备份。")) return;
            token.ThrowIfCancellationRequested();
            if (!vm.Versions.Any(g => ReferenceEquals(g, source)) || !vm.Versions.Any(g => ReferenceEquals(g, target)))
                throw new IOException("实例已更改，请重新选择。");
            RequireIdle();
            vm.Notify($"已同步 {GameFiles.SyncPersonal(source, target)} 项设置。");
        }, true);
        sync.IsEnabled = games.Length >= 2;
        Add(SectionBox("在两个实例间手动同步",
            Setting("来源实例", "从此实例读取按键、鼠标、视野、自动跳跃和字幕设置。", from),
            Setting("目标实例", "只更新目标版本已有的设置，保留画质和资源包配置。", to)),
            Card(Pair(Hint(games.Length < 2 ? "需要两个有独立 options.txt 的游戏目录。请先运行游戏并保存设置。" : "同步前请退出游戏。"), sync)));
    }

    private void SettingsPage()
    {
        switch (vm.Page)
        {
            case Route.Launch: LaunchSettings(null); break;
            case Route.Java: JavaPage(null); break;
            case Route.Sync: SyncPage(); break;
            case Route.Appearance: AppearancePage(); break;
            case Route.DownloadSettings: DownloadSettingsPage(); break;
            case Route.BackupSettings: BackupSettingsPage(); break;
            case Route.System:
                SystemSettings();
                break;
            case Route.Experiments:
                ExperimentalSettings();
                break;
            case Route.Language:
                var welcome = Text("", 20, true);
                var instruction = Hint("");
                instruction.FontSize = 13;
                var labels = Stack(welcome, instruction);
                labels.Spacing = 6;
                var locale = Text("", 12);
                var chip = Surface(locale, "Picked", 10, false);
                chip.VerticalAlignment = VerticalAlignment.Center;
                chip.Padding = new Thickness(9, 3);
                chip.Margin = new Thickness(0, 0, 6, 0);
                var sample = Stack(Badge("示例文本"), SettingsHero(Route.Language, labels, chip));
                sample.Spacing = 8;
                void Preview()
                {
                    welcome.Text = PCLCS.LauncherText.Get("欢迎使用 PCL-LF！", Data.Language);
                    instruction.Text = PCLCS.LauncherText.Get("选择一个游戏实例，然后点击「启动游戏」。", Data.Language);
                    locale.Text = Data.Language;
                }
                Preview();
                var languages = Choice(["简体中文", "English"], Data.Language == "en-US" ? 1 : 0, n =>
                {
                    Data.Language = n == 1 ? "en-US" : "zh-CN";
                    Preview();
                    vm.Notify(PCLCS.LauncherText.Get("语言已保存。重启启动器后生效。", Data.Language));
                });
                Add(SectionBox("语言", Setting("界面语言", "仅更改启动器的显示语言，不影响 Minecraft 的语言设置。", languages)), sample);
                break;
            case Route.Updates:
                LauncherUpdatesPage();
                break;
        }
    }

    private void MorePage()
    {
        switch (vm.Page)
        {
            case Route.Agent: AgentSettings(); break;
            case Route.Tools: ToolboxPage(); break;
            case Route.Worlds: SeedExplorerPage(); break;
            case Route.Schematics:
                if (vm.Selected is { } game) FilesPage(game);
                else Add(Nav("选择游戏实例", Route.Instances));
                break;
            case Route.Help: HelpPage(); break;
            case Route.Logs: LogsPage(); break;
            case Route.Links: LinksPage(); break;
            case Route.About: AboutPage(); break;
        }
    }
}
