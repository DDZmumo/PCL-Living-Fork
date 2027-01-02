// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using PCLCS;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;
using static PCLLF.Modern.MultiplayerPages;

namespace PCLLF.Modern;

internal sealed partial class TaskPages : WorkspacePage
{
    internal TaskPages(WorkspacePages pages) : base(pages) { }

    private sealed class TaskMeter
    {
        internal readonly Grid Bar = new() { Height = 4, ClipToBounds = true };
        private readonly ProgressBar busyBar = new() { Height = 4, IsVisible = false };
        private readonly Motion slide;
        private double? last;

        public TaskMeter(string label)
        {
            AutomationProperties.SetName(Bar, label);
            var scale = new ScaleTransform(0, 1);
            var track = new Border { CornerRadius = new(2) };
            track.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassTrack"));
            var fill = new Border { CornerRadius = new(2), RenderTransform = scale, RenderTransformOrigin = new(0, .5, RelativeUnit.Relative) };
            fill.Bind(Border.BackgroundProperty, new DynamicResourceExtension("GlassAccent"));
            Bar.Children.AddRange([track, fill, busyBar]);
            slide = new Motion(Bar, 0, .4, 1, value => scale.ScaleX = Motion.Unit(value));
            Bar.DetachedFromVisualTree += (_, _) => busyBar.IsIndeterminate = false;
        }

        public void Update(double? progress, bool animate, bool busy)
        {
            bool indeterminate = animate && progress == null && busy;
            if (busyBar.IsVisible != indeterminate) busyBar.IsVisible = busyBar.IsIndeterminate = indeterminate;
            if (last == progress || last is double prior && progress is double next && Math.Abs(prior - next) < .0005 && next != 1) return;
            slide.To(progress ?? 0, !animate || progress == null);
            last = progress;
        }
    }

