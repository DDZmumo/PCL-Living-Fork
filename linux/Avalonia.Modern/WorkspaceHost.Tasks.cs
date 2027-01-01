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

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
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
            slide.To(progress ?? 0, !animate || last == null || progress == null);
            last = progress;
        }
    }

    private void TaskSidebar(StackPanel tabs)
    {
        var model = vm;
        var jobs = model.JobQueue;
        // The shared rail measures its StackPanel with infinite height. Use the
        // viewport as a floor so short windows can still scroll all four metrics.
        var sidebar = new Grid { RowDefinitions = new("Auto,*") };
        sidebar.Bind(MinHeightProperty, new ReflectionBinding("Viewport.Height")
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

        TextBlock Tile(string name, string tip)
        {
            var value = SingleLine("—", 20, true);
            var labels = Stack(Caption(name), Fit(value));
            labels.Spacing = 2;
            var tile = Surface(labels, "Picked", 10, false);
            tile.Padding = new Thickness(12, 6);
            tile.MinHeight = 52;
            tile.Margin = new Thickness(0, 0, 0, 8);
            ToolTip.SetTip(tile, tip);
            tiles.Children.Add(tile);
            return value;
        }
        var download = Tile("下载速度", "下载器实际收到的数据量");
        var read = Tile("读取速度", "任务读取和校验文件的数据量");
        var write = Tile("写入速度", "任务实际写入的数据量");
        var files = Tile("剩余文件", "当前批次尚未处理的文件数");

        long stamp = 0, downloaded = 0, reads = 0, writes = 0;
        DesktopJobItem? sampled = null;
        var core = new FileTaskProgress.IoRateSampler();
        void RefreshTotals()
        {
            var item = jobs.Current;
            var progress = jobs.Overall;
            total.Text = progress is { } value ? value >= 1 ? "100 %" : $"{value * 100:F2} %" : "—";
            meter.Update(progress, Data.Motion, item != null);
            files.Text = item?.Latest?.RemainingFiles?.ToString() ?? "—";
            if (sampled != item)
            {
                sampled = item;
                core.Reset();
                stamp = Stopwatch.GetTimestamp();
                downloaded = item?.Bytes.DownloadedBytes ?? 0;
                reads = item?.Bytes.ReadBytes ?? 0;
                writes = item?.Bytes.WrittenBytes ?? 0;
                download.Text = read.Text = write.Text = "—";
                return;
            }
            long now = Stopwatch.GetTimestamp();
            if (item == null || Stopwatch.GetElapsedTime(stamp, now).TotalSeconds < .35) return;
            double seconds = Stopwatch.GetElapsedTime(stamp, now).TotalSeconds;
            core.Sample();
            string Rate(long bytes, ref long previous, double shared)
            {
                double perSecond = (bytes - previous) / seconds + shared;
                previous = bytes;
                if (bytes == 0 && shared == 0) return "—";
                return perSecond switch
                {
                    >= 1073741824 => $"{perSecond / 1073741824:0.#} GiB/s",
                    >= 1048576 => $"{perSecond / 1048576:0.#} MiB/s",
                    >= 1024 => $"{perSecond / 1024:0.#} KiB/s",
                    _ => $"{perSecond:0} B/s"
                };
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

    private void TasksPage()
    {
        var model = vm;
        var jobs = model.JobQueue;
        var empty = Stack(Hint("当前没有进行中的任务"), Nav("前往下载", Route.Install));
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Children[1].HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new(0, 24, 0, 12);
        var running = Stack();
        running.Spacing = 12;
        var history = Stack();
        var historyLabel = Text("历史记录", 15, true);
        var header = Pair(historyLabel, Btn("清空记录", jobs.ClearHistory));
        header.Margin = new Thickness(6, 5, 4, 0);
        var previous = Stack(header, history);
        Add(empty, running, previous);

        var active = new Dictionary<DesktopJobItem, (Control Card, Action Update)>();
        var finished = new Dictionary<DesktopJobItem, (Control Card, bool Retry)>();
        bool opened = false;
        var emptyEntrance = new StatusEntrance(empty);
        void RefreshCards()
        {
            bool hadActive = running.IsVisible;
            empty.IsVisible = jobs.Pending.Count == 0;
            running.IsVisible = !empty.IsVisible;
            if (opened && hadActive && empty.IsVisible) emptyEntrance.Play(Data.Motion, empty);
            previous.IsVisible = jobs.History.Count != 0;
            historyLabel.Text = $"{LauncherText.Get("历史记录")}  ·  {jobs.History.Count}";
            foreach (var item in active.Keys.Where(item => item.Ended.HasValue).ToArray())
            {
                running.Children.Remove(active[item].Card);
                active.Remove(item);
            }
            foreach (var item in jobs.Pending)
            {
                if (!active.TryGetValue(item, out var view))
                {
                    active[item] = view = ActiveTask(item, jobs);
                    running.Children.Add(view.Card);
                    if (opened) new StatusEntrance(view.Card).Play(Data.Motion, view.Card);
                }
                view.Update();
            }
            foreach (var item in finished.Keys.Where(item => !jobs.History.Contains(item) ||
                         finished[item].Retry != item.CanRetry).ToArray())
            {
                history.Children.Remove(finished[item].Card);
                finished.Remove(item);
            }
            for (int i = 0; i < jobs.History.Count; i++)
            {
                var item = jobs.History[i];
                if (finished.ContainsKey(item)) continue;
                var card = CompletedTask(item);
                finished[item] = (card, item.CanRetry);
                history.Children.Insert(i, card);
                if (opened) new StatusEntrance(card).Play(Data.Motion, card);
            }
            opened = true;
        }
        RefreshCards();
        model.JobProgressChanged += RefreshCards;
        Token.Register(() => model.JobProgressChanged -= RefreshCards);
    }

    private (Control Card, Action Update) ActiveTask(DesktopJobItem item, DesktopJobQueue queue)
    {
        var title = SingleLine(item.Title, 15, true);
        ToolTip.SetTip(title, item.Title);
        var cancel = Btn("取消", () => queue.Cancel(item));
        AutomationProperties.SetName(cancel, LauncherText.Format("取消任务：{0}", item.Title));
        var status = Hint("");
        var percent = SingleLine("", 13, true);
        var detail = SingleLine("", 13, true);
        var count = SingleLine("", 11.5);
        count.Classes.Add("muted");
        var labels = Stack(detail, count);
        labels.Spacing = 2;
        var stage = SingleLine("…", 12, true);
        stage.HorizontalAlignment = HorizontalAlignment.Center;
        var row = Leading(stage, labels, 4);
        row.ColumnDefinitions[0].Width = new GridLength(56);
        row.MinHeight = 26;
        var bar = new TaskMeter(item.Title);
        var heading = Pair(Pair(title, status), Row(percent, cancel));
        var card = Card(heading, bar.Bar, row);
        var stateMotion = new StatusEntrance(card);
        string? lastState = null;
        AutomationProperties.SetName(card, item.Title);
        void Update()
        {
            bool waiting = item.State == DesktopJobState.Waiting;
            var state = LauncherText.Get(waiting ? "等待中" : item.Cancelling ? "取消中" :
                item.State == DesktopJobState.Finishing ? "收尾中" : "进行中");
            if (state != lastState)
            {
                status.Text = state;
                if (lastState != null) stateMotion.Play(Data.Motion, status, row);
                lastState = state;
                ToolTip.SetTip(cancel, item.CanCancel ? "取消本次任务" : "正在等待当前操作结束");
            }
            percent.Text = !waiting && item.Fraction is { } f ? $"{Math.Floor(f * 100)} %" : "";
            cancel.IsEnabled = item.CanCancel;
            stage.Text = waiting ? "•••" : item.Cancelling ? LauncherText.Get("取消中") :
                item.State == DesktopJobState.Finishing ? "✓" : item.Fraction is { } progress
                    ? $"{Math.Floor(progress * 100)}%" : LauncherText.Get("进行中");
            var latest = item.Latest;
            var text = waiting ? LauncherText.Get("等待前序任务完成") :
                item.State == DesktopJobState.Running && !item.Cancelling && latest != null
                    ? latest.Label : Workbench.DescribeJob(item);
            labels.Opacity = waiting ? .65 : 1;
            count.IsVisible = !waiting && latest is { CountsFiles: true, Total: > 0 };
            if (count.IsVisible) count.Text = $"{latest!.Done} / {latest.Total}";
            if (detail.Text != text)
            {
                detail.Text = text;
                ToolTip.SetTip(detail, text);
            }
            bar.Update(item.Fraction, Data.Motion, true);
        }
        return (card, Update);
    }

    private Control CompletedTask(DesktopJobItem item)
    {
        var name = SingleLine(item.Title, 14, true);
        ToolTip.SetTip(name, item.Title);
        var status = Text(item.State switch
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
        var mark = Glyph(item.State switch
        {
            DesktopJobState.Failed => "M2,2 L12,12 M12,2 L2,12",
            DesktopJobState.Canceled => "M1,7 H13",
            _ => "M1,6 L5,10 14,1"
        });
        mark.Width = 12;
        mark.Height = 11;
        mark.Margin = default;
        mark.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new DynamicResourceExtension(item.State switch
        {
            DesktopJobState.Failed => "DangerInk", DesktopJobState.Canceled => "Muted", _ => "Good"
        }));
        var actions = Row(Hint($"{item.Ended:HH:mm:ss}"), mark, status);
        if (item.CanRetry)
        {
            var retry = AsyncBtn("重试", () => vm.RetryJob(item));
            AutomationProperties.SetName(retry, "重试 " + item.Title);
            actions.Children.Add(retry);
        }
        var heading = Pair(name, actions);
        if (item.Error is not { } error) return Card(heading);
        var message = Text(error, 12);
        ToolTip.SetTip(message, "单击复制错误详情");
        message.Tapped += (_, e) => { e.Handled = true; _ = Guard(() => Copy(error)); };
        message.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(
            item.State == DesktopJobState.Failed ? "DangerInk" : "WarningInk"));
        return Card(heading, Pair(message, AsyncBtn("复制", () => Copy(error))));
    }
}
