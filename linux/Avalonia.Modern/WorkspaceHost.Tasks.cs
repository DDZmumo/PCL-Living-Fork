// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using PCLCS;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed class TaskMeter
    {
        internal readonly ProgressBar Bar = new() { Height = 4, Minimum = 0, Maximum = 1 };
        private readonly Motion slide;
        private double? last;

        public TaskMeter(string label)
        {
            AutomationProperties.SetName(Bar, label);
            slide = new Motion(Bar, 0, .4, 1, value => Bar.Value = Motion.Unit(value));
        }

        public void Update(double? progress, bool animate, bool busy)
        {
            Bar.IsIndeterminate = animate && progress == null && busy;
            if (last == progress) return;
            slide.To(progress ?? 0, !animate || last == null || progress == null);
            last = progress;
        }
    }

    private void TaskSidebar(StackPanel tabs)
    {
        var model = vm;
        var jobs = model.JobQueue;
        var total = SingleLine("—", 26, true);
        var meter = new TaskMeter("总进度");
        var head = Stack(Hint("总进度"), total, meter.Bar);
        head.Spacing = 5;
        head.Margin = new Thickness(10, 0, 10, 10);
        ToolTip.SetTip(head, "本轮任务等权计算。当前任务尚未报告进度时显示为 —。");
        tabs.Children.Add(head);

        TextBlock Tile(string name, string tip)
        {
            var value = SingleLine("—", 17, true);
            var labels = Stack(Hint(name), value);
            labels.Spacing = 1;
            var tile = Surface(labels, "Picked", 10, false);
            tile.Padding = new Thickness(10, 7);
            tile.Margin = new Thickness(0, 0, 0, 6);
            ToolTip.SetTip(tile, tip);
            tabs.Children.Add(tile);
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
            total.Text = progress is { } value ? $"{value * 100:0.##} %" : "—";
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
        var empty = Card(Pair(Hint("当前没有进行中的任务"), Nav("前往下载", Route.Install)));
        var running = Stack();
        var history = Stack();
        var historyLabel = Text("历史记录", 15, true);
        var header = Pair(historyLabel, Btn("清空记录", jobs.ClearHistory));
        header.Margin = new Thickness(6, 5, 4, 0);
        var previous = Stack(header, history);
        Add(empty, running, previous);

        var active = new Dictionary<DesktopJobItem, (Control Card, Action Update)>();
        var finished = new Dictionary<DesktopJobItem, (Control Card, bool Retry)>();
        bool opened = false;
        void RefreshCards()
        {
            empty.IsVisible = jobs.Pending.Count == 0;
            running.IsVisible = !empty.IsVisible;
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
                    if (opened && Data.Motion)
                    {
                        var pose = new Pose(view.Card);
                        pose.Apply(0, 12);
                        new Motion(view.Card, 0, .36, .92, t => pose.Apply(t, (1 - t) * 12)).To(1);
                    }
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
        var detail = SingleLine("", 12);
        detail.Classes.Add("muted");
        var bar = new TaskMeter(item.Title);
        var heading = Pair(title, Row(status, percent, cancel));
        var card = Card(heading, bar.Bar, detail);
        AutomationProperties.SetName(card, item.Title);
        void Update()
        {
            bool waiting = item.State == DesktopJobState.Waiting;
            status.Text = LauncherText.Get(waiting ? "等待中" : item.Cancelling ? "取消中" :
                item.State == DesktopJobState.Finishing ? "收尾中" : "进行中");
            percent.Text = !waiting && item.Fraction is { } f ? $"{Math.Floor(f * 100)} %" : "";
            cancel.IsEnabled = item.CanCancel;
            detail.IsVisible = bar.Bar.IsVisible = !waiting;
            if (waiting) return;
            string text = Workbench.DescribeJob(item);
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
        var actions = Row(Hint($"{item.Ended:HH:mm:ss}"), status);
        if (item.CanRetry)
        {
            var retry = AsyncBtn("重试", () => vm.RetryJob(item));
            AutomationProperties.SetName(retry, "重试 " + item.Title);
            actions.Children.Add(retry);
        }
        var heading = Pair(name, actions);
        if (item.Error is not { } error) return Card(heading);
        var message = Text(error, 12);
        message.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension(
            item.State == DesktopJobState.Failed ? "DangerInk" : "WarningInk"));
        return Card(heading, Pair(message, AsyncBtn("复制", () => Copy(error))));
    }
}
