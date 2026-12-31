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
            var visibility = Choice(["游戏启动后隐藏，游戏退出后自动关闭", "游戏启动后隐藏，游戏退出后重新打开",
                "游戏启动后最小化", "游戏启动后仍保持不变"], (Data.Visibility ?? (Data.Minimize ? 3 : 4)) - 1, i => Data.Visibility = i + 1);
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
            var mode = Choice(["全屏", "默认", "与启动器尺寸一致", "自定义尺寸"], Data.Fullscreen ? 0 : Data.WindowMode,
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
                Setting("检查模组依赖", "启动前检查 Fabric 模组的依赖情况。", Toggle("检查模组依赖", vm.CheckMods, v => { vm.CheckMods = v; Reveal(dependencies, v); })),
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

    private static readonly StringComparer JavaPaths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private JavaRuntime? importedInstanceJava;

    private void JavaPage(GameSettings? local)
    {
        if (local != null)
        {
            if (vm.Selected is { HasDataDirectory: true } game) InstanceJavaPage(game, local);
            else Add(Nav("选择实例", Route.Instances));
            return;
        }
        var ct = Token;
        var instance = vm.Selected;
        int expected = vm.Selected?.Java ?? 17;
        string path = string.IsNullOrEmpty(local?.Java) ? vm.JavaPath : local.Java;
        long choiceRevision = 0;
        bool probing = false;
        async Task Choose(string selected)
        {
            ct.ThrowIfCancellationRequested();
            long revision = ++choiceRevision;
            probing = false;
            if (OperatingSystem.IsWindows() && (selected.StartsWith(@"\\") || selected.StartsWith("//")))
                throw new IOException("请选择本机 Java。");
            JavaRuntime runtime;
            probing = true;
            try { runtime = await new JavaDiscovery().ProbeAsync(selected, ct); }
            catch (Exception) when (revision != choiceRevision || ct.IsCancellationRequested) { return; }
            finally { if (revision == choiceRevision) probing = false; }
            if (revision != choiceRevision) return;
            ct.ThrowIfCancellationRequested();
            if (!DesktopTarget.Current.MatchesArchitecture(runtime.Arch))
                throw new IOException($"此平台需要 {DesktopTarget.Current.JavaArch} Java，检测到 {runtime.Arch}。");
            if (local == null)
            {
                // An imported runtime for another Minecraft version still belongs in the global list.
                var next = vm.Runtimes.Where(j => !JavaPaths.Equals(j.Path, runtime.Path)).Prepend(runtime).ToArray();
                if (!vm.PrioritizeJava(next)) return;
            }
            else
            {
                if (!ReferenceEquals(instance, vm.Selected)) return;
                if (!runtime.Supports(expected)) throw new IOException($"检测到 Java {runtime.Major}，此实例需要 Java {expected}。");
                var previous = local.Java;
                local.Java = runtime.Path;
                if (!vm.TrySave()) { local.Java = previous; return; }
                importedInstanceJava = runtime;
            }
            if (runtime.Supports(expected)) vm.ShowMessage = false;
            vm.Redraw();
            vm.Notify(local != null ? $"此实例已选择 Java {expected}。" : runtime.Supports(expected) ?
                $"已将 Java {runtime.Major} 设为首选。" : $"已添加 Java {runtime.Major}。当前实例仍需要 Java {expected}。");
        }
        viewer.AllowAutoHide = false;
        body.Spacing = 14;
        var runtimes = vm.Runtimes.DistinctBy(j => j.Path, JavaPaths).ToList();
        // The settings page can open before the first discovery has finished.
        // Wait until ResolveJava has also run before rendering the selected card.
        if (runtimes.Count == 0)
        {
            var owner = vm;
            void OnDiscovery(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName != nameof(Workbench.Runtimes) || owner.Runtimes.Count == 0) return;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!ct.IsCancellationRequested && !probing) owner.Redraw(); });
            }
            owner.PropertyChanged += OnDiscovery;
            ct.Register(() => owner.PropertyChanged -= OnDiscovery);
        }
        if (vm.SelectedJava is { } external && runtimes.All(j => !JavaPaths.Equals(j.Path, external.Path))) runtimes.Add(external);
        if (importedInstanceJava is { } cached && JavaPaths.Equals(local?.Java, cached.Path) &&
            runtimes.All(j => !JavaPaths.Equals(j.Path, cached.Path)) && File.Exists(cached.Path)) runtimes.Add(cached);
        var chosen = runtimes.FirstOrDefault(j => JavaPaths.Equals(j.Path, path));
        var kind = runtimes.ToDictionary(j => j.Path, j => WorkspaceData.IsJdk(j) ? "JDK" : "JRE", JavaPaths);
        string title = runtimes.Count == 0 ? "尚未找到 Java" : $"已找到 {runtimes.Count} 个 Java";
        var chips = new WrapPanel();
        foreach (var group in runtimes.GroupBy(j => j.Major).OrderByDescending(g => g.Key))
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

        Action? reordered = null;
        var preferred = JavaPriority(local, runtimes, Choose, Import, () => reordered?.Invoke());
        var arrow = Glyph("M2,5 L10,13 18,5");
        arrow.Width = arrow.Height = 10;
        var preferredLabel = SingleLine(local is { Java: "" } ? "跟随全局设置" :
            chosen != null ? $"{JavaGraphics.VendorOf(chosen.Vendor).Name}  {chosen.Version}" :
            local != null ? File.Exists(local.Java) ? "已手动指定 Java" : "指定路径不可用，点击重新选择" :
            runtimes.Count == 0 ? "未找到 Java，点击以导入已有的 Java" : $"共有 {runtimes.Count} 个 Java …", 13);
        preferred.Content = Pair(preferredLabel, arrow);
        preferred.HorizontalAlignment = preferred.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTip.SetTip(preferred, path);
        var label = Stack(Text(local == null ? "启动优先级" : "实例 Java", 15, true),
            Hint(local == null ? "自动选择第一个兼容的运行时。可在下拉列表中调整顺序。" :
                $"此实例需要 Java {expected} {DesktopTarget.Current.JavaArch}，选择仅对当前实例生效。"));
        label.Spacing = 5;
        Button scan = null!, refresh = null!;
        var import = AsyncBtn("导入", Import);
        var scanStatus = Hint("正在搜索本机 Java……");
        scanStatus.IsVisible = false;
        async Task Rescan()
        {
            if (scanStatus.IsVisible) return;
            long revision = ++choiceRevision;
            probing = false;
            scanStatus.IsVisible = true;
            scan.IsEnabled = refresh.IsEnabled = import.IsEnabled = preferred.IsEnabled = false;
            try
            {
                await vm.DetectAsync();
                if (revision == choiceRevision && !ct.IsCancellationRequested) vm.Redraw();
            }
            finally
            {
                scanStatus.IsVisible = false;
                scan.IsEnabled = refresh.IsEnabled = import.IsEnabled = preferred.IsEnabled = true;
            }
        }
        scan = Symbol(ReloadIcon, "搜索 Java", () => _ = Guard(Rescan));
        refresh = AsyncBtn("刷新", Rescan);
        var line = Pair(preferred, scan);
        line.ColumnSpacing = 5;
        var priority = Pair(label, line);
        priority.MinHeight = 76;
        priority.ColumnDefinitions[0].Width = new GridLength(3, GridUnitType.Star);
        priority.ColumnDefinitions[1].Width = new GridLength(5, GridUnitType.Star);
        Add(new GlassPanel { Padding = new Thickness(21, 15), Child = Stack(priority, scanStatus) });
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
            try
            {
                updates.Clear();
                Filter();
                var snapshot = visible;
                var found = new Dictionary<string, string>(JavaPaths);
                int checkedCount = 0;
                foreach (var runtime in snapshot)
                {
                    checkToken.Token.ThrowIfCancellationRequested();
                    var vendor = JavaGraphics.VendorOf(runtime.Vendor);
                    try
                    {
                        var latest = await JavaUpdates.Latest(runtime, vendor.Key, checkToken.Token);
                        if (latest == null || JavaUpdates.ParseVersion(runtime.Version) is not { } current || latest.Major != current.Major) continue;
                        checkedCount++;
                        if (latest > current) found[runtime.Path] = "可更新至 " + latest.ToString(latest.Revision == 0 ? 3 : 4);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException or Newtonsoft.Json.JsonException or TaskCanceledException)
                    {
                        checkToken.Token.ThrowIfCancellationRequested();
                    }
                }
                checkToken.Token.ThrowIfCancellationRequested();
                updates = found;
                summaryLabel.Text = checkedCount == 0 ? "没有可用的更新信息。" :
                    $"已检查 {checkedCount} / {snapshot.Length} 个 Java，{updates.Count} 个可更新。";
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
                string context = $"Java {j.Major} {kind[j.Path]} {j.Version} {j.Vendor} {JavaGraphics.VendorOf(j.Vendor).Name} {j.Machine} {j.Arch} {JavaGraphics.ArchitectureLabel(j.Arch)} {j.Path}";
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
                    bool compatible = runtime.Supports(expected);
                    bool canChoose = local == null ? DesktopTarget.Current.MatchesArchitecture(runtime.Arch) : compatible;
                    bool current = JavaPaths.Equals(path, runtime.Path) && compatible;
                    string machine = runtime.Machine.Contains("OpenJ9", StringComparison.OrdinalIgnoreCase) ? "OpenJ9" :
                        runtime.Machine.Contains("OpenJDK") ? "HotSpot" : runtime.Machine;
                    foreach (var part in new[] { kind[runtime.Path], JavaGraphics.ArchitectureLabel(runtime.Arch), machine,
                        current ? "使用中" : !canChoose ? "不兼容" : compatible ? "兼容" : "" }.Where(v => v != ""))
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
                    var select = AsyncBtn(local == null ? "首选" : "选择", () => Choose(runtime.Path));
                    select.IsEnabled = canChoose && (!current || local is { Java: "" });
                    ToolTip.SetTip(select, canChoose ? local == null ? "提高在同版本 Java 中的优先级" : "仅对此实例生效。" :
                        $"需要 Java {expected} {DesktopTarget.Current.JavaArch}。");
                    var open = Symbol(Icon(Route.Instances), "打开 Java 所在文件夹", () => DesktopPaths.OpenFolder(folder));
                    var row = Pair(Leading(logo, labels, 16), Row(select, open));
                    row.MinHeight = 72;
                    rows.Children.Add(row);
                }
                results.Children.Add(new GlassPanel { Child = rows, Padding = new Thickness(21, 16) });
            }
            if (results.Children.Count == 0) results.Children.Add(Hint(runtimes.Count == 0 ?
                "尚未找到 Java，可以刷新搜索或手动导入。" : "没有符合筛选条件的 Java。"));
        }
        query.TextChanged += (_, _) => { request?.Cancel(); updates.Clear(); summaryLabel.Text = defaultSummary; Filter(); };
        reordered = () =>
        {
            choiceRevision++;
            probing = false;
            path = vm.JavaPath;
            chosen = vm.SelectedJava;
            if (chosen != null) preferredLabel.Text = $"{JavaGraphics.VendorOf(chosen.Vendor).Name}  {chosen.Version}";
            ToolTip.SetTip(preferred, path);
            Filter();
        };
        Filter();
        var downloads = new StackPanel { IsVisible = false };
        bool downloadsOpen = false;
        var actions = Row(refresh, import, Btn("下载 Java", () =>
        {
            if (downloads.Children.Count == 0) downloads.Children.Add(JavaDownloadSettings(expected));
            downloadsOpen = !downloadsOpen;
            Reveal(downloads, downloadsOpen);
            if (downloadsOpen) Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!ct.IsCancellationRequested && downloadsOpen) downloads.BringIntoView();
            });
        }));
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
        Add(card, downloads, results);
        var input = Edit(DesktopTarget.Current.JavaPathHint, path);
        Task Apply() => Choose(input.Text?.Trim() ?? "");
        Enter(input, Apply);
        Add(Card(Pair(input, AsyncBtn("验证并应用", Apply))));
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
            case Route.Schematics or Route.Worlds:
                if (vm.Selected is { } game) FilesPage(game);
                else if (vm.Page == Route.Worlds) Add(AsyncBtn("种子地图", ShowSeedAsync, true), Nav("选择游戏实例", Route.Instances));
                else Add(Nav("选择游戏实例", Route.Instances));
                break;
            case Route.Help: HelpPage(); break;
            case Route.Logs: LogsPage(); break;
            case Route.Links: LinksPage(); break;
            case Route.About: AboutPage(); break;
        }
    }
}
