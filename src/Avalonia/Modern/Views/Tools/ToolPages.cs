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
    internal ToolPages(WorkspacePages pages) : base(pages) { }

    internal Task MoveToTrash(string path, CancellationToken token) => vm.Services.Files.MoveToTrash(path, token);

    internal async Task CleanLogs()
    {
        RequireIdle();
        var ct = Token;
        var roots = vm.Versions.Where(v => v.HasDataDirectory).Select(v => v.Data).Prepend(vm.Root)
            .Where(Directory.Exists).Select(Path.GetFullPath).Distinct().ToArray();
        var cutoff = DateTime.UtcNow.AddDays(-30);
        var files = await Task.Run(() =>
        {
            var candidates = new List<string>();
            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                var logs = new DirectoryInfo(Path.Combine(root, "logs"));
                if (!logs.Exists || logs.LinkTarget != null) continue;
                foreach (var log in logs.EnumerateFiles("*.log.gz"))
                    if (log.LinkTarget == null && log.LastWriteTimeUtc < cutoff)
                        candidates.Add(log.FullName);
            }
            return candidates;
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (files.Count == 0) { vm.Notify("没有找到超过 30 天的游戏压缩日志。"); return; }
        if (!await vm.Confirm("清理游戏垃圾", $"将当前游戏目录内 {files.Count} 个超过 30 天的压缩日志移入回收站？存档、模组和资源包会保留。")) return;
        ct.ThrowIfCancellationRequested();
        RequireIdle();
        await vm.Job("清理游戏垃圾", async (progress, token) =>
        {
            int done = 0;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var info = new FileInfo(file);
                bool skip = !info.Exists || info.Directory?.LinkTarget != null || info.LinkTarget != null || info.LastWriteTimeUtc >= cutoff;
                if (!skip) await MoveToTrash(file, token);
                progress.Report(new(++done, files.Count, skip ? "已跳过 " + info.Name : info.Name)
                    { RemainingFiles = files.Count - done, CountsFiles = true });
            }
        }, retryable: false, access: JobAccess.Cleanup);
    }

    internal async Task CleanManagedMemory()
    {
        Pages.Downloads.ClearCache();
        long before = GC.GetTotalMemory(false);
        long after = await Task.Run(() => GC.GetTotalMemory(true));
        vm.Notify($"已清理启动器缓存，释放约 {Math.Max(0, before - after) / 1048576d:0.0} MB 托管内存。");
    }

    internal void ToolboxPage()
    {
        var ct = Token;
        var luck = Btn("今日人品", () =>
        {
            var score = LegacyDailyLuck.Score(DateTime.Now, Environment.MachineName + "/" + Environment.UserName);
            vm.Notify($"你今天的人品值是：{score}" + LegacyDailyLuck.Description(score));
        });
        ToolTip.SetTip(luck, "看看今天的运气。同一天、同一设备的结果保持一致。");
        var optimize = AsyncBtn("内存优化", CleanManagedMemory);
        ToolTip.SetTip(optimize, "清理启动器缓存并回收托管内存");
        var cleanup = AsyncBtn("清理游戏垃圾", CleanLogs);
        ToolTip.SetTip(cleanup, "检查超过 30 天的游戏压缩日志，确认后移入回收站");
        cleanup.Classes.Add("toolWarning");
        // The WPF switch starts another Windows executable and shuts down this host.
        // Keep the same destination, but require an explicit browser choice here.
        var surprise = AsyncBtn("千万别点", async () =>
        {
            if (await vm.Confirm("千万别点", "这个彩蛋会带你认识 PCL 共生版。当前版本只会打开它的 GitHub 项目页，不会下载或运行程序，也不会退出启动器。\n\n要在浏览器中打开吗？") &&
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
            if (!ct.IsCancellationRequested && selected.FirstOrDefault()?.TryGetLocalPath() is { } path) folder.Text = path;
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
                    if (File.Exists(path) || Directory.Exists(path)) throw new IOException("已有同名文件，请更换文件名。");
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

        string suggested = "";
        url.TextChanged += (_, _) =>
        {
            if (string.IsNullOrEmpty(filename.Text) || filename.Text == suggested)
                filename.Text = suggested = LegacyToolboxDownloadSession.SuggestName(url.Text);
            Validate();
        };
        folder.TextChanged += (_, _) =>
        {
            ToolTip.SetTip(folder, folder.Text);
            Validate();
        };
        folder.LostFocus += (_, _) =>
        {
            if (ct.IsCancellationRequested || !open.IsEnabled) return;
            Data.DownloadFolder = folder.Text!.Trim();
            vm.Save();
        };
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
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("已有同名文件，请更换文件名。");
            int workers = Data.Parallelism;
            Data.DownloadFolder = location;
            vm.Save();
            url.Text = filename.Text = "";
            await vm.Job("下载 " + name, (p, token) => ToolboxDownload.Shared.Save(address, location, name, workers, p, token));
            if (!ct.IsCancellationRequested && !File.Exists(path) && string.IsNullOrEmpty(url.Text) && string.IsNullOrEmpty(filename.Text))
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
