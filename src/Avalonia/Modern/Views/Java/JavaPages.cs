// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class JavaPages : WorkspacePage
{
    internal JavaPages(WorkspacePages pages) : base(pages) { }

    internal static readonly StringComparer JavaPaths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal Task<string?> PickJava() => DesktopTarget.Current.Windows
        ? Pick("选择 bin/java.exe 或 javaw.exe", "java.exe", "javaw.exe")
        : Pick("选择 bin/java", "java");

    private static GlassPanel JavaPlate(Control content) =>
        new() { Child = content, Padding = new Thickness(20.7, 16.7), CornerRadius = new(16) };

    private (string Filter, Vector Offset)? javaReturn;

    internal void ResetReturn() => javaReturn = null;

    internal void JavaPage(GameSettings? local)
    {
        if (local != null)
        {
            if (vm.Selected is { HasDataDirectory: true } game) Pages.Instances.InstanceJavaPage(game, local);
            else Add(Nav("选择实例", Route.Instances));
            return;
        }
        var ct = Token;
        var owner = vm;
        int expected = vm.Selected?.Java ?? 17;
        viewer.AllowAutoHide = false;
        body.Spacing = 14;
        var catalog = new List<JavaRuntime>();
        var packages = new Dictionary<string, string>(JavaPaths);
        var heroTitle = Text("", 20, true);
        var versions = new WrapPanel();
        var mark = Glyph(Icon(Route.Java));
        mark.Margin = default;
        mark.Width = mark.Height = 24;
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        var icon = Surface(mark, "Picked", 26);
        icon.Width = icon.Height = 52;
        var hero = Leading(icon, Lines(4, heroTitle, versions), 16);
        Add(new GlassPanel { Child = hero, Padding = new Thickness(23, 20), CornerRadius = new(16) });

        bool probing = false;
        bool Busy() => probing || vm.JavaScanning;
        var query = Edit("筛选本机 Java 的版本、发行版、架构或路径");
        var count = Hint("");
        var status = Hint("");
        status.FontSize = 13;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(status, "Java.Status");
        var summary = Text("", 13);
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(summary, "Java.UpdateSummary");
        var results = Lines(14);
        var pending = Lines(8);
        var pendingCard = JavaPlate(pending);
        var typedPath = Edit(DesktopTarget.Current.JavaPathHint, vm.JavaPath);
        AutomationProperties.SetName(typedPath, LauncherText.Get("Java 路径"));
        string lastPath = vm.JavaPath;
        JavaRuntime[] visible = [];
        var slots = new Dictionary<string, Border>(JavaPaths);
        CancellationTokenSource? request = null;
        Button preferred = null!, scan = null!, refresh = null!, import = null!, check = null!, cancel = null!;
        GlassPanel manual = null!;
        var preferredLabel = SingleLine("", 14);

        async Task Choose(string path, bool confirm = false)
        {
            if (ct.IsCancellationRequested || Busy()) return;
            probing = true;
            ShowAvailability();
            try
            {
                var selected = JavaDiscovery.NormalizeExecutable(path);
                if (confirm && !await vm.Confirm("确认导入 Java",
                    "验证时会运行以下程序。请只导入来源可信的 Java。\n" + selected)) return;
                ct.ThrowIfCancellationRequested();
                var runtime = await Task.Run(() => new JavaDiscovery().ProbeAsync(selected, ct), ct);
                if (ct.IsCancellationRequested || vm.JavaScanning) return;
                if (!DesktopTarget.Current.MatchesArchitecture(runtime.Arch))
                    throw new IOException($"此平台需要 {DesktopTarget.Current.JavaArch} Java，检测到 {runtime.Arch}。");
                var next = vm.Runtimes.Where(j => !JavaPaths.Equals(j.Path, runtime.Path)).Prepend(runtime).ToArray();
                if (!vm.PrioritizeJava(next)) return;
                if (runtime.Supports(expected)) vm.ShowMessage = false;
                typedPath.Text = vm.JavaPath;
                vm.Notify(runtime.Supports(expected) ? $"已将 Java {runtime.Major} 设为首选。" :
                    $"已添加 Java {runtime.Major}。当前实例仍需要 Java {expected}。");
            }
            finally
            {
                probing = false;
                if (!ct.IsCancellationRequested) RefreshCatalog();
            }
        }

        async Task Import()
        {
            if (!Busy() && await PickJava() is { } path) await Choose(path);
        }

        Func<Task> apply = () => Choose(typedPath.Text?.Trim() ?? "");
        Enter(typedPath, apply);
        manual = JavaPlate(Pair(typedPath, AsyncBtn("验证并应用", apply)));
        manual.IsVisible = false;
        void ShowManual()
        {
            manual.IsVisible = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested) return;
                typedPath.BringIntoView();
                typedPath.Focus();
                typedPath.SelectAll();
            }, DispatcherPriority.Loaded);
        }

        preferred = JavaPriority(path => Choose(path), Import, ShowManual);
        var arrow = Glyph("M2,5 L10,13 18,5");
        arrow.Width = arrow.Height = 10;
        preferred.Content = Pair(preferredLabel, arrow);
        preferred.HorizontalAlignment = preferred.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var label = Lines(3, Text("启动优先级", 16, true),
            Hint("自动选择第一个兼容的运行时。可在下拉列表中调整顺序。"));
        Task Rescan() => Busy() ? Task.CompletedTask : vm.DetectAsync();
        scan = Symbol(ReloadIcon, "搜索 Java", () => _ = Guard(Rescan));
        var line = Pair(preferred, scan);
        line.ColumnSpacing = 5;
        line.VerticalAlignment = VerticalAlignment.Center;
        var priority = Pair(label, line);
        priority.ColumnSpacing = 16;
        priority.RowDefinitions = new("Auto,Auto");
        priority.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        priority.ColumnDefinitions[1].Width = new GridLength(1.6, GridUnitType.Star);
        priority.SizeChanged += (_, e) =>
        {
            bool stack = e.NewSize.Width < 440;
            Grid.SetColumnSpan(label, stack ? 2 : 1);
            Grid.SetColumnSpan(line, stack ? 2 : 1);
            Grid.SetColumn(line, stack ? 0 : 1);
            Grid.SetRow(line, stack ? 1 : 0);
            priority.RowSpacing = stack ? 10 : 0;
        };
        Add(JavaPlate(priority), manual);

        refresh = AsyncBtn("刷新", Rescan);
        import = AsyncBtn("导入", Import);
        var download = Btn("下载 Java", () =>
        {
            javaReturn = (query.Text ?? "", viewer.Offset);
            vm.Go(Route.JavaDownload);
        });
        AutomationProperties.SetAutomationId(download, "Java.Download");
        download.Classes.Add("emphasis");
        var actions = Row(refresh, import, download);
        actions.Spacing = 8;
        var heading = Pair(Row(Text("本机 Java", 16, true), count), actions);
        heading.RowDefinitions = new("Auto,Auto");
        heading.SizeChanged += (_, e) =>
        {
            bool stack = e.NewSize.Width < 418;
            foreach (var button in actions.Children) button.MinWidth = e.NewSize.Width < 292 ? 0 : 88;
            Grid.SetColumnSpan(heading.Children[0], stack ? 2 : 1);
            Grid.SetRow(actions, stack ? 1 : 0);
            Grid.SetColumn(actions, stack ? 0 : 1);
            Grid.SetColumnSpan(actions, stack ? 2 : 1);
            heading.RowSpacing = stack ? 10 : 0;
        };
        var search = SearchBar(query, () => { Filter(); return Task.CompletedTask; });
        AutomationProperties.SetName(query, LauncherText.Get("筛选本机 Java"));
        AutomationProperties.SetAutomationId(query, "Java.Filter");
        check = AsyncBtn("检查更新", CheckUpdates);
        cancel = Btn("取消检查", ResetUpdates);
        AutomationProperties.SetAutomationId(check, "Java.CheckUpdates");
        AutomationProperties.SetAutomationId(cancel, "Java.CancelCheck");
        ToolTip.SetTip(check, LauncherText.Get("检查列表中同一发行版、Java 主版本、架构和包类型的更新。不会自动安装。"));
        foreach (var command in new[] { check, cancel })
        {
            command.Padding = new Thickness(8, 0);
            command.MinHeight = command.Height = 28;
            command.FontSize = 13;
        }
        var bar = Pair(summary, new Grid { Children = { check, cancel } });
        Add(JavaPlate(Lines(11, heading, search, bar, status)), pendingCard, results);

        void ResetUpdates()
        {
            var previous = request;
            request = null;
            previous?.Cancel();
            foreach (var slot in slots.Values)
            {
                slot.IsVisible = false;
                slot.Child = null;
            }
            summary.Text = LauncherText.Get("检查同一 Java 主版本的更新");
            cancel.IsVisible = false;
            check.IsVisible = true;
            check.IsEnabled = !Busy() && visible.Length > 0;
        }

        async Task CheckUpdates()
        {
            if (Busy() || request != null || visible.Length == 0 || ct.IsCancellationRequested) return;
            ResetUpdates();
            var snapshot = visible;
            using var next = CancellationTokenSource.CreateLinkedTokenSource(ct);
            request = next;
            check.IsVisible = false;
            cancel.IsVisible = true;
            summary.Text = LauncherText.Get("正在检查 Java 更新…");
            try
            {
                using var gate = new SemaphoreSlim(3);
                var updates = new System.Collections.Concurrent.ConcurrentDictionary<string, JavaRuntimePackage>(JavaPaths);
                async Task<(string Label, string Detail, bool Available, bool Current)> Lookup(JavaRuntime runtime)
                {
                    await gate.WaitAsync(next.Token);
                    try
                    {
                        var brand = JavaGraphics.VendorOf(runtime.Vendor);
                        var vendor = runtime.ManagedPackage?.Distribution ?? JavaRuntimeCatalog.Distributions.FirstOrDefault(pair =>
                            pair.Value.Equals(brand.Name, StringComparison.OrdinalIgnoreCase)).Key ?? brand.Key;
                        if (JavaUpdates.ComparisonVersion(runtime.Version) is not { } current ||
                            !JavaRuntimeCatalog.Distributions.ContainsKey(vendor) && !runtime.Vendor.Contains("Debian", StringComparison.OrdinalIgnoreCase))
                            return ("未确认", "版本或发行版信息不足，请重新搜索", false, false);
                        if (MainWindow.JavaInstaller != null || runtime.ManagedPackage != null)
                        {
                            var type = packages[runtime.Path].ToLowerInvariant();
                            string arch = runtime.Arch switch { "amd64" or "x86_64" => "x64", "aarch64" => "arm64", _ => runtime.Arch };
                            var candidates = await JavaSettingsDownloads.SearchAsync(current.Major, arch, vendor, type, next.Token);
                            var match = JavaRuntimeCatalog.CompareUpdates(vendor, arch, type, runtime.Version, candidates);
                            if (match is { State: JavaUpdateState.Available, Package: { } release })
                            {
                                updates[runtime.Path] = release;
                                return (LauncherText.Format("可更新至 {0}", release.Version), runtime.Version + " → " + release.Version, true, false);
                            }
                            return match.State switch
                            {
                                JavaUpdateState.Current => ("已是最新", "已是最新版本", false, true),
                                JavaUpdateState.NoPackage => ("无匹配包", "没有匹配的安装包", false, false),
                                _ => ("未确认", "版本或发行版信息不足，请重新搜索", false, false)
                            };
                        }
                        var latest = await JavaUpdates.Latest(runtime, vendor, next.Token, vm.Services.JavaPackages);
                        if (latest == null || latest.Major != current.Major)
                            return ("无匹配包", "没有匹配的安装包", false, false);
                        if (latest <= current) return ("已是最新", "已是最新版本", false, true);
                        string version = latest.ToString(latest.Revision == 0 ? 3 : 4);
                        return ("可更新至 " + version, runtime.Version + " → " + version, true, false);
                    }
                    catch (OperationCanceledException) when (next.IsCancellationRequested) { throw; }
                    catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or
                        Newtonsoft.Json.JsonException or OperationCanceledException or TimeoutException or ArgumentException)
                    {
                        return ("查询失败", "查询失败，请重试", false, false);
                    }
                    finally { gate.Release(); }
                }
                var states = await Task.WhenAll(snapshot.Select(Lookup));
                if (request != next || next.IsCancellationRequested) return;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    var state = states[i];
                    var slot = slots[snapshot[i].Path];
                    if (updates.TryGetValue(snapshot[i].Path, out var update))
                    {
                        var action = AsyncBtn(state.Label, () => ChooseJavaInstall(update, ct));
                        action.MinHeight = action.Height = 25;
                        action.FontSize = 11.5;
                        action.Padding = new Thickness(7, 0);
                        AutomationProperties.SetAutomationId(action, "Java.DownloadUpdate");
                        slot.Child = action;
                    }
                    else slot.Child = Chip(state.Label, 11.5, state.Available);
                    ToolTip.SetTip(slot, LauncherText.Get(state.Detail));
                    AutomationProperties.SetName(slot, LauncherText.Get(state.Label));
                    slot.IsVisible = true;
                }
                int available = states.Count(s => s.Available), current = states.Count(s => s.Current);
                summary.Text = LauncherText.Format("可更新 {0} · 已是最新 {1} · 未确认 {2}", available, current, states.Length - available - current);
            }
            catch (OperationCanceledException) when (next.IsCancellationRequested) { }
            finally
            {
                if (request == next)
                {
                    request = null;
                    cancel.IsVisible = false;
                    check.IsVisible = true;
                }
            }
        }

        void ShowAvailability()
        {
            bool busy = Busy();
            if (busy)
            {
                preferred.Flyout?.Hide();
                ResetUpdates();
            }
            scan.IsEnabled = refresh.IsEnabled = import.IsEnabled = preferred.IsEnabled = manual.IsEnabled = pendingCard.IsEnabled = !busy;
            check.IsEnabled = !busy && visible.Length > 0;
            preferredLabel.Text = busy ? LauncherText.Get("搜索中 …") : catalog.Count == 0 ?
                LauncherText.Get("未找到 Java，点击以导入已有的 Java") : LauncherText.Format("共有 {0} 个 Java …", catalog.Count);
            heroTitle.Text = catalog.Count > 0 ? LauncherText.Format("已找到 {0} 个 Java", catalog.Count) :
                LauncherText.Get(busy ? "正在搜索本机 Java" : "尚未找到 Java");
            status.Text = LauncherText.Get(probing ? "正在验证 Java……" : vm.JavaScanning ? "正在搜索本机 Java……" :
                pendingCard.IsVisible ? "" : catalog.Count == 0 ? "尚未找到 Java，可以刷新搜索或手动导入。" :
                visible.Length == 0 ? "没有符合筛选条件的 Java。" : "");
            status.IsVisible = !string.IsNullOrEmpty(status.Text);
        }

        void Filter()
        {
            var words = (query.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            bool Matches(string text) => words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            visible = catalog.Where(j => Matches($"Java {j.Major} {packages[j.Path]} {j.Version} {j.Vendor} " +
                $"{JavaGraphics.VendorOf(j.Vendor).Name} {j.Machine} {j.Arch} {JavaGraphics.ArchitectureLabel(j.Arch)} {j.Path}")).ToArray();
            ResetUpdates();
            slots.Clear();
            results.Children.Clear();
            count.Text = catalog.Count == 0 ? "" : visible.Length == catalog.Count ? LauncherText.Format("{0} 个", catalog.Count) :
                LauncherText.Format("{0} / {1} 个", visible.Length, catalog.Count);
            foreach (var group in visible.GroupBy(j => j.Major).OrderByDescending(g => g.Key))
            {
                var range = JavaGraphics.MinecraftRange(group.Key);
                var note = Hint(range == "" ? LauncherText.Format("{0} 个", group.Count()) :
                    LauncherText.Format("{0} 个 · 适用于 {1}", group.Count(), range));
                var title = Leading(Text("Java " + group.Key, 16, true), note, 10);
                title.Margin = new Thickness(0, 0, 0, 4);
                var rows = Lines(0, title);
                AutomationProperties.SetAutomationId(rows, "Java.Group." + group.Key);
                foreach (var runtime in group)
                {
                    if (rows.Children.Count > 1)
                    {
                        var separator = Divider();
                        separator.Margin = new Thickness(56, 0, 0, 0);
                        rows.Children.Add(separator);
                    }
                    var slot = new Border { IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetAutomationId(slot, "Java.UpdateStatus");
                    slots.Add(runtime.Path, slot);
                    rows.Children.Add(JavaInstalledRow(runtime, packages[runtime.Path], slot));
                }
                results.Children.Add(JavaPlate(rows));
            }

            pending.Children.Clear();
            foreach (var path in vm.UnconfirmedJavaPaths.Where(Matches))
            {
                if (pending.Children.Count == 0)
                    pending.Children.Add(Lines(3, Text("待确认", 16, true), Hint("以下路径来自 WPF 的 Java 列表。确认来源后才能验证并导入。")));
                var name = SingleLine(path, 13);
                ToolTip.SetTip(name, path);
                var verify = AsyncBtn("确认导入", () => Choose(path, confirm: true));
                AutomationProperties.SetAutomationId(verify, "Java.ConfirmImport");
                pending.Children.Add(Pair(name, verify));
            }
            pendingCard.IsVisible = pending.Children.Count != 0;
            ShowAvailability();
        }

        void RefreshCatalog()
        {
            catalog.Clear();
            catalog.AddRange(vm.Runtimes.DistinctBy(j => j.Path, JavaPaths));
            packages.Clear();
            foreach (var java in catalog) packages[java.Path] = WorkspaceData.IsJdk(java) ? "JDK" : "JRE";
            versions.Children.Clear();
            foreach (var group in catalog.GroupBy(j => j.Major).OrderByDescending(g => g.Key))
            {
                var chip = Chip($"Java {group.Key} × {group.Count()}", 12, versions.Children.Count == 0);
                chip.Margin = new Thickness(0, 0, 6, 0);
                chip.CornerRadius = new CornerRadius(10);
                chip.Padding = new Thickness(9, 2);
                chip.Height = 20;
                versions.Children.Add(chip);
            }
            versions.IsVisible = versions.Children.Count != 0;
            if (JavaPaths.Equals(typedPath.Text, lastPath)) typedPath.Text = vm.JavaPath;
            lastPath = vm.JavaPath;
            ToolTip.SetTip(preferred, string.IsNullOrWhiteSpace(lastPath) ? null : lastPath);
            Filter();
        }

        bool queued = false;
        void CatalogChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(Workbench.Runtimes) or nameof(Workbench.JavaPath) or
                nameof(Workbench.JavaScanning) or nameof(Workbench.UnconfirmedJavaPaths)) || queued || ct.IsCancellationRequested) return;
            // ResolveJava publishes the selected path after Runtimes. Render both together
            // without rebuilding the document, losing the filter or closing a reordered list.
            queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                queued = false;
                if (!ct.IsCancellationRequested) RefreshCatalog();
            });
        }
        owner.PropertyChanged += CatalogChanged;
        ct.Register(() => owner.PropertyChanged -= CatalogChanged);
        if (javaReturn is { } previous)
        {
            javaReturn = null;
            query.Text = previous.Filter;
            Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested) return;
                viewer.UpdateLayout();
                viewer.Offset = previous.Offset;
            }, DispatcherPriority.Background);
        }
        query.TextChanged += (_, _) => Filter();
        RefreshCatalog();
    }

    private Grid JavaInstalledRow(JavaRuntime runtime, string kind, Border update)
    {
        var vendor = JavaGraphics.VendorOf(runtime.Vendor);
        var logo = new Image { Source = vendor.Logo, Width = 40, Height = 40 };
        AutomationProperties.SetName(logo, vendor.Name);
        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center };
        string version = string.IsNullOrWhiteSpace(runtime.Version) ? LauncherText.Get("版本待检测") : runtime.Version;
        var versionRun = new Run("   " + version) { FontSize = 13 };
        versionRun.Bind(TextElement.ForegroundProperty, new DynamicResourceExtension("Muted"));
        title.Inlines!.Add(new Run(vendor.Name) { FontSize = 14.5, FontWeight = FontWeight.SemiBold });
        title.Inlines!.Add(versionRun);
        ToolTip.SetTip(title, vendor.Name + "   " + version);
        var header = Pair(title, update);
        header.RowDefinitions = new("Auto,Auto");
        header.SizeChanged += (_, e) =>
        {
            bool stack = e.NewSize.Width < 330;
            Grid.SetColumn(update, stack ? 0 : 1);
            Grid.SetRow(update, stack ? 1 : 0);
            update.HorizontalAlignment = HorizontalAlignment.Left;
            header.ColumnSpacing = stack ? 0 : 8;
            header.RowSpacing = stack && update.IsVisible ? 4 : 0;
        };
        var tags = new WrapPanel();
        var arch = JavaGraphics.ArchitectureLabel(runtime.Arch);
        string machine = runtime.Machine.Contains("OpenJ9", StringComparison.OrdinalIgnoreCase) ? "OpenJ9" :
            runtime.Machine.Contains("OpenJDK", StringComparison.OrdinalIgnoreCase) ? "HotSpot" : runtime.Machine;
        foreach (var value in new[] { kind, arch, machine }.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            var label = Text(value, 11.5);
            label.Margin = new Thickness(7, 1, 7, 2);
            bool warn = value == arch && !DesktopTarget.Current.MatchesArchitecture(runtime.Arch);
            label.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(warn ? "WarningInk" : "Muted"));
            var tint = Surface(new Border(), warn ? "WarningInk" : "Ink", 6, false);
            tint.Opacity = warn ? .15 : .08;
            var tag = new Grid { Margin = new Thickness(0, 0, 6, 0), Children = { tint, label } };
            if (warn) ToolTip.SetTip(tag, $"此平台需要 {DesktopTarget.Current.JavaArch} Java。");
            tags.Children.Add(tag);
        }
        var folder = Path.GetDirectoryName(runtime.Path) ?? runtime.Path;
        var path = SingleLine(folder, 11.5);
        path.Classes.Add("muted");
        path.Opacity = .85;
        ToolTip.SetTip(path, runtime.Path);
        AutomationProperties.SetAutomationId(path, "Java.Path");
        var labels = Lines(5, header, tags, path);
        labels.Margin = new Thickness(0, 10);
        var open = Symbol(Filled(LegacyBaseIcons.IconButtonOpen), "打开 Java 所在文件夹", () => vm.Services.Files.OpenFolder(folder));
        open.Width = open.Height = 36;
        var buttons = Row(open);
        buttons.Spacing = 0;
        if (runtime.ManagedPackage != null)
        {
            var remove = Symbol(Filled(LegacyBaseIcons.IconButtonDelete), "卸载此 Java", () => _ = Guard(() => RemoveManagedJava(runtime)));
            remove.Width = remove.Height = 36;
            buttons.Children.Add(remove);
        }
        var row = Pair(Leading(logo, labels, 16), buttons);
        row.ColumnSpacing = 12;
        row.MinHeight = 72;
        AutomationProperties.SetAutomationId(row, "Java.Installed");
        AutomationProperties.SetName(row, $"{vendor.Name} {version}\n{runtime.Path}");
        return row;
    }
}