    internal void TaskSidebar(StackPanel tabs)
    {
        var model = vm;
        var jobs = model.JobQueue;
        // The shared rail measures its StackPanel with infinite height. Use the
        // viewport as a floor so short windows can still scroll all four metrics.
        var sidebar = new Grid { RowDefinitions = new("Auto,*") };
        AutomationProperties.SetAutomationId(sidebar, "Tasks.Sidebar");
        sidebar.Bind(Control.MinHeightProperty, new ReflectionBinding("Viewport.Height")
        {
            RelativeSource = new RelativeSource { AncestorType = typeof(ScrollViewer) }
        });
        tabs.Children.Add(sidebar);

        static Viewbox Fit(TextBlock text) => new()
        {
            Child = text, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        static Viewbox Caption(string name)
        {
            var label = SingleLine(name, 12.5);
            label.Classes.Add("muted");
            return Fit(label);
        }

        var total = SingleLine("—", 28, true);
        var meter = new TaskMeter("总进度");
        meter.Bar.Margin = new Thickness(0, 10, 0, 14);
        var percent = Fit(total);
        percent.Margin = new Thickness(0, 2, 0, 0);
        var head = Stack(Caption("总进度"), percent, meter.Bar);
        head.Spacing = 0;
        // The shared sidebar already provides the horizontal insets.
        head.Margin = new Thickness(0, 4, 0, 0);
        ToolTip.SetTip(head, "本轮任务等权计算。当前任务尚未报告进度时显示为 —。");
        sidebar.Children.Add(head);
        var tiles = new UniformGrid { Columns = 1, Rows = 4, Margin = new Thickness(0, 0, 0, 4) };
        Grid.SetRow(tiles, 1);
        sidebar.Children.Add(tiles);

        TextBlock Tile(string id, string name, string tip)
        {
            var value = SingleLine("—", 20, true);
            var labels = Stack(Caption(name), Fit(value));
            labels.Spacing = 2;
            var tile = Surface(labels, "GlassSelected", 10, false);
            tile.Padding = new Thickness(12, 6);
            tile.MinHeight = 52;
            tile.Margin = new Thickness(0, 0, 0, 8);
            ToolTip.SetTip(tile, tip);
            AutomationProperties.SetAutomationId(value, "Tasks." + id);
            tiles.Children.Add(tile);
            return value;
        }
        var download = Tile("Download", "下载速度", "下载器实际收到的数据量");
        var read = Tile("Read", "读取速度", "任务读取和校验文件的数据量");
        var write = Tile("Write", "写入速度", "任务实际写入的数据量");
        var files = Tile("Remaining", "剩余文件", "当前批次尚未处理的文件数");

        long stamp = 0, downloaded = 0, reads = 0, writes = 0;
        DesktopJobItem? sampled = null;
        var core = new FileTaskProgress.IoRateSampler();
        void RefreshTotals()
        {
            var item = jobs.Current;
            var progress = item == null ? 1 : jobs.Overall;
            total.Text = progress is { } value ? value >= 1 ? "100 %" : $"{value * 100:F2} %" : "—";
            meter.Update(progress, Data.Motion && Data.VisualMode != 2, item != null);
            int sharedFiles = FileTaskProgress.ActiveDownloads;
            files.Text = item == null ? "0" : item.Latest?.RemainingFiles is int count ? (count + sharedFiles).ToString() :
                sharedFiles > 0 ? sharedFiles.ToString() : "—";
            if (item == null || sampled != item)
            {
                sampled = item;
                core.Reset();
                stamp = Stopwatch.GetTimestamp();
                downloaded = item?.Bytes.DownloadedBytes ?? 0;
                reads = item?.Bytes.ReadBytes ?? 0;
                writes = item?.Bytes.WrittenBytes ?? 0;
                download.Text = read.Text = write.Text = item == null ? "0 B/s" : "—";
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double seconds = Stopwatch.GetElapsedTime(stamp, now).TotalSeconds;
            if (seconds < .25) return;
            core.Sample();
            string Rate(long bytes, ref long previous, double shared)
            {
                double perSecond = (bytes - previous) / seconds + shared;
                previous = bytes;
                return MeloongCore.StringUtils.FormatByteSize((long)Math.Max(0, perSecond)) + "/s";
            }
            download.Text = Rate(item.Bytes.DownloadedBytes, ref downloaded, core.DownloadPerSecond);
            read.Text = Rate(item.Bytes.ReadBytes, ref reads, core.ReadPerSecond);
            write.Text = Rate(item.Bytes.WrittenBytes, ref writes, core.WritePerSecond);
            stamp = now;
        }

        RefreshTotals();
        model.JobProgressChanged += RefreshTotals;
        Token.Register(() => model.JobProgressChanged -= RefreshTotals);
    }

    internal void TasksPage()
    {
        var model = vm;
        var jobs = model.JobQueue;
        body.Margin = new Thickness(0, 6, 0, 4);
        var poster = new DownloadThreadPoster();
        documentHost.Children.Insert(0, poster.View);
        var empty = Text("当前没有进行中的任务");
        empty.Classes.Add("muted");
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(0, 24, 0, 0);
        AutomationProperties.SetAutomationId(empty, "Tasks.Empty");
        var running = Stack();
        running.Spacing = 12;
        var history = Stack();
        var historyLabel = Text("历史记录", 15, true);
        var clear = TaskCommand(Btn("清空记录", jobs.ClearHistory));
        ToolTip.SetTip(clear, "清空历史记录并关闭失败任务");
        var header = Pair(Disclosure("历史记录", () => history, caption: historyLabel), clear);
        clear.VerticalAlignment = VerticalAlignment.Top;
        clear.Margin = new Thickness(0, 4, 0, 0);
        header.Margin = new Thickness(6, 5, 4, 0);
        body.Children.AddRange([empty, running, header]);

        var active = new Dictionary<DesktopJobItem, (Control Card, Action Update)>();
        var finished = new Dictionary<DesktopJobItem, (Control Card, bool Retry)>();
        bool opened = false;
        var emptyEntrance = new StatusEntrance(empty);
        // Keep unacknowledged failures beside live tasks until closed or retried.
        // Successes and past attempts remain accessible in the desktop history.
        static bool Failed(DesktopJobItem item) => item.State == DesktopJobState.Failed && !item.Retired;
        void RefreshCards()
        {
            bool animate = Data.Motion && Data.VisualMode != 2;
            poster.Update(jobs.Current?.Bytes, animate);
            var current = jobs.Pending.Concat(jobs.History.Where(Failed)).ToArray();
            bool hadActive = running.IsVisible;
            empty.IsVisible = current.Length == 0;
            running.IsVisible = !empty.IsVisible;
            if (opened && hadActive && empty.IsVisible) emptyEntrance.Play(animate, empty);
            foreach (var item in active.Keys.Where(item => !current.Contains(item)).ToArray())
            {
                running.Children.Remove(active[item].Card);
                active.Remove(item);
            }
            List<Control>? added = null;
            for (int index = 0; index < current.Length; ++index)
            {
                var item = current[index];
                if (!active.TryGetValue(item, out var view))
                {
                    active[item] = view = ActiveTask(item, jobs);
                    running.Children.Insert(index, view.Card);
                    if (opened) (added ??= []).Add(view.Card);
                }
                else if (running.Children[index] != view.Card)
                    running.Children.Move(running.Children.IndexOf(view.Card), index);
                view.Update();
            }
            if (added != null) Cascade(added);

            foreach (var item in finished.Keys.Where(item => !jobs.History.Contains(item) ||
                         finished[item].Retry != item.CanRetry).ToArray())
            {
                history.Children.Remove(finished[item].Card);
                finished.Remove(item);
            }
            int count = 0;
            foreach (var item in jobs.History)
            {
                if (Failed(item)) continue;
                if (!finished.ContainsKey(item))
                {
                    var card = CompletedTask(item);
                    finished[item] = (card, item.CanRetry);
                    history.Children.Insert(count, card);
                    if (opened) new StatusEntrance(card).Play(animate, card);
                }
                ++count;
            }
            header.IsVisible = count != 0;
            historyLabel.Text = $"{LauncherText.Get("历史记录")}  ·  {count}";
            opened = true;
        }
        RefreshCards();
        model.JobProgressChanged += RefreshCards;
        Token.Register(() => model.JobProgressChanged -= RefreshCards);
    }

    private static Button TaskCommand(Button command)
    {
        command.Height = command.MinHeight = 28;
        command.MinWidth = 0;
        command.Padding = new Thickness(10, 0);
        return command;
    }

    private static GlassPanel TaskPlate(params Control[] children) =>
        new() { CornerRadius = new(14), Padding = new(20, 16, 20, 18), Child = Lines(12, children) };

    // Keep the state beside short titles. On a narrow page the action group
    // gets a second line before it can squeeze the title out of the card.
    private static Grid TaskHeader(TextBlock title, TextBlock status, Control commands)
    {
        var heading = Pair(title, status);
        heading.HorizontalAlignment = HorizontalAlignment.Left;
        commands.HorizontalAlignment = HorizontalAlignment.Right;
        var layout = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto") };
        layout.Children.AddRange([heading, commands]);
        void Arrange(bool compact)
        {
            Grid.SetColumnSpan(heading, compact ? 2 : 1);
            Grid.SetColumn(commands, compact ? 0 : 1);
            Grid.SetColumnSpan(commands, compact ? 2 : 1);
            Grid.SetRow(commands, compact ? 1 : 0);
            layout.RowSpacing = compact ? 8 : 0;
            layout.ColumnSpacing = compact ? 0 : 12;
        }
        Arrange(false);
        layout.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width != e.PreviousSize.Width) Arrange(e.NewSize.Width < 320);
        };
        return layout;
    }

