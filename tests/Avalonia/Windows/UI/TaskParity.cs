// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;
using Path = System.IO.Path;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Keep an actual ToolboxDownload worker occupied without making a network request.
    private sealed class TaskResponse(Task start, Task finish) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await start.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new TaskBody(finish)) { Headers = { ContentLength = 131072 } }
            };
        }
    }

    private sealed class TaskBody(Task finish) : MemoryStream(new byte[131072])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position >= 65536) await finish.WaitAsync(token);
            return await base.ReadAsync(buffer, token);
        }
    }

    private static async Task CheckTaskParity(Window window, Workbench vm)
    {
        var profile = Environment.GetEnvironmentVariable("PCLLF_PREVIEW_HOME") ?? throw new IOException("Missing preview home.");
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        var motion = vm.Data.Motion;
        var mode = vm.Data.VisualMode;
        var width = window.Width;
        var height = window.Height;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var copied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new TaskResponse(start.Task, finish.Task));
        var folder = Path.Combine(profile, "task-parity");
        const string file = "sample.bin";
        const string title = "下载文件 · 验证较长的任务名称不会挤压右侧的状态和取消操作";
        const string waiting = "等待中的第二项";
        const string failure = "失败重试";
        const string close = "关闭单条任务";
        T Part<T>(string id) where T : Control => host.GetVisualDescendants().OfType<T>()
            .Single(c => AutomationProperties.GetAutomationId(c) == "Tasks." + id);
        GlassPanel? Card(string name) => host.GetVisualDescendants().OfType<GlassPanel>().SingleOrDefault(c =>
            AutomationProperties.GetAutomationId(c) == "Tasks.Card" && AutomationProperties.GetName(c) == name);
        static Button Command(Control root, string text) => root.GetVisualDescendants().OfType<Button>()
            .Single(c => c.IsEffectivelyVisible && c.Content as string == LauncherText.Get(text));
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Label(Control root, string text) => root.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == LauncherText.Get(text));
        static Grid[] Rows(Control card) => card.GetVisualDescendants().OfType<Grid>()
            .Where(g => AutomationProperties.GetAutomationId(g) == "Tasks.Step").ToArray();
        Task operation = Task.CompletedTask;
        try
        {
            vm.ToastVisible = false;
            vm.Data.Motion = false;
            vm.Data.VisualMode = 0;
            SetTestViewport(window, 1120, 760);
            vm.Go(Route.Tasks);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var sidebar = Part<Grid>("Sidebar");
            var tiles = sidebar.GetVisualDescendants().OfType<UniformGrid>().Single();
            var viewport = sidebar.GetVisualAncestors().OfType<ScrollViewer>().First();
            await Until(() => viewport.Viewport.Height > 0 && sidebar.Bounds.Height >= viewport.Viewport.Height - 1,
                "task sidebar fills its scroll viewport");
            var heights = tiles.Children.Select(t => t.Bounds.Height).ToArray();
            Check(heights.Length == 4 && heights.Min() >= 51 && heights.Max() - heights.Min() < 2,
                "all four task metrics share remaining height");
            var poster = Part<Grid>("DownloadThreads");
            Check(!poster.IsVisible && Part<TextBlock>("Download").Text == "0 B/s", "no idle worker count");
            bool queuedRan = false;
            operation = vm.Job(title, async (progress, token) =>
            {
                Directory.CreateDirectory(folder);
                progress.Report(new Transfer(1, 1, "准备目录") { Stage = "准备目录" });
                await new ToolboxDownload(client).Save("https://example.invalid/sample.bin", folder, file, 1, progress, token);
                progress.Report(new Transfer(0, 1, file) { Stage = "复制文件", RemainingFiles = 0 });
                FileTaskProgress.Copy(Path.Combine(folder, file), Path.Combine(folder, "copy.bin"), token, null);
                progress.Report(new Transfer(1, 1, file) { Stage = "复制文件", RemainingFiles = 0 });
                await copied.Task.WaitAsync(token);
            }, () => settle.Task);
            var queued = vm.Job(waiting, (_, _) => { queuedRan = true; return Task.CompletedTask; });
            await Until(() => poster.IsVisible && Card(title) is { } card && Rows(card).Length == 2,
                "actual worker count and reported task steps");
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var active = Card(title)!;
            var steps = Rows(active);
            Check(AutomationProperties.GetName(poster)?.EndsWith("1 / 1") == true && !poster.IsHitTestVisible &&
                poster.Bounds.Width > 0 && poster.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                    .Count(p => p.Data != null && p.Bounds.Width > 0) == 2,
                "download counter uses the live pool and outlined digits behind the cards");
            Check(steps[0].GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(p => p.IsEffectivelyVisible) &&
                Label(steps[1], file) && Part<TextBlock>("Remaining").Text == "1", "stage completion and batch details");
            var queuedCard = Card(waiting)!;
            Check(queuedCard.GetVisualDescendants().OfType<Ellipse>().Count(e => e.IsEffectivelyVisible) == 3,
                "waiting stage has three dots");
            Snapshot(window, "windows-tasks-active");
            Click(Command(queuedCard, "取消"));
            await queued.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!queuedRan && vm.Working && Card(waiting) == null, "waiting cancellation addresses one attempt");
            vm.ToastVisible = false;
            SetTestViewport(window, 760, 540);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var measured = new HashSet<string>();
            foreach (var id in new[] { "Download", "Read", "Write" })
            {
                var rate = Part<TextBlock>(id);
                rate.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TextBlock.TextProperty && rate.Text is { } value && value.EndsWith("/s") && value != "0 B/s")
                        measured.Add(id);
                };
            }
            vm.Data.Motion = true;
            start.TrySetResult();
            await Until(() => measured.Contains("Download") && Label(active, "50%"), "measured download rate and halfway worker report");
            var meter = active.GetVisualDescendants().OfType<Grid>().Single(g => AutomationProperties.GetName(g) == title);
            var scale = (ScaleTransform)meter.Children[1].RenderTransform!;
            await Until(() => Math.Abs(scale.ScaleX - .5) < .01, "task progress spring reaches the measured fraction");
            Check(ReferenceEquals(steps[1], Rows(active)[1]) && Command(active, "取消").Bounds.Height is >= 27 and <= 29 &&
                active.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == title).Bounds.Width > 50,
                "worker updates reuse step rows and leave room for the title on a narrow window");
            Snapshot(window, "windows-tasks-compact");
            Click(Command(active, "暂停"));
            await Until(() => Label(active, "已暂停"), "pause is scoped to the current download");
            finish.TrySetResult();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(!File.Exists(Path.Combine(folder, file)) && Label(active, "50%"), "paused task cannot publish");
            Snapshot(window, "windows-tasks-paused");
            Click(Command(active, "继续"));
            await Until(() => !poster.IsVisible && Rows(active).Length == 3 && measured.Count == 3,
                "request ends before file copy, measured download, read and write rates");
            Check(ReferenceEquals(steps[1], Rows(active)[1]) && Rows(active)[1].GetVisualDescendants()
                .OfType<Avalonia.Controls.Shapes.Path>().Any(p => p.IsEffectivelyVisible), "existing step transitions to done");
            copied.TrySetResult();
            await Until(() => Label(active, "收尾中"), "finishing state after producer completes");
            Check(!Command(active, "取消").IsEnabled && new FileInfo(Path.Combine(folder, "copy.bin")).Length == 131072,
                "commit is complete before disabled finishing state");
            settle.TrySetResult();
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            vm.Data.Motion = false;
            int attempts = 0;
            await vm.Job(failure, (p, _) =>
            {
                p.Report(new Transfer(0, 1, "检查文件") { Stage = "检查文件" });
                if (++attempts == 1) throw new IOException("读取文件失败");
                return Task.CompletedTask;
            });
            await vm.Job(close, (_, _) => throw new IOException("单独关闭此条"));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            vm.ToastVisible = false;
            var failed = Card(failure)!;
            Check(Label(failed, "读取文件失败") && Rows(failed).Single().GetVisualDescendants()
                .OfType<Avalonia.Controls.Shapes.Path>().Any(p => p.IsEffectivelyVisible), "failed stage mark and copyable detail");
            Snapshot(window, "windows-tasks-failed");
            Click(Command(Card(close)!, "关闭"));
            Check(Card(close) == null && ReferenceEquals(Card(failure), failed), "dismiss exactly one failure");
            Click(Command(failed, "重试"));
            await Until(() => !vm.Working && attempts == 2 && Card(failure) == null, "retry retires only the previous attempt");
            Click(Command(host, "清空记录"));
            Check(Part<TextBlock>("Empty").IsEffectivelyVisible && vm.Jobs.Count == 0 &&
                Part<TextBlock>("Remaining").Text == "0", "empty page after clearing history");
            Console.WriteLine("PASS task metrics, stages, worker figure, narrow progress, pause, resume, cancellation, retry and dismissal");
        }
        finally
        {
            start.TrySetResult();
            finish.TrySetResult();
            copied.TrySetResult();
            settle.TrySetResult();
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            vm.ToastVisible = false;
            vm.Data.Motion = false;
            vm.Home();
            vm.Data.Motion = motion;
            vm.Data.VisualMode = mode;
            window.Width = width;
            window.Height = height;
        }
    }
}
