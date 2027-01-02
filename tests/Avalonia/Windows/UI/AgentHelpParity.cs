// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.AI;
using PCLCS;
using PCLLF.Desktop.Backend;
using PCLLF.Modern;

namespace PCLLF.Desktop.Tests;

internal static partial class Program
{
    // Run only in the desktop fixture's empty profile. No socket, shell or account is used.
    private static async Task CheckAgentHelp(Window window, Workbench vm)
    {
        var host = window.GetVisualDescendants().OfType<WorkspaceHost>().Single();
        var previous = (vm.Page, vm.Living, vm.Data.Motion, vm.Data.Model, vm.Data.Endpoint, vm.Data.AgentLocalToolsEnabled,
            vm.Confirm, host.Pages.Living.AgentClientFactory, window.Width, window.Height);
        var models = new List<OfflineAgent>();
        IEnumerable<T> Visible<T>() where T : Control => window.GetVisualDescendants().OfType<T>()
            .Where(control => control.IsEffectivelyVisible);
        Button? Find(string caption) => Visible<Button>().FirstOrDefault(b => Equals(b.Content, LauncherText.Get(caption)) ||
            AutomationProperties.GetName(b) == caption);
        ToggleButton Option(string caption) => Visible<ToggleButton>().Single(b =>
            AutomationProperties.GetName(b) == LauncherText.Get(caption));
        async Task Click(string caption)
        {
            await Until(() => Find(caption) is { IsEffectivelyEnabled: true }, "Living action " + caption);
            Find(caption)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        }
        async Task Ask()
        {
            var draft = Visible<TextBox>().Single(t => AutomationProperties.GetName(t) == "询问 LivingAgent");
            draft.Text = "fixture";
            await Click("发送 (Enter)");
            await Until(() => Find("允许读取一次") != null, "one-use tool approval");
        }

        try
        {
            SetTestViewport(window, 980, 620);
            vm.Data.Motion = false;
            vm.Go(Route.Help);
            await Until(() => Find("开始界面导览") != null, "manual guide entry");
            await host.Pages.Help.HelpAction("打开文件", "notepad");
            Check(vm.Page == Route.Help && vm.Toast.Contains(LauncherText.Get("帮助示例不允许运行外部程序、脚本或注册表文件。")),
                "help does not open programs");
            TextBox Search() => Visible<TextBox>().First(box => AutomationProperties.GetName(box) == LauncherText.Get("搜索帮助"));
            Search().Text = "备份启动器设置";
            await Click("备份启动器设置");
            await Click("备份注册表");
            Check(vm.Page == Route.System, "legacy backup redirects to portable settings without executing commands");
            vm.Go(Route.Help);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Search().Clear();
            var selected = vm.Selected;
            await host.Pages.Help.HelpAction("启动游戏", "1.16.3|example.invalid");
            Check(vm.Page == Route.Instances && vm.Selected == selected && !vm.Running, "no automatic game launch");
            vm.Go(Route.Help);
            // Read the real bundled examples as XML data. Rendering the entire document
            // would request its illustrations, and this fixture must stay offline.
            var examples = InformationCatalog.Load(vm.Lifetime.Token).Resolve("个性化/XAML 格式.json")!.Document()
                .Descendants().Where(node => (string?)node.Attribute("EventType") == "下载文件")
                .Select(node => (string)node.Attribute("EventData")!).ToArray();
            Check(examples.Length == 2 && examples.Any(url => url.EndsWith("个性化/XAML%20格式.xaml")),
                "bundled download examples include the Unicode markup path");
            foreach (var address in examples)
            {
                var name = LegacyToolboxDownloadSession.SuggestName(address);
                await host.Pages.Help.HelpAction("下载文件", address);
                await Until(() => Visible<TextBox>().Any(box => box.Text == address) &&
                    Visible<TextBox>().Any(box => box.Text == name), "help download form");
                Check(vm.Page == Route.Tools && name.Length > 0 && !vm.Working, "help prefill requires explicit start");
                vm.Go(Route.Help);
                vm.Go(Route.Tools);
                await Until(() => Find("开始下载") != null, "second toolbox visit");
                Check(Visible<TextBox>().All(box => box.Text != address), "one-use download prefill");
                vm.Go(Route.Help);
            }
            foreach (var invalid in new[] { "http://example.invalid/file.txt", "https://user@example.invalid/file.txt",
                "https://example.invalid\\folder/file.txt", "https://example.invalid/\r\n/file.txt",
                "https://example.invalid/file%5Cother.txt", "https://example.invalid/" })
            {
                try { await host.Pages.Help.HelpAction("下载文件", invalid); throw new InvalidOperationException("accepted " + invalid); }
                catch (Exception ex) when (ex is ArgumentException or IOException) { }
                Check(vm.Page == Route.Help && !vm.Working, "reject unsafe help prefill");
            }

            host.Pages.Living.AgentClientFactory = _ =>
            {
                var model = new OfflineAgent();
                models.Add(model);
                return model;
            };
            vm.Data.Model = "fixture";
            vm.Data.Endpoint = "http://127.0.0.1:11434/v1";
            vm.Go(Route.Agent);
            await Click("工具");
            const string local = "允许模型请求本地检查";
            Check(Option(local).IsChecked == false, "model tools disabled by default");
            Option("本地检查").IsChecked = false;
            Check(!Option(local).IsEnabled, "local tool permission depends on inspection");
            Option("本地检查").IsChecked = true;
            Option(local).IsChecked = true;
            await Click("保存");
            Check(vm.Data.AgentLocalToolsEnabled, "tool opt-in persisted");
            vm.Home();
            vm.Living = true;
            await Until(() => Visible<TextBox>().Any(t => AutomationProperties.GetName(t) == "询问 LivingAgent"), "Living composer");
            await Ask();
            Check(window.FindControl<Grid>("DialogLayer") is { IsVisible: true } &&
                window.FindControl<Grid>("WindowBody") is { IsEffectivelyEnabled: false },
                "modal approval above notifications, composer cannot accept an action");
            Snapshot(window, "windows-agent-permission");
            await Click("允许读取一次");
            await Until(() => Find("发送这份结果") != null, "inspect before sending");
            var preview = Visible<TextBox>().Single(t => AutomationProperties.GetName(t) == LauncherText.Get("本地检查结果"));
            Check(preview.IsReadOnly && preview.Text!.Contains("Minecraft 1.21.1") && models.Single().Received == null,
                "local preview not sent");
            Snapshot(window, "windows-agent-preview");
            await Click("发送这份结果");
            await Until(() => models[0].Disposed && Find(LauncherText.Get("执行过程") + " · 1") != null, "finished tool timeline");
            Check(models[0].Received == preview.Text, "exact reviewed snapshot");
            await Click(LauncherText.Get("执行过程") + " · 1");
            Snapshot(window, "windows-agent-activity");
            await Ask();
            Check(host.ConsumeBack(true), "Escape dismisses tool approval");
            await Until(() => models[1].Disposed, "rejected request finishes");
            Check(models[1].Received?.Contains("denied") == true, "dismissal sends no snapshot");
            vm.ToastVisible = false;
            var folder = Directory.CreateDirectory(Path.Combine(vm.Selected!.Data, "logs"));
            using (var locked = new FileStream(Path.Combine(folder.FullName, "latest.log"), FileMode.CreateNew,
                       FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose))
            {
                await Click("添加文件等内容 (@)");
                await Click("本地检查…");
                await Click("分析报错");
                await Until(() => Find("重试") != null, "locked log produces a retryable local error");
                Snapshot(window, "windows-agent-preview-error");
            }
            await Click("重试");
            await Until(() => Find("加入草稿") != null, "manual inspection retry");
            Check(host.ConsumeBack(true), "close a local preview");
            await Click("添加文件等内容 (@)");
            await Click("排错技能…");
            await Click("性能调优");
            await Until(() => Visible<TextBox>().Any(t => t.Text?.Contains("Minecraft Performance") == true),
                "shared skill catalogue and editable local preview");
            await Click("取消");
            await Ask();
            await Click("允许读取一次");
            await Until(() => Find("发送这份结果") != null, "review before folder switch");
            vm.RefreshInstanceIcon();
            Check(!models[2].TurnToken.IsCancellationRequested, "redrawing the same instance keeps its turn");
            string root = vm.Root;
            var empty = Directory.CreateTempSubdirectory("switch while reviewing ");
            try
            {
                await vm.ChangeFolderAsync(empty.FullName);
                await Until(() => models[2].Disposed && Find("发送这份结果") == null, "folder switch resolves preview");
                Check(vm.IsHome && vm.Living && vm.Selected == null &&
                    models[2].TurnToken.IsCancellationRequested && models[2].Received == null,
                    "switching folders cancels the whole turn without sending a snapshot");
            }
            finally
            {
                await vm.ChangeFolderAsync(root);
                empty.Delete(true);
            }
            await Ask();
            await Click("允许读取一次");
            await Until(() => Find("发送这份结果") != null, "review before navigating away");
            vm.Go(Route.Agent);
            await Until(() => models[3].Disposed, "navigation resolves preview");
            Check(models[3].TurnToken.IsCancellationRequested && models[3].Received == null,
                "navigation cancels the pending turn without sending the local snapshot");
            vm.Confirm = (_, _) => Task.FromResult(true);
            await Click("清除全部对话");
            vm.Data.Model = previous.Model;
            vm.Data.Endpoint = previous.Endpoint;
            vm.Redraw();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Option(local).IsChecked = previous.AgentLocalToolsEnabled;
            await Click("保存");
            Console.WriteLine("PASS Living opt-in, one-use permission, preview, timeline, Escape, folder change and navigation, safe help actions");
        }
        catch
        {
            Snapshot(window, "windows-agent-failure");
            throw;
        }
        finally
        {
            (vm.Living, vm.Data.Motion, vm.Data.Model, vm.Data.Endpoint, vm.Data.AgentLocalToolsEnabled, vm.Confirm,
                host.Pages.Living.AgentClientFactory, window.Width, window.Height) = (previous.Living, previous.Motion, previous.Model,
                previous.Endpoint, previous.AgentLocalToolsEnabled, previous.Confirm, previous.AgentClientFactory, previous.Width,
                previous.Height);
            vm.Go(previous.Page);
            vm.Save();
        }
    }

    private sealed class OfflineAgent : IChatClient
    {
        public bool Disposed { get; private set; }
        public CancellationToken TurnToken { get; private set; }
        public string? Received { get; private set; }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            TurnToken = cancellationToken;
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            var result = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().SingleOrDefault();
            if (result == null)
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("directory", "instance_inspect",
                    new Dictionary<string, object?>())]) { FinishReason = ChatFinishReason.ToolCalls };
            else
            {
                Received = result.Result?.ToString();
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Fixture complete.") { FinishReason = ChatFinishReason.Stop };
            }
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() => Disposed = true;
    }
}