    private (Control Card, Action Update) ActiveTask(DesktopJobItem item, DesktopJobQueue queue)
    {
        var title = SingleLine(item.Title, 15, true);
        ToolTip.SetTip(title, item.Title);
        var command = TaskCommand(Btn("取消", () =>
        {
            if (item.State == DesktopJobState.Failed) queue.Dismiss(item);
            else queue.Cancel(item);
        }));
        ToolTip.SetShowOnDisabled(command, true);
        var retry = TaskCommand(AsyncBtn("重试", () => vm.RetryJob(item)));
        AutomationProperties.SetName(retry, LauncherText.Get("重试") + " " + item.Title);
        var status = SingleLine("", 12);
        status.Classes.Add("muted");
        var percent = SingleLine("", 13, true);
        var pause = TaskCommand(Btn("暂停", () => queue.SetPaused(item, !item.Paused)));
        AutomationProperties.SetAutomationId(pause, "Tasks.Pause");
        var actions = Row(percent, pause, retry, command);
        actions.Spacing = 8;
        var header = TaskHeader(title, status, actions);
        var bar = new TaskMeter(item.Title);
        var error = TaskError(item, true);
        var rows = new TaskSteps();
        var card = TaskPlate(header, bar.Bar, error, rows.View);
        AutomationProperties.SetName(card, item.Title);
        AutomationProperties.SetAutomationId(card, "Tasks.Card");
        var stateMotion = new StatusEntrance(card);
        string? lastState = null;
        void Update()
        {
            bool animate = Data.Motion && Data.VisualMode != 2;
            bool failed = item.State == DesktopJobState.Failed;
            var state = LauncherText.Get(item.Cancelling ? "取消中" : item.Paused ? "已暂停" : item.State switch
            {
                DesktopJobState.Waiting => "等待中",
                DesktopJobState.Finishing => "收尾中",
                DesktopJobState.Failed => "失败",
                _ => "进行中"
            });
            if (state != lastState)
            {
                status.Text = state;
                if (lastState != null) stateMotion.Play(animate, status);
                lastState = state;
                command.Content = LauncherText.Get(failed ? "关闭" : "取消");
                AutomationProperties.SetName(command, LauncherText.Format(failed ? "关闭任务：{0}" : "取消任务：{0}", item.Title));
                ToolTip.SetTip(command, LauncherText.Get(failed ? "关闭任务" : item.Cancelling ? "正在取消，等待文件操作结束" :
                    item.CanCancel ? "取消任务" : "正在收尾，等待文件操作结束"));
                if (failed) error.Text = item.Error ?? LauncherText.Get("任务失败");
            }
            pause.IsVisible = item.CanPause;
            pause.Content = LauncherText.Get(item.Paused ? "继续" : "暂停");
            AutomationProperties.SetName(pause, pause.Content + " " + item.Title);
            command.IsEnabled = failed || item.CanCancel;
            retry.IsVisible = failed && item.CanRetry;
            percent.IsVisible = bar.Bar.IsVisible = !failed;
            error.IsVisible = failed;
            double? fraction = item.Fraction;
            percent.Text = fraction is double value ? $"{Math.Floor(value * 100)}%" : "";
            bar.Update(failed ? null : fraction, animate && !item.Paused, !failed && !item.Paused);
            rows.Update(item, animate);
        }
        return (card, Update);
    }

