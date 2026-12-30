// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private const string Repository = "https://github.com/DDZmumo/PCL-Living-Fork";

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
            var visibility = Choice(["游戏启动后隐藏，游戏退出后自动关闭", "游戏启动后隐藏，游戏退出后重新打开",
                "游戏启动后最小化", "游戏启动后仍保持不变"], (Data.Visibility ?? (Data.Minimize ? 3 : 4)) - 1, i => Data.Visibility = i + 1);
            var priority = Choice(["高（优先保证游戏运行）", "中（平衡）", "低（优先保证其他程序运行）"], Data.Priority, v => Data.Priority = v);
            var size = Row();
            foreach (var field in new[] { SettingField("宽", Data.WindowWidth.ToString(), v => { if (int.TryParse(v, out int w) && w is > 0 and <= 99999) Data.WindowWidth = w; }),
                         SettingField("高", Data.WindowHeight.ToString(), v => { if (int.TryParse(v, out int h) && h is > 0 and <= 99999) Data.WindowHeight = h; }) })
            {
                field.Width = 74;
                field.MaxLength = 5;
                if (size.Children.Count > 0) size.Children.Add(Text("×"));
                size.Children.Add(field);
            }
            var custom = Setting("自定义尺寸", "游戏窗口的宽与高，单位为像素。", size);
            custom.IsVisible = !Data.Fullscreen && Data.WindowMode == 3;
            var mode = Choice(["全屏", "默认", "与启动器尺寸一致", "自定义尺寸"], Data.Fullscreen ? 0 : Data.WindowMode,
                v => { Data.Fullscreen = v == 0; Data.WindowMode = v; custom.IsVisible = v == 3; });
            Add(SectionBox("启动选项",
                Setting("默认版本隔离", "新安装的版本据此决定存档、Mod 等是否与其他版本分开存放。", isolate),
                Setting("游戏窗口标题", "留空则不修改。可以使用替换标记，详见“更多 → 帮助”。", title),
                Setting("自定义信息", "显示在游戏主界面左下角和 F3 界面。Minecraft 26.1 起不再支持。", info),
                Setting("启动器可见性", "游戏运行期间启动器窗口如何处理。", visibility),
                Setting("显示启动日志", "启动游戏时，在独立窗口中查看启动过程和 Minecraft 的实时输出。", Toggle("显示启动日志", vm.ShowLog, v => vm.ShowLog = v)),
                Setting("进程优先级", "游戏进程占用处理器的优先程度。", priority),
                Setting("游戏窗口尺寸", "设置游戏启动时的窗口大小。", mode), custom));
        }
        else
        {
            Add(SectionBox("启动选项", Setting("显示模式", "仅对此实例生效。",
                Choice(["跟随全局", "全屏", "窗口"], local.Fullscreen switch { true => 1, false => 2, _ => 0 },
                    v => local.Fullscreen = v switch { 1 => true, 2 => false, _ => null }))));
        }

        var memory = new Slider { Minimum = 512, Maximum = 32768, TickFrequency = 256, IsSnapToTickEnabled = true,
            Value = local is { Memory: > 0 } ? local.Memory : Data.Memory };
        var amount = Text($"{memory.Value / 1024:0.##} GB", 13, true);
        var manual = Setting("自定义内存", "仅在分配方式为“自定义”时生效。", Pair(memory, amount));
        void SaveMemory()
        {
            if (!manual.IsEnabled) return;
            if (local != null) local.Memory = (int)memory.Value;
            else Data.Memory = (int)memory.Value;
        }
        var method = Choice(local == null ? ["自动", "自定义"] : ["跟随全局", "自定义"],
            (local == null ? Data.AutomaticMemory : local.Memory == 0) ? 0 : 1, index =>
            {
                manual.IsEnabled = index == 1;
                if (local == null) Data.AutomaticMemory = index == 0;
                else if (index == 0) local.Memory = 0;
                SaveMemory();
            });
        manual.IsEnabled = method.SelectedIndex == 1;
        memory.ValueChanged += (_, _) => { amount.Text = $"{memory.Value / 1024:0.##} GB"; SaveMemory(); };
        memory.PointerCaptureLost += (_, _) => vm.Save();
        memory.LostFocus += (_, _) => vm.Save();
        Add(SectionBox("内存分配", Setting("分配方式", "自动配置会根据系统剩余内存和游戏需要分配。", method), manual));
        if (local != null) return;
        var dependencies = Setting("自动补全依赖", "通过 Modrinth 文件哈希查询并安装必需的依赖。", Toggle("自动补全依赖", vm.AutoFill, v => vm.AutoFill = v));
        dependencies.IsVisible = vm.CheckMods;
        Add(SectionBox("启动前检查",
            Setting("检查模组依赖", "启动前检查 Fabric 模组的依赖情况。", Toggle("检查模组依赖", vm.CheckMods, v => { vm.CheckMods = v; dependencies.IsVisible = v; })),
            dependencies, Setting("强制结束游戏前确认", "避免丢失未保存的游戏进度。", Toggle("强制结束游戏前确认", Data.ConfirmStop, v => Data.ConfirmStop = v))));
    }

    private void JavaPage(GameSettings? local)
    {
        int expected = vm.Selected?.Java ?? 17;
        string path = string.IsNullOrEmpty(local?.Java) ? vm.JavaPath : local.Java;
        async Task Choose(string selected)
        {
            var runtime = await new JavaDiscovery().ProbeAsync(selected, Token);
            if (!runtime.Supports(expected)) throw new IOException($"检测到 Java {runtime.Major} {runtime.Arch}，此实例需要 Java {expected} {DesktopTarget.Current.JavaArch}。");
            if (local == null) vm.PrioritizeJava(vm.Runtimes.Where(j => j.Path != runtime.Path).Prepend(runtime).ToArray());
            else local.Java = selected;
            vm.Save();
            vm.ShowMessage = false;
            vm.Redraw();
            vm.Notify($"已选择 Java {expected} {DesktopTarget.Current.JavaArch}。");
        }
        var ct = Token;
        viewer.AllowAutoHide = false;
        body.Margin = new Thickness(0, 0, 2, 4);
        body.Spacing = 14;
        var runtimes = vm.Runtimes.OrderByDescending(j => j.Major).ToList();
        if (vm.SelectedJava is { } external && runtimes.All(j => j.Path != external.Path)) runtimes.Add(external);
        string title = runtimes.Count == 0 ? "尚未找到 Java" : $"已找到 {runtimes.Count} 个 Java";
        var chips = new WrapPanel();
        foreach (var group in runtimes.GroupBy(j => j.Major))
        {
            var tag = Chip($"Java {group.Key} × {group.Count()}", 12, chips.Children.Count == 0);
            tag.Margin = new Thickness(0, 0, 6, 0);
            tag.CornerRadius = new CornerRadius(10);
            tag.Padding = new Thickness(9, 2);
            tag.Height = 20;
            chips.Children.Add(tag);
        }
        Add(Banner(Route.Java, title, extra: chips));
        async Task Import()
        {
            var java = DesktopTarget.Current.JavaFile;
            if (await Pick("选择 bin/" + java, java) is { } file) await Choose(file);
        }

        var preferred = JavaPriority(local, Choose, Import);
        var arrow = Glyph("M2,5 L10,13 18,5");
        arrow.Width = arrow.Height = 10;
        preferred.Content = Pair(SingleLine(local is { Java: "" } ? "跟随全局设置" :
            runtimes.Count == 0 ? "未找到 Java，点击以导入已有的 Java" : $"共有 {runtimes.Count} 个 Java …", 13), arrow);
        preferred.HorizontalAlignment = preferred.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTip.SetTip(preferred, path);
        var label = Stack(Text("启动优先级", 15, true), Hint("自动选择优先用兼容的 64 位 Java，同位数的运行时可在下拉列表中调整顺序。"));
        label.Spacing = 5;
        var line = Pair(preferred, Symbol(ReloadIcon, "搜索 Java", Refresh));
        line.ColumnSpacing = 5;
        var priority = Pair(label, line);
        priority.MinHeight = 76;
        priority.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
        priority.ColumnDefinitions[1].Width = new GridLength(5, GridUnitType.Star);
        Add(new GlassPanel { Padding = new Thickness(21, 15), Child = priority });
        var query = Edit("筛选本机 Java 的版本、发行版、架构或路径");
        var results = Stack();
        var count = Hint("");
        const string defaultSummary = "检查同一 Java 主版本的更新";
        var summaryLabel = Text(defaultSummary, 13);
        var check = new Button { Content = "检查更新", Height = 28, Classes = { "slim" }, Padding = new Thickness(8, 0), FontSize = 13 };
        ToolTip.SetTip(check, "按主版本和发行版检查更新，不会自动安装。Debian 使用本地软件包索引，其他已知发行版查询 Foojay。");
        var updates = new Dictionary<string, string>();
        JavaRuntime[] visible = [];
        CancellationTokenSource? request = null;
        check.Click += async (_, _) => await Guard(async () =>
        {
            if (request != null) { request.Cancel(); return; }
            using var checkToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
            request = checkToken;
            check.Content = "取消检查";
            summaryLabel.Text = "正在检查更新…";
            updates.Clear();
            int checkedCount = 0;
            try
            {
                foreach (var runtime in visible)
                {
                    var vendor = JavaGraphics.VendorOf(runtime.Vendor);
                    try
                    {
                        var latest = await JavaUpdates.Latest(runtime, vendor.Key, checkToken.Token);
                        if (latest == null || JavaUpdates.ParseVersion(runtime.Version) is not { } current || latest.Major != current.Major) continue;
                        checkedCount++;
                        if (latest > current) updates[runtime.Path] = "可更新至 " + latest.ToString(latest.Revision == 0 ? 3 : 4);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or Newtonsoft.Json.JsonException or TaskCanceledException)
                    {
                        checkToken.Token.ThrowIfCancellationRequested();
                    }
                }
                checkToken.Token.ThrowIfCancellationRequested();
                summaryLabel.Text = checkedCount == 0 ? "没有可用的更新信息。" :
                    $"已检查 {checkedCount} / {visible.Length} 个 Java，{updates.Count} 个可更新。";
                Filter();
            }
            catch (OperationCanceledException) { summaryLabel.Text = defaultSummary; }
            finally { request = null; check.Content = "检查更新"; }
        });
        void Filter()
        {
            results.Children.Clear();
            var words = (query.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var matches = runtimes.Where(j =>
            {
                string context = $"{j.Version} {j.Vendor} {JavaGraphics.VendorOf(j.Vendor).Name} {j.Machine} {j.Arch} {JavaGraphics.ArchitectureLabel(j.Arch)} {j.Path}";
                return words.All(word => context.Contains(word, StringComparison.OrdinalIgnoreCase));
            }).ToList();
            visible = matches.ToArray();
            check.IsEnabled = visible.Length > 0;
            count.Text = matches.Count == runtimes.Count ? $"{matches.Count} 个" : $"{matches.Count} / {runtimes.Count} 个";
            foreach (var group in matches.GroupBy(j => j.Major).OrderByDescending(g => g.Key))
            {
                var range = JavaGraphics.MinecraftRange(group.Key);
                var summary = group.Count() + " 个" + (range == "" ? "" : " · 适用于 " + range);
                var rows = Stack(Leading(Text("Java " + group.Key, 16, true), Hint(summary), 10));
                rows.Spacing = 4;
                foreach (var runtime in group)
                {
                    if (rows.Children.Count > 1) rows.Children.Add(Divider());
                    var vendor = JavaGraphics.VendorOf(runtime.Vendor);
                    var logo = new Image { Source = vendor.Logo, Width = 40, Height = 40 };
                    ToolTip.SetTip(logo, vendor.Name);
                    var folder = Path.GetDirectoryName(runtime.Path)!;
                    var name = SingleLine(vendor.Name + "   " + runtime.Version, 14.5, true);
                    var tags = new WrapPanel();
                    foreach (var part in new[] { File.Exists(Path.Combine(folder, "javac")) ? "JDK" : "JRE",
                        JavaGraphics.ArchitectureLabel(runtime.Arch), runtime.Machine.Contains("OpenJDK") ? "HotSpot" : runtime.Machine,
                        runtime.Path == path ? "使用中" : "" }.Where(v => v != ""))
                    {
                        var chip = Chip(part, 11.5, part == "使用中");
                        chip.Margin = new Thickness(0, 0, 6, 0);
                        tags.Children.Add(chip);
                    }
                    var pathText = SingleLine(folder, 11.5);
                    pathText.Classes.Add("muted");
                    ToolTip.SetTip(pathText, runtime.Path);
                    var labels = Stack(updates.TryGetValue(runtime.Path, out var note) ? Pair(name, Chip(note, 12, true)) : name, tags, pathText);
                    labels.Spacing = 5;
                    labels.Margin = new Thickness(0, 10);
                    var row = Pair(Leading(logo, labels, 16), Symbol(Icon(Route.Instances), "打开 Java 所在文件夹", () => Open(folder)));
                    row.MinHeight = 72;
                    rows.Children.Add(row);
                }
                results.Children.Add(new GlassPanel { Child = rows, Padding = new Thickness(21, 16) });
            }
            if (results.Children.Count == 0) results.Children.Add(Hint("没有符合筛选条件的 Java。"));
        }
        query.TextChanged += (_, _) => { request?.Cancel(); updates.Clear(); summaryLabel.Text = defaultSummary; Filter(); };
        Filter();
        var actions = Row(Btn("刷新", Refresh), AsyncBtn("导入", Import),
            Btn("下载 Java", () => Visit($"https://adoptium.net/temurin/releases/?os={DesktopTarget.Current.JavaOS}&arch={DesktopTarget.Current.JavaArch}&version={expected}")));
        actions.Spacing = 8;
        foreach (var button in actions.Children) button.MinWidth = 88;
        actions.Children[2].Classes.Add("emphasis");
        var heading = Pair(Row(Text("本机 Java", 16, true), count), actions);
        var content = Stack(heading, SearchBar(query, () => { Filter(); return Task.CompletedTask; }), Pair(summaryLabel, check));
        content.Spacing = 12;
        var card = new GlassPanel { Padding = new Thickness(21, 16), Child = content };
        card.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 450;
            foreach (var button in actions.Children) button.MinWidth = compact ? 0 : 88;
            count.IsVisible = !compact;
        };
        results.Spacing = 14;
        Add(card, results);
        var input = Edit(DesktopTarget.Current.JavaPathHint, path);
        Task Apply() => Choose(input.Text?.Trim() ?? "");
        Enter(input, Apply);
        Add(Card(Pair(input, AsyncBtn("验证并应用", Apply))));
    }

    private void SyncPage(Instance? destination = null)
    {
        if (destination != null && !File.Exists(Path.Combine(destination.Data, "options.txt")))
        {
            Add(Card(Caption("基础设置同步", "请先启动一次此实例并在游戏内保存设置。"), Nav("游戏设置同步", Route.Sync)));
            return;
        }
        var games = vm.Versions.Where(g => File.Exists(Path.Combine(g.Data, "options.txt")))
            .OrderByDescending(g => g == destination).DistinctBy(g => g.Data).ToArray();
        var names = games.Select(g => g.Id).ToArray();
        var from = Combo(names, destination == null ? vm.Selected?.Id : names.FirstOrDefault(n => n != destination.Id));
        var to = Combo(names, destination?.Id ?? names.FirstOrDefault(n => n != (string?)from.SelectedItem));
        to.IsEnabled = destination == null;
        var sync = AsyncBtn("立即同步", async () =>
        {
            RequireIdle();
            var source = games[from.SelectedIndex];
            var target = games[to.SelectedIndex];
            if (source == target) throw new IOException("请选择不同的实例。");
            if (!await vm.Confirm("游戏设置同步", $"将 {source.Id} 的基础设置同步到 {target.Id}？目标的 options.txt 会保留一份备份。")) return;
            RequireIdle();
            vm.Notify($"已同步 {GameFiles.SyncPersonal(source, target)} 项设置。");
        }, true);
        sync.IsEnabled = games.Length >= 2;
        Add(SectionBox(destination == null ? "游戏设置同步" : "基础设置同步",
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
            case Route.Appearance:
                var shade = new Slider { Minimum = 35, Maximum = 100, Value = vm.PanelOpacity * 100 };
                shade.ValueChanged += (_, _) => vm.PanelOpacity = Data.Opacity = shade.Value / 100;
                shade.PointerCaptureLost += (_, _) => vm.Save();
                shade.LostFocus += (_, _) => vm.Save();
                var expanded = Toggle("展开导航栏", vm.Expanded, v => vm.Expanded = v);
                expanded.Bind(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty,
                    new ReflectionBinding(nameof(vm.Expanded)) { Mode = BindingMode.TwoWay });
                var preview = new Grid { ColumnDefinitions = new("18,55,90"), ColumnSpacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8) };
                for (int i = 0; i < 3; i++)
                {
                    var mini = Stack();
                    mini.Spacing = 5;
                    for (int j = 0; j < (i == 0 ? 6 : 3); j++)
                    {
                        var line = Surface(new Border { Height = i == 0 ? 7 : j == 0 ? 19 : 24 },
                            j == 1 ? "Picked" : "Hover", 4, false);
                        mini.Children.Add(line);
                    }
                    var plate = Surface(mini, "Picked", 5, false);
                    plate.Padding = new Thickness(4);
                    Grid.SetColumn(plate, i); preview.Children.Add(plate);
                }
                var mode = Surface(Stack(preview, Row(Text("现代工作台", 14, true), Hint("正在使用")), Hint("窄导航栏、磨砂面板与分栏布局")));
                mode.Padding = new Thickness(16);
                mode.Bind(Border.BorderBrushProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Ink"));
                var look = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 8 };
                string[] modes = ["极致视觉", "均衡模式", "性能模式"];
                for (int i = 0; i < modes.Length; i++)
                {
                    int choice = i;
                    var item = Btn(modes[i], () => {
                        Data.VisualMode = choice; Data.Motion = choice != 2;
                        vm.Save(); vm.Redraw();
                    }, i == Data.VisualMode);
                    item.HorizontalAlignment = HorizontalAlignment.Stretch;
                    item.Height = 40;
                    Grid.SetColumn(item, i);
                    look.Children.Add(item);
                }
                var themes = Choice(["浅色", "深色"], vm.Dark ? 1 : 0, i =>
                    { if (vm.Dark != (i == 1)) vm.ThemeCommand.Execute(null); });
                themes.Bind(ComboBox.SelectedIndexProperty, new ReflectionBinding(nameof(vm.Dark))
                {
                    Mode = BindingMode.OneWay, Converter = new Avalonia.Data.Converters.FuncValueConverter<bool, int>(v => v ? 1 : 0)
                });
                var effects = Stack(Badge("视觉效果"), Card(look, Hint(Data.VisualMode switch
                {
                    0 => "保留磨砂、切页和列表动效，显示完整的玻璃材质。",
                    2 => "关闭切页和列表动效，改用纯色面板，降低图形开销。",
                    _ => "保留磨砂、切页和列表动效。推荐日常使用。"
                })));
                Add(Stack(Badge("界面样式"), Card(mode)), effects,
                    SectionBox("基础", Setting("外观主题", "启动器使用浅色或深色界面。", themes),
                        Setting("展开导航栏", "同时显示图标和页面名称。", expanded),
                        Setting("页面切换动画", "控制页面、列表与面板的过渡。", Toggle("页面切换动画", Data.Motion, v => Data.Motion = v)),
                        Setting("启动面板不透明度", "调整启动卡片的底色。", shade)),
                    Card(Caption("启动页背景", vm.BackgroundPath ?? "默认日夜背景"),
                        Row(AsyncBtn("选择图片", async () =>
                        {
                            if (await Pick("选择背景", "*.png", "*.jpg", "*.jpeg", "*.webp") is not { } path) return;
                            using var test = new Bitmap(path);
                            Data.Wallpaper = path;
                            vm.ApplyGamePreferences();
                            vm.Save();
                            vm.Redraw();
                        }), Btn("恢复默认", () => { Data.Wallpaper = ""; vm.ApplyGamePreferences(); vm.Save(); vm.Redraw(); })),
                        Hint("支持 PNG、JPEG 和 WebP。")));
                break;
            case Route.DownloadSettings:
                var workers = new Slider { Minimum = 1, Maximum = 12, TickFrequency = 1, IsSnapToTickEnabled = true, Value = Data.Parallelism };
                var count = Text(Data.Parallelism.ToString());
                workers.ValueChanged += (_, _) => { Data.Parallelism = (int)workers.Value; count.Text = Data.Parallelism.ToString(); };
                workers.PointerCaptureLost += (_, _) => vm.Save();
                workers.LostFocus += (_, _) => vm.Save();
                Add(SectionBox("下载",
                    Setting("文件下载源", "下载游戏文件时使用的服务器。", Text("Minecraft 官方源")),
                    Setting("版本列表源", "获取可安装的游戏版本时使用的服务器。", Text("Minecraft 官方源")),
                    Setting("最大线程数", "线程越多下载越快，但过高会让下载时卡顿。", Pair(workers, count)),
                    Setting("下载目标文件夹", vm.Root, Nav("文件夹列表", Route.Instances))),
                    SectionBox("社区资源", Setting("资源来源", "浏览、安装和收藏社区资源。", Nav("Modrinth", Route.Mod)),
                        Setting("任务管理", "查看下载进度和历史记录。", Nav("任务管理", Route.Tasks))));
                break;
            case Route.BackupSettings:
                Add(Card(Caption("游戏存档", "在存档页按世界创建还原点，还原后可在游戏中选择副本。"),
                    Row(Nav("管理存档", Route.Saves), Nav("还原点", Route.Backups))),
                    Card(Caption("启动器配置", DesktopPaths.Config),
                        Row(AsyncBtn("备份设置", () => vm.Job("备份设置", (_, ct) =>
                            LibraryFiles.Backup(DesktopPaths.Config, Path.Combine(DesktopPaths.Data, "exports"), ct))),
                            Btn("打开备份目录", () => Open(Path.Combine(DesktopPaths.Data, "exports"))))));
                break;
            case Route.System:
                Add(SectionBox("启动器", Setting("缓存文件夹", DesktopPaths.Cache, Btn("打开文件夹", () => Open(DesktopPaths.Cache))),
                    Setting("设置文件", "导出当前设置以便备份或迁移。", Nav("备份与还原", Route.BackupSettings))),
                    Card(Caption("桌面会话", DesktopTarget.Current.Session),
                    Hint(System.Runtime.InteropServices.RuntimeInformation.OSDescription)),
                    Card(Caption("启动器目录", DesktopPaths.Data),
                        Row(Btn("配置", () => Open(DesktopPaths.Config)), Btn("数据", () => Open(DesktopPaths.Data)),
                            Btn("缓存", () => Open(DesktopPaths.Cache)))),
                    Nav("应用日志", Route.Logs));
                break;
            case Route.Experiments:
                Add(SectionBox("启动性能", Setting("启动性能分析", "在启动日志中记录从点击启动到创建游戏进程的用时。",
                    Toggle("启动性能分析", Data.Timing, v => Data.Timing = v))));
                if (DesktopTarget.Current.Linux)
                    Add(Card(Caption("原生 Wayland", "在 Wayland 会话中以 --wayland 参数启动进行验证。默认使用 X11 或 XWayland。")),
                        Card(Caption("软件渲染", "在 X11 下用 --software 参数启动，适合虚拟机或图形加速不可用的环境。")));
                break;
            case Route.Language:
                var sample = Stack();
                void Preview()
                {
                    sample.Children.Clear();
                    var text = PCLCS.LauncherText.Get("选择一个游戏实例，然后点击「启动游戏」。", Data.Language);
                    sample.Children.Add(Badge("示例文本"));
                    sample.Children.Add(Banner(Route.Language, Data.Language == "en-US" ? "Welcome to PCL-LF!" : "欢迎使用 PCL-LF！", text));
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
                var result = Stack();
                var ct = Token;
                Add(Card(Caption("PCL Living Fork  ·  " + DesktopTarget.Current.Label, "本地开发分支  ·  仅查看上游发布信息。"),
                    Row(AsyncBtn("检查更新", () => LoadInto(result, async () =>
                    {
                        var release = await Downloads.Json("https://api.github.com/repos/DDZmumo/PCL-Living-Fork/releases/latest", ct);
                        return [Card(Caption((string?)release["tag_name"] ?? "", (string?)release["body"]))];
                    }, ct), true), Btn("发布页", () => Visit(Repository + "/releases")))), result);
                break;
        }
    }

    private void MorePage()
    {
        switch (vm.Page)
        {
            case Route.Agent: AgentSettings(); break;
            case Route.Tools: ToolboxPage(); break;
            case Route.Schematics or Route.Worlds:
                if (vm.Selected is { } game) FilesPage(game);
                else Add(Nav("选择游戏实例", Route.Instances));
                break;
            case Route.Help: HelpPage(); break;
            case Route.Logs:
                var search = Edit("筛选日志");
                var log = Edit("");
                log.AcceptsReturn = log.IsReadOnly = true;
                log.Height = 335;
                log.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
                log.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Top;
                var last = Path.Combine(DesktopPaths.Logs, "latest.log");
                // Keep the previous preview's log readable until the first launch here.
                var legacy = Path.Combine(DesktopPaths.Data, "latest.log");
                if (!File.Exists(last) && File.Exists(legacy)) last = legacy;
                string previous = File.Exists(last) ? string.Join("\n", File.ReadLines(last).TakeLast(500)) : "";
                string raw = vm.Log;
                void Filter() => log.Text = string.Join("\n", raw.Split('\n').Where(l => l.Contains(search.Text ?? "", StringComparison.OrdinalIgnoreCase)));
                search.TextChanged += (_, _) => Filter();
                Filter();
                Add(Pair(search, AsyncBtn("复制", () => Copy(log.Text ?? ""))), log,
                    Row(Btn("实时日志", () => vm.LogVisible = true), Btn("上次启动", () => { raw = previous; Filter(); }),
                        Btn("打开目录", () => Open(Path.GetDirectoryName(last)!))));
                break;
            case Route.Links:
                foreach (var (name, url) in new[] { ("PCL Living Fork", Repository), ("Minecraft", "https://www.minecraft.net/"),
                    ("Modrinth", "https://modrinth.com/"), ("Fabric", "https://fabricmc.net/"), ("Terracotta", "https://github.com/burningtnt/Terracotta") })
                    Add(Card(Pair(Caption(name, url), Btn("访问", () => Visit(url)))));
                break;
            case Route.About: AboutPage(); break;
        }
    }
}
