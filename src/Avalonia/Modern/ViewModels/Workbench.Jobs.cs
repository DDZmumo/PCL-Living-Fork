// SPDX-License-Identifier: MPL-2.0
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public partial class Workbench
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowTaskButton))] private bool working;
    public bool ShowTaskButton => Working && Page != Route.Tasks;
    [ObservableProperty] private string jobTitle = "";
    [ObservableProperty] private string jobDetail = "";
    [ObservableProperty] private double percent;
    [ObservableProperty] private bool indeterminate;

    private DesktopJobQueue? queue;
    private readonly DispatcherTimer jobClock = new() { Interval = TimeSpan.FromMilliseconds(150) };
    internal event Action? JobProgressChanged;
    internal event Action<bool>? BackgroundJobsFinished;
    private bool jobError, jobSucceeded;
    internal DesktopJobQueue JobQueue
    {
        get
        {
            if (queue != null) return queue;
            queue = new(runtime.CreateJob, Lifetime.Token);
            queue.Changed += JobsChanged;
            jobClock.Tick += (_, _) => UpdateJobProgress();
            return queue;
        }
    }

    public IReadOnlyList<string> Jobs => JobQueue.History.Select(item =>
        $"{item.Ended:HH:mm}  {item.Title} · {DescribeJob(item)}").ToArray();
    public bool CanRetry => JobQueue.History.Any(item => item.CanRetry);

    [RelayCommand] void CancelTask()
    {
        if (JobQueue.Current is { } item) JobQueue.Cancel(item);
    }

    public Task Retry() => JobQueue.History.FirstOrDefault(item => item.CanRetry) is { } item
        ? RetryJob(item) : Task.CompletedTask;

    internal Task RetryJob(DesktopJobItem item)
    {
        if (Running) { Notify("请先退出游戏。"); return Task.CompletedTask; }
        return JobQueue.Retry(item)?.Completion ?? Task.CompletedTask;
    }

    public Task Job(string title, Func<IProgress<Transfer>, CancellationToken, Task> work,
        Func<Task>? complete = null, bool retryable = true, JobAccess? access = null)
    {
        if (Lifetime.IsCancellationRequested) return Task.CompletedTask;
        return JobQueue.Enqueue(new(title, work, complete, retryable, access)).Completion;
    }

    internal static string DescribeJob(DesktopJobItem item) => item.State switch
    {
        DesktopJobState.Waiting => "等待中",
        DesktopJobState.Finishing => "收尾中",
        DesktopJobState.Canceled => "已取消",
        DesktopJobState.Succeeded => item.Error == null ? "已完成" : "已完成 · " + item.Error,
        DesktopJobState.Failed => "失败 · " + item.Error,
        _ when item.Paused => "已暂停",
        _ when item.Cancelling => "正在取消，等待文件操作结束",
        _ when item.Latest is { CountsFiles: true, Total: > 0 } p =>
            $"{p.Done} / {p.Total}   {p.Label}",
        _ => item.Latest?.Label ?? "准备中…"
    };

    private void JobsChanged(DesktopJobItem? finished)
    {
        Working = JobQueue.Current != null;
        if (Working && !Lifetime.IsCancellationRequested) jobClock.Start();
        else jobClock.Stop();
        UpdateJobProgress();
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(Jobs));
        if (finished == null || Lifetime.IsCancellationRequested) return;
        string result = finished.Title + " · " + DescribeJob(finished);
        Append(result);
        Notify(result, finished.State switch
        {
            DesktopJobState.Succeeded when finished.Error == null => GlassToastKind.Success,
            DesktopJobState.Failed => GlassToastKind.Error,
            _ => GlassToastKind.Info
        });
        jobError |= finished.State == DesktopJobState.Failed || finished.Error != null;
        jobSucceeded |= finished.State == DesktopJobState.Succeeded;
        if (!Working)
        {
            bool report = jobSucceeded || jobError;
            bool attention = jobError;
            jobError = jobSucceeded = false;
            if (report && Data.BackgroundNotifications) BackgroundJobsFinished?.Invoke(attention);
        }
        if (Page is Route.Login or Route.Component) Redraw();
    }

    // Sample the latest immutable progress on the dispatcher. No per-file dispatcher backlog and
    // no pending reports from a completed or canceled attempt can overwrite the next one.
    private void UpdateJobProgress()
    {
        var current = JobQueue.Current;
        var item = current ?? JobQueue.History.FirstOrDefault();
        JobTitle = item?.Title ?? "";
        JobDetail = item == null ? "" : DescribeJob(item);
        Indeterminate = current != null && current.Fraction == null;
        Percent = 100 * (item?.Fraction ?? 0);
        JobProgressChanged?.Invoke();
    }
}
