// SPDX-License-Identifier: MPL-2.0
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    private static async Task CheckToolbox(Window window, Workbench vm, WorkspacePages pages)
    {
        var memory = pages.Tools.StartOptimization;
        Check(memory != null, "Windows memory service registered");
        var saved = (vm.Page, vm.Data.Motion, vm.Data.DownloadFolder);
        var response = new TaskCompletionSource<MemoryOptimizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<MemoryOptimizationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        // Never invoke the native action, the network or the real recycle bin.
        pages.Tools.StartOptimization = _ => ++calls switch
        {
            1 => response.Task,
            2 => null,
            3 => Task.FromCanceled<MemoryOptimizationResult>(new CancellationToken(true)),
            5 => late.Task,
            _ => Task.FromException<MemoryOptimizationResult>(new IOException("fixture"))
        };
        IEnumerable<T> Visible<T>() where T : Control =>
            window.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);
        Button? Find(string label) => Visible<Button>().FirstOrDefault(b => Equals(b.Content, LauncherText.Get(label)));
        async Task Click(string label)
        {
            await Until(() => Find(label) is { IsEffectivelyEnabled: true }, "toolbox button " + label);
            Find(label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        async Task Dismiss(string label)
        {
            await Click(label);
            await Until(() => !Visible<GlassDialogCard>().Any(), "close toolbox dialog " + label);
        }
        try
        {
            vm.Data.Motion = false;
            vm.Go(Route.Help);
            await pages.Help.HelpAction("内存优化", "");
            await Until(() => Find("内存优化") != null, "toolbox from help");
            Check(vm.Page == Route.Tools && calls == 0, "help cannot start a native helper");
            await Click("内存优化");
            Check(vm.Toast.Contains("正在进行内存优化"), "memory progress");
            await Click("内存优化");
            Check(vm.Toast.Contains("尚未结束"), "repeated memory request");
            response.SetResult(new(10485760, 1048576));
            await Until(() => vm.Toast.Contains("目前可用") && vm.Toast.Contains("增加约"), "physical memory report");
            await Click("内存优化");
            Check(vm.Toast.Contains("已取消内存优化"), "cancelled memory request");
            await Click("内存优化");
            Check(vm.Toast.Contains("未完成") && vm.Toast.Contains("fixture"), "memory failure");
            await Click("内存优化");
            vm.Go(Route.Help);
            vm.Notify("fixture page");
            late.SetResult(new(0, 0));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Check(vm.Toast == "fixture page", "late memory result changed the next page");
            vm.Go(Route.Tools);
            await Click("千万别点");
            await Until(() => Find("继续") != null, "explicit choice before opening a site");
            await Dismiss("取消");
            await Click("今日人品");
            if (Find("同意并查看结果") != null) await Click("同意并查看结果");
            await Until(() => Find("我知道了") != null, "dated luck dialog");
            Check(Visible<TextBlock>().Any(t => t.Text?.Contains(DateTime.Now.ToString("yyyy'/'M'/'d")) == true),
                "date in daily luck result");
            await Dismiss("我知道了");

            var logs = Directory.CreateDirectory(Path.Combine(vm.Root, "logs"));
            var file = Path.Combine(logs.FullName, "toolbox-fixture.log");
            File.WriteAllText(file, "keep");
            await Click("清理游戏垃圾");
            await Until(() => Find("清理") != null, "cleanup confirmation");
            await Dismiss("取消");
            Check(File.ReadAllText(file) == "keep" && !vm.Working, "reject cleanup");

            TextBox Field(string name) => Visible<TextBox>().Single(t => AutomationProperties.GetName(t) == name);
            Field("保存到").Text = logs.FullName;
            Field("下载地址").Text = "https://example.invalid/toolbox-fixture.log";
            await Until(() => Field("文件名").Text == "toolbox-fixture.log" && Find("开始下载")?.IsEnabled == true,
                "download suggestion for existing target");
            await Click("开始下载");
            await Until(() => Find("替换") != null, "replacement confirmation");
            await Dismiss("取消");
            Check(!vm.Working && Field("文件名").Text == Path.GetFileName(file) &&
                Field("下载地址").Text!.Length > 0 && File.ReadAllText(file) == "keep", "declined download lost input or file");
            Console.WriteLine("PASS toolbox memory states, help boundary, daily luck and declined cleanup and replacement");
        }
        finally
        {
            pages.Tools.StartOptimization = memory;
            response.TrySetCanceled();
            late.TrySetCanceled();
            vm.Data.Motion = saved.Motion;
            vm.Data.DownloadFolder = saved.DownloadFolder;
            vm.Go(saved.Page);
        }
    }
}