    private TextBlock TaskError(DesktopJobItem item, bool failed)
    {
        var message = Text(item.Error ?? "", 14);
        message.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        message.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(failed ? "DangerInk" : "WarningInk"));
        message.Focusable = true;
        ToolTip.SetTip(message, LauncherText.Get("单击复制错误详情"));
        void CopyError() => _ = Guard(() => Copy(message.Text ?? ""));
        message.Tapped += (_, e) => { e.Handled = true; CopyError(); };
        message.KeyDown += (_, e) =>
        {
            if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Space)) return;
            e.Handled = true;
            CopyError();
        };
        return message;
    }

    private Control CompletedTask(DesktopJobItem item)
    {
        var name = SingleLine(item.Title, 14, true);
        ToolTip.SetTip(name, item.Title);
        var status = SingleLine(item.State switch
        {
            DesktopJobState.Failed => "失败",
            DesktopJobState.Canceled => "已取消",
            _ => "已完成"
        }, 12);
        status.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(item.State switch
        {
            DesktopJobState.Failed => "DangerInk",
            DesktopJobState.Canceled => "Muted",
            _ => "Good"
        }));
        var actions = Row(Hint($"{item.Ended:HH:mm:ss}"));
        if (item.CanRetry)
        {
            var retry = TaskCommand(AsyncBtn("重试", () => vm.RetryJob(item)));
            AutomationProperties.SetName(retry, LauncherText.Get("重试") + " " + item.Title);
            actions.Children.Add(retry);
        }
        var heading = TaskHeader(name, status, actions);
        return item.Error == null ? TaskPlate(heading) : TaskPlate(heading, TaskError(item, item.State == DesktopJobState.Failed));
    }
}
