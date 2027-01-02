// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform.Storage;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class ToolPages : WorkspacePage
{
    internal ToolPages(WorkspacePages pages) : base(pages)
    {
        if (vm.Services.MemoryOptimization is { } memory) StartOptimization = memory.TryStart;
    }

    internal Func<CancellationToken, Task<MemoryOptimizationResult>?>? StartOptimization { get; set; }

    internal Task MoveToTrash(string path, CancellationToken token) => vm.Services.Files.MoveToTrash(path, token);

    private bool cleanupActive;

    internal async Task CleanGameFiles()
    {
        if (cleanupActive || TopLevel.GetTopLevel(deck) is not MainWindow owner) return;
        var page = Token;
        bool Busy() => vm.Running || vm.Launching || vm.Working || vm.Scanning;
        if (Busy()) { vm.Notify(LauncherText.Get("请先关闭游戏，并等待启动和下载任务结束。")); return; }
        cleanupActive = true;
        try
        {
            string[] Roots() => vm.Services.Bundle == null ? Data.Folders.Prepend(vm.Root).ToArray() : [vm.Root];
            var roots = Roots();
            string cache = Data.CacheFolder;
            var plan = await Task.Run(() => ToolboxCleanup.Scan(roots, cache, page), page);
            page.ThrowIfCancellationRequested();
            if (plan.Count == 0)
            {
                vm.Notify(plan.Skipped == 0 ? "未找到可清理的游戏文件。" : $"没有可清理的文件，已跳过 {plan.Skipped} 项。");
                return;
            }
            string warning = "清理已添加游戏目录中的日志、崩溃报告和可重建临时文件。\n存档、模组、配置、截图及自定义缓存目录将保留。";
            var message = MessageText(LauncherText.Get(warning) +
                $"\n\n将 {plan.Count} 个文件移入回收站，共 {MeloongCore.StringUtils.FormatByteSize(plan.Bytes)}。");
            if (!await owner.ShowPanelAsync("清理游戏垃圾", message, "清理", cancellation: page)) return;
            page.ThrowIfCancellationRequested();
            if (Busy() || !roots.SequenceEqual(Roots()) || cache != Data.CacheFolder)
            {
                vm.Notify("游戏目录或任务状态已改变，本次清理已停止。");
                return;
            }
            (int Moved, long Bytes, int Skipped)? result = null;
            var shell = vm.Services.Files;
            await vm.Job("清理游戏垃圾", async (progress, token) =>
            {
                result = await plan.MoveToTrashAsync(shell, progress, token);
            }, retryable: false, access: JobAccess.Cleanup);
            if (page.IsCancellationRequested || result is not { } summary) return;
            string report = $"已将 {summary.Moved} 个文件移入回收站，共 {MeloongCore.StringUtils.FormatByteSize(summary.Bytes)}。";
            if (summary.Skipped > 0) vm.Notify(report + $"已跳过 {summary.Skipped} 项。");
            else vm.Notify(report, GlassToastKind.Success);
        }
        finally { cleanupActive = false; }
    }

    private async Task OptimizeMemory()
    {
        var page = Token;
        page.ThrowIfCancellationRequested();
        if (StartOptimization is not { } start)
        {
            Pages.Downloads.ClearCache();
            long before = GC.GetTotalMemory(false);
            long after = await Task.Run(() => GC.GetTotalMemory(true), page);
            if (!page.IsCancellationRequested)
                vm.Notify($"已清理启动器缓存，释放约 {Math.Max(0, before - after) / 1048576d:0.0} MB 托管内存。");
            return;
        }

        var operation = start(page);
        if (operation == null) { vm.Notify(LauncherText.Get("内存优化尚未结束，请稍等！")); return; }
        vm.Notify(LauncherText.Get("正在进行内存优化……"));
        try
        {
            var result = await operation;
            if (!page.IsCancellationRequested)
                vm.Notify(LauncherText.Format("内存优化完成，目前可用 {0}，增加约 {1}。",
                    MeloongCore.StringUtils.FormatByteSize(result.Available),
                    MeloongCore.StringUtils.FormatByteSize(result.Released)), GlassToastKind.Success);
        }
        catch (OperationCanceledException)
        {
            if (!page.IsCancellationRequested) vm.Notify(LauncherText.Get("已取消内存优化。"));
        }
        catch (Exception error)
        {
            if (!page.IsCancellationRequested)
                vm.Notify(LauncherText.Get("内存优化未完成") + " · " + error.Message, GlassToastKind.Error);
        }
    }

    private async Task DailyLuck()
    {
        if (TopLevel.GetTopLevel(deck) is not MainWindow owner) return;
        var page = Token;
        var date = DateTime.Now;
        var score = LegacyDailyLuck.Score(date, Environment.MachineName + "/" + Environment.UserName);
        if (score == 0 && !await owner.ShowPanelAsync("今日人品 - 附加使用条款",
            MessageText(LauncherText.Get("在查看结果前，请先同意以下附加使用条款：\r\n\r\n1. 我知晓并了解 PCL 的今日人品功能完全没有出 Bug。\r\n2. PCL 不对使用本软件所间接造成的一切财产损失（如砸电脑等）等负责。")),
            "同意并查看结果", cancellation: page, cancelLabel: "再见")) return;
        var message = MessageText(LauncherText.Get("你今天的人品值是：") + score + LegacyDailyLuck.Description(score));
        if (score < 20) message.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        await owner.ShowPanelAsync(LauncherText.Get("今日人品") + " - " + date.ToString("yyyy'/'M'/'d"),
            message, "我知道了", canCancel: false, cancellation: page);
    }

    internal void ToolboxPage()
    {
        var ct = Token;
        var luck = AsyncBtn("今日人品", DailyLuck);
        ToolTip.SetTip(luck, LauncherText.Get("看看今天的运气；同一天、同一设备的结果保持一致。"));
        // WPF accepts another click to explain that optimization is still running.
        var optimize = StartOptimization != null
            ? Btn("内存优化", () => { _ = Guard(OptimizeMemory); })
            : AsyncBtn("内存优化", OptimizeMemory);
        ToolTip.SetTip(optimize, LauncherText.Get(StartOptimization != null
            ? "整理系统工作集和缓存，需要管理员权限，可能短暂影响系统响应。"
            : "当前平台仅清理启动器缓存并回收托管内存。"));
        var cleanup = AsyncBtn("清理游戏垃圾", CleanGameFiles);
        ToolTip.SetTip(cleanup, LauncherText.Get("清理已添加游戏目录中的日志、崩溃报告和可重建的临时文件。"));
        cleanup.Classes.Add("toolWarning");
        // The WPF switch starts another Windows executable and shuts down this host.
        // Keep the same destination, but require an explicit browser choice here.
        var surprise = AsyncBtn("千万别点", async () =>
        {
            if (TopLevel.GetTopLevel(deck) is MainWindow owner &&
                await owner.ShowPanelAsync("千万别点", MessageText(LauncherText.Get(
                    "这个彩蛋会带你认识 PCL 共生版。当前版本只会打开它的 GitHub 项目页，不会下载或运行程序，也不会退出启动器。\n\n要在浏览器中打开吗？")),
                    "继续", cancellation: ct) &&
                !ct.IsCancellationRequested) Pages.Links.OpenInformationSite(SymbioLauncherSwitch.Repository);
        });
        surprise.Classes.Add("toolDanger");
        // GlassPageLayout.Command replaces the XAML's 35/36 DIP heights and
        // 140 DIP widths with standard commands. Only the folder picker is fixed.
        var actions = new Grid { ColumnSpacing = 15, RowSpacing = 8 };
        foreach (var b in new[] { luck, optimize, cleanup, surprise })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.MinWidth = 88;
            b.Height = 34;
            actions.Children.Add(b);
        }
        void ArrangeActions(int count)
        {
            if (actions.ColumnDefinitions.Count == count) return;
            actions.ColumnDefinitions = new(count switch { 4 => "*,*,*,*", 2 => "*,*", _ => "*" });
            actions.RowDefinitions = new(count switch { 4 => "Auto", 2 => "Auto,Auto", _ => "Auto,Auto,Auto,Auto" });
            for (int i = 0; i < actions.Children.Count; i++)
            {
                Grid.SetColumn(actions.Children[i], i % count);
                Grid.SetRow(actions.Children[i], i / count);
            }
        }
        ArrangeActions(4);
        void FitActions(double available)
        {
            if (available <= 0) return;
            foreach (var command in actions.Children) command.Measure(Size.Infinity);
            double cell = actions.Children.Max(command => command.DesiredSize.Width);
            int fits = (int)((available + actions.ColumnSpacing) / (cell + actions.ColumnSpacing));
            ArrangeActions(fits >= 4 ? 4 : fits >= 2 ? 2 : 1);
        }
        actions.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) FitActions(e.NewSize.Width); };
        var tools = Stack(Text("工具百宝箱", 15, true), actions);
        tools.Spacing = 12;
        body.Margin = new Thickness(0, 10);
        body.Spacing = 16;
        Add(new GlassPanel { Padding = new Thickness(20), CornerRadius = new(14), Child = tools });

        var url = Edit("");
        var folder = Edit("", Path.IsPathFullyQualified(Data.DownloadFolder) ? Data.DownloadFolder : Path.Combine(DesktopPaths.Data, "MyDownload"));
        ToolTip.SetTip(folder, folder.Text);
        var filename = Edit("");
        var pick = AsyncBtn("选择", async () =>
        {
            var selected = await TopLevel.GetTopLevel(deck)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "保存到" });
            if (!ct.IsCancellationRequested && selected.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                folder.Text = path;
                SaveFolder();
            }
        });
        pick.Width = 60;
        pick.MinHeight = pick.Height = 30;
        var start = new Button { Content = LauncherText.Get("开始下载"), MinWidth = 88, Height = 34, Classes = { "slim" } };
        var open = Btn("打开文件夹", () => Open(folder.Text!.Trim()));
        open.MinWidth = 88;
        open.Height = 34;
        start.Margin = new Thickness(0, 0, 12, 0);
        var buttons = new WrapPanel { Children = { start, open } };
        buttons.HorizontalAlignment = HorizontalAlignment.Center;
        buttons.Margin = new Thickness(0, 4, 0, 0);
        var form = Stack(Text("下载自定义文件", 15, true),
            Text("使用 PCL 的多线程下载引擎下载文件。需要登录或不提供直链的网站可能无法下载。", 13));
        form.Spacing = 12;
        Grid.SetIsSharedSizeScope(form, true);
        void Field(string label, TextBox input, Button? button = null)
        {
            input.Height = 38;
            var name = Text(label, 13);
            name.MinWidth = 65;
            Avalonia.Automation.AutomationProperties.SetName(input, label);
            // Preserve the 75 DIP label lane unless a translation needs more room.
            var field = Leading(name, button == null ? input : Pair(input, button), 10);
            field.ColumnDefinitions[0].SharedSizeGroup = "ToolboxLabel";
            form.Children.Add(field);
        }
        Field("下载地址", url);
        Field("保存到", folder, pick);
        Field("文件名", filename);
        var validation = Hint("");
        validation.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("WarningInk"));
        validation.IsVisible = false;
        form.Children.Add(validation);
        form.Children.Add(buttons);
        Add(new GlassPanel { Padding = new Thickness(20), CornerRadius = new(14), Child = form });

        bool showingError = false;
        void Validate()
        {
            if (ct.IsCancellationRequested) return;
            var location = folder.Text?.Trim() ?? "";
            open.IsEnabled = Path.IsPathFullyQualified(location) && !File.Exists(location) && !location.Any(char.IsControl);
            start.IsEnabled = false;
            string? error = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(url.Text))
                {
                    LegacyToolboxDownloadSession.ParseUrl(url.Text);
                    var path = ToolboxDownload.Target(location, filename.Text ?? "");
                    if (Directory.Exists(path)) throw new IOException("保存位置已存在同名文件夹。");
                    start.IsEnabled = !vm.Working;
                    if (vm.Working) error = "请先等待当前任务结束。";
                }
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                error = e.Message;
            }
            if (error != null) validation.Text = LauncherText.Get(error);
            if (showingError == (error != null)) return;
            showingError = error != null;
            Reveal(validation, showingError);
        }

        url.TextChanged += (_, _) =>
        {
            if (string.IsNullOrEmpty(filename.Text))
                filename.Text = LegacyToolboxDownloadSession.SuggestName(url.Text);
            Validate();
        };
        folder.TextChanged += (_, _) =>
        {
            ToolTip.SetTip(folder, folder.Text);
            Validate();
        };
        void SaveFolder()
        {
            if (ct.IsCancellationRequested) return;
            var path = folder.Text?.Trim() ?? "";
            if (path == Data.DownloadFolder || !Path.IsPathFullyQualified(path) || File.Exists(path) || path.Any(char.IsControl)) return;
            Data.DownloadFolder = path;
            vm.Save();
        }
        folder.LostFocus += (_, _) => SaveFolder();
        filename.TextChanged += (_, _) => Validate();
        void BusyChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Workbench.Working)) Validate();
        }
        vm.PropertyChanged += BusyChanged;
        form.DetachedFromVisualTree += (_, _) => vm.PropertyChanged -= BusyChanged;
        if (Pages.Help.TakeDownload() is { } address)
        {
            url.Text = address; // Same validation and explicit Start button as manually entered URLs.
        }
        Validate();

        async Task Start()
        {
            ct.ThrowIfCancellationRequested();
            Validate();
            if (!start.IsEnabled) return;
            var address = url.Text!.Trim();
            var name = filename.Text!;
            var location = folder.Text!.Trim();
            var path = ToolboxDownload.Target(location, name);
            var replace = ToolboxDownload.Replacement.Inspect(path);
            if (replace != null)
            {
                if (TopLevel.GetTopLevel(deck) is not MainWindow owner ||
                    !await owner.ShowPanelAsync("覆盖确认", MessageText(LauncherText.Get("目标文件已存在，下载成功后是否替换？") +
                        "\n\n" + path), "替换", cancellation: ct)) return;
                ct.ThrowIfCancellationRequested();
                if (vm.Working || address != url.Text?.Trim() || name != filename.Text || location != folder.Text?.Trim()) return;
            }
            int workers = Data.Parallelism;
            Data.DownloadFolder = location;
            vm.Save();
            url.Text = filename.Text = "";
            bool saved = false;
            await vm.Job("下载 " + name, async (p, token) =>
            {
                await ToolboxDownload.Shared.Save(address, location, name, workers, p, token, replace);
                saved = true;
            }, retryable: replace == null);
            if (!ct.IsCancellationRequested && !saved && string.IsNullOrEmpty(url.Text) && string.IsNullOrEmpty(filename.Text))
            {
                url.Text = address;
                filename.Text = name;
            }
        }
        start.Click += async (_, _) => await Guard(Start);
        Enter(url, Start);
        Enter(filename, Start);
    }
}
