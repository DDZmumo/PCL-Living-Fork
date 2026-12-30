// SPDX-License-Identifier: MPL-2.0
extern alias classic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PCL;
using PCLLF.Wpf.Motion;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Conversation;
using PCLLF.Agent.Core.Security;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace PCLLF.Native.Facade.Tests;

internal static class AgentChatUiChecks
{
    internal static void Run(FixtureEnvironment environment)
    {
        Native.Check(AgentConfigurationStore.ResolveContextWindow(128000, null) == 856000 &&
            AgentConfigurationStore.ResolveContextWindow(64000, null) == 64000 &&
            AgentConfigurationStore.ResolveContextWindow(128000, false) == 128000,
            "Legacy window migration lost an explicit custom value.");
        var field = Native.Field(typeof(AgentConfigurationStore), "_cached");
        var prior = field.GetValue(LauncherAgentConfigStore.Storage);
        var suppressed = MotionPreferences.Suppressed;
        try {
            MotionPreferences.Suppressed = true;
            field.SetValue(LauncherAgentConfigStore.Storage, new LauncherAgentConfig { Enabled = true, BaseUrl = "https://example.invalid/v1",
                ApiKey = "fixture", ModelId = "deepseek-flash", CachedModelsEndpoint = "https://example.invalid/v1/models",
                CachedModels = ["deepseek-flash", "deepseek-chat", "deepseek-reasoner"] });
            CheckActions(environment);
            CheckCrashButton(field);
            CheckPreflightReview(field);
            CheckLiveText();
            WithDispatcherContext(() => CheckPagedHistory(environment));
            WithDispatcherContext(() => CheckViewHandoff(environment));
            Check(environment, false, 790, 524);
            Check(environment, true, 475, 394);
            Check(environment, true, 810, 560, wallpaper: true);
        } finally {
            MotionPreferences.Suppressed = suppressed;
            field.SetValue(LauncherAgentConfigStore.Storage, prior);
        }
        environment.AssertNoForbiddenIo();
    }

    private sealed class PreflightBody : StackPanel, IGlassDialogContent, PCLCS.IDialogCancelHost
    {
        public double PreferredWidth => 540;
        public Action? CompleteDialog { get; set; }
    }

    private static void CheckPreflightReview(System.Reflection.FieldInfo field)
    {
        var findings = new ModDependencyInspector.InspectionReport();
        findings.Issues.Add(new ModDependencyInspector.InspectionIssue {
            IsError = true, Kind = ModDependencyInspector.IssueKind.MissingRequired,
            Message = @"secret C:\Users\server-private\mods", Owner = new() { Id = "private-name", RootPath = "private-path" }
        });
        var summary = LaunchDependencyCheck.DiagnosisSummary(findings);
        Native.Check(summary.Contains('1') && !summary.Contains("private") && !summary.Contains("secret"),
            "The preflight summary exposed unreviewed file metadata.");
        int opens = 0;
        var report = new PCLCS.LegacyLaunchDependencyReport { OpenDiagnosis = () => opens++ };
        foreach (int regularChoice in new[] { 1, 2, 3 })
            Native.Check(LaunchDependencyCheck.Confirm(report, _ => regularChoice) == regularChoice && opens == 0,
                "Ordinary launch choices triggered Agent.");
        int choice = LaunchDependencyCheck.Confirm(report, ask => {
            var body = new PreflightBody();
            LaunchDependencyCheck.OfferDiagnosis(body, body, ask!);
            var request = new ModMain.MyMsgBoxConverter { Title = "启动前模组检查", Text = "",
                ContentFactory = () => body, Button1 = "修复", Button2 = "取消启动", Button3 = "仍然启动" };
            using var dialog = new GlassMessageDialog(request, () => { }, _ => { });
            var action = body.Children.OfType<Button>().Single();
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(request.IsExited && request.Result is 2 && opens == 0 && !action.IsEnabled,
                "Preflight diagnosis did not dismiss through the cancellation path.");
            return (int)request.Result!;
        });
        Native.Check(choice == 2 && opens == 1, "The preflight handoff did not cancel exactly once.");
        var cfg = LauncherAgentConfigStore.Current;
        try {
            field.SetValue(LauncherAgentConfigStore.Storage, cfg with { Enabled = false });
            Native.Check(LaunchDependencyCheck.Confirm(report, ask => ask == null ? 1 : 0) == 1 && opens == 1,
                "Disabled Agent still offered a preflight review.");
        } finally { field.SetValue(LauncherAgentConfigStore.Storage, cfg); }
    }

    private static void CheckCrashButton(System.Reflection.FieldInfo field)
    {
        var cfg = LauncherAgentConfigStore.Current;
        static GlassMessageDialog Crash() => new(new ModMain.MyMsgBoxConverter {
            Title = "Minecraft 出现错误", Text = "fixture", Button1 = "确定"
        }, () => { }, _ => { });
        using var enabled = Crash();
        var button = (Button)Native.Get(enabled, "_agentDiagnosis")!;
        try {
            field.SetValue(LauncherAgentConfigStore.Storage, cfg with { Enabled = false });
            Native.Call(enabled.GetType(), "UpdateAgentDiagnosis", enabled);
            using var disabled = Crash();
            Native.Check(button.Visibility == Visibility.Collapsed && Native.Get(disabled, "_agentDiagnosis") == null,
                "Disabling Agent left a crash diagnosis button.");
        } finally { field.SetValue(LauncherAgentConfigStore.Storage, cfg); }
    }

    // The streamed answer renders its Markdown as it arrives and ends identical to a reply opened from history.
    private static void CheckLiveText()
    {
        var live = new GlassAgentLiveText();
        string Text() => new TextRange(live.Document.ContentStart, live.Document.ContentEnd).Text;
        live.SetTarget("先看结论：**钠");
        Native.Check(Text().Contains("先看结论：钠") && !Text().Contains("**") &&
            live.Document.Blocks.FirstBlock is Paragraph { Inlines.LastInline: Span { FontWeight: var weight } } && weight == FontWeights.Bold,
            "Dangling bold was not closed while streaming.");
        live.SetTarget("先看结论：**钠**可以保留。\n\n| 模组 | 版本 |\n");
        Native.Check(!Text().Contains('|') && !live.Document.Blocks.OfType<Table>().Any(), "A table header appeared before its delimiter row.");
        live.SetTarget("先看结论：**钠**可以保留。\n\n| 模组 | 版本 |\n| --- | --- |\n| 钠 | 0.8 |");
        Native.Check(live.Document.Blocks.OfType<Table>().Count() == 1, "A streamed table did not render.");
        string final = "先看结论：**钠**可以保留。\n\n| 模组 | 版本 |\n| --- | --- |\n| 钠 | 0.8 |\n\n1. 第一步\n2. 第二步";
        live.Complete(final);
        var expected = GlassAgentMarkdown.Render(final).Document;
        Native.Check(Text() == new TextRange(expected.ContentStart, expected.ContentEnd).Text && live.Document.Blocks.Count == expected.Blocks.Count,
            "The completed live text differs from the rendered reply.");
        var restarted = new GlassAgentLiveText();
        restarted.SetTarget("先读取日志。");
        restarted.SetTarget("");
        Native.Check(!restarted.HasText && restarted.Document.Blocks.Count == 0, "Commentary taken by a tool call stayed in the live text.");
    }

    private static void CheckActions(FixtureEnvironment environment)
    {
        var message = new AgentChatMessageRecord { Role = "assistant", Text = "fixture" };
        var actions = new AgentActionLog(message);
        actions.Answer.Append("<thi").Append("nk>private draft</think>先读取日志。");
        actions.Begin("a", "fs_read", Path.Combine(environment.Root, "latest.log"), 200);
        actions.Begin("b", "fs_read", Path.Combine(environment.Root, ".env.local"), 210);
        actions.Answer.Append("再核对环境。");
        actions.Begin("c", "shell_exec", "sensitive-command", 240);
        actions.Begin("d", "web_fetch", "https://example.invalid/private?token=fixture", 290);
        actions.Answer.Append("完成。");
        actions.Begin("d", "web_fetch", null, 291);
        actions.End("b", """{"ok":false,"error":"private-result"}""", false, 310);
        actions.End("a", """{"emittedLines":34}""", false, 590);
        var step = actions.AwaitApproval("c", "shell_exec")!;
        Native.Check(step.State == AgentActionState.Approval, "Approval was not associated with the correct call.");
        step.State = AgentActionState.Denied;
        actions.End("c", """{"ok":false}""", false, 2000);
        actions.Finish(2300);
        message.Text = actions.TakeVisibleText();
        actions.Answer.Append("<draft>unfinished");
        Native.Check(actions.TakeVisibleText() == "", "Unfinished draft became visible.");
        actions.Answer.Append("`<think>`");
        Native.Check(actions.TakeVisibleText() == "`<think>`", "Literal code was removed.");
        Native.Check(actions.Steps.Count == 4 && actions.Steps[0].Target == "latest.log" &&
            actions.Steps[0].DurationMs == 390 && actions.Steps[0].Summary == "34 行" &&
            actions.Steps[1].Target == "" && actions.Steps[1].State == AgentActionState.Failed &&
            actions.Steps[2].State == AgentActionState.Denied && actions.Steps[2].Target == "" &&
            actions.Steps[3].State == AgentActionState.Interrupted && actions.Steps[3].Target == "example.invalid",
            "Tool outcomes, ordering, or privacy changed.");
        var history = new LauncherAgentChatHistoryStore(Path.Combine(environment.Root, "actions"), LauncherApplicationServices.Session.Platform.Credentials!);
        history.SaveThread(new AgentChatThreadRecord { Messages = [message] });
        var saved = history.LoadAll().Single().Messages.Single();
        Native.Check(saved.ElapsedMs == 2300 && saved.Text == "完成。" &&
            saved.Actions.Select(a => a.Progress).SequenceEqual(new[] { "先读取日志。", "", "再核对环境。", "" }),
            "Activity boundaries or final answer lost across a history reload.");
        Native.Check(saved.Actions.Count == 4 && saved.Actions[2].State == AgentActionState.Denied, "Lost activity in history.");
        string file = Path.Combine(environment.Root, "notes.txt");
        File.WriteAllText(file, "API_KEY=private-fixture-value\nTrace info");
        var attached = GlassAgentChatView.ReadAttachment(file);
        Native.Check(attached.Text.Contains("Trace info") && !attached.Text.Contains("private-fixture-value"), "Attachment leaked a key.");
        string secret = Path.Combine(environment.Root, ".env");
        File.WriteAllText(secret, "never read");
        try {
            GlassAgentChatView.ReadAttachment(secret);
            throw new InvalidOperationException("Attachment accepted a private file.");
        } catch (InvalidDataException) { }
    }

    private sealed class PausedModel(bool probeTool = false, bool ignoreCancellation = false) : IChatClient
    {
        public readonly TaskCompletionSource Paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Second = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly System.Collections.Concurrent.ConcurrentQueue<string[]> Calls = new();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Enqueue(messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text).ToArray());
            int turn = Calls.Count;
            if (probeTool) {
                if (turn == 1) {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "<think>private-reasoning</think>正在检查记录。");
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("private-call", "fixture_probe",
                        new Dictionary<string, object?> { ["path"] = "private-argument" })]) { FinishReason = ChatFinishReason.ToolCalls };
                } else {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "<draft>private-draft");
                    await First.Task.WaitAsync(cancellationToken);
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "</draft>检查完成。") { FinishReason = ChatFinishReason.Stop };
                }
                yield break;
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, turn switch {
                1 => "已检查实例目录。", 2 => "我会保留原来的配置。", _ => "已处理。" });
            if (turn == 1) {
                Paused.TrySetResult();
                if (ignoreCancellation) await First.Task;
                else await First.Task.WaitAsync(cancellationToken);
                yield return new ChatResponseUpdate(ChatRole.Assistant, "共 2 个实例。");
            }
            if (turn == 2) await Second.Task.WaitAsync(cancellationToken);
            if (turn == 5) await Task.Delay(Timeout.Infinite, cancellationToken);
            yield return new ChatResponseUpdate { Role = ChatRole.Assistant, FinishReason = ChatFinishReason.Stop };
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static void WithDispatcherContext(Action check)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        try { check(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void CheckViewHandoff(FixtureEnvironment environment)
    {
        var history = new LauncherAgentChatHistoryStore(Path.Combine(environment.Root, "agent-handoff"),
            LauncherApplicationServices.Session.Platform.Credentials!);
        const int archived = 72;
        history.SaveThread(new AgentChatThreadRecord {
            Messages = Enumerable.Range(1, archived).Select(n => new AgentChatMessageRecord { Text = $"past {n}" }).ToList()
        });
        var model = new PausedModel();
        var classicConfig = classic::PCL.LauncherAgentConfigStore.Storage;
        var field = Native.Field(typeof(AgentConfigurationStore), "_cached");
        var previousConfig = field.GetValue(classicConfig);
        field.SetValue(classicConfig, LauncherAgentConfigStore.Current);
        using var conversation = new AgentConversation(LauncherAgentConfigStore.Storage, history,
            LauncherAgentRuntimeHost.CreateBridges(), _ => model);
        using var source = new GlassAgentChatView(conversation);
        var window = new Window { Width = 725, Height = 500, Content = source, WindowStyle = WindowStyle.None,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false };
        try {
            window.Show();
            VisualAssetChecks.Pump(() => source.IsHistoryReady, "attach original chat");
            var composer = (TextBox)Native.Get(source, "_inputBox")!;
            composer.Text = "一次请求";
            var turn = (Task)Native.Call(source.GetType(), "SubmitInputAsync", source)!;
            VisualAssetChecks.Pump(() => conversation.ActiveActions?.PeekVisibleText() == "已检查实例目录。", "observe first chunk");
            var modelSession = conversation.ModelSession;
            var thread = conversation.ActiveThread!;
            composer.Text = "尚未发送";
            VisualAssetChecks.Drain();
            source.Scroll.ScrollToVerticalOffset(18);
            VisualAssetChecks.Pump(() => Math.Abs(source.Scroll.VerticalOffset - 18) < 1, "read above the active reply");
            var rows = ((Panel)Native.Get(source, "_messagesPanel")!).Children;
            ((Button)rows[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VisualAssetChecks.Drain();
            int visible = rows.Count;
            Native.Check(conversation.ReadingStart is > 0 && visible > 30, "Reading an earlier page was not recorded.");
            var oldLive = Native.Get(source, "_live");
            Native.Check(oldLive != null, "Missing original streaming bubble.");
            // First abandon a candidate. The original remains bound to the same in-flight turn.
            using (var abandoned = new classic::PCL.GlassAgentChatView(conversation))
            {
                window.Content = abandoned;
                VisualAssetChecks.Pump(() => abandoned.IsHistoryReady && abandoned.IsBusy, "bind candidate before rollback");
                window.Content = source;
            }
            Native.Check(source.IsBusy && ReferenceEquals(oldLive, Native.Get(source, "_live")),
                "Rolling back a target rebuilt or canceled the live source.");
            using var classic = new classic::PCL.GlassAgentChatView(conversation);
            window.Content = classic;
            VisualAssetChecks.Pump(() => classic.IsHistoryReady && classic.IsBusy &&
                ((Panel)Native.Get(classic, "_messagesPanel")!).Children.Count == visible,
                "bind classic chat to the live response and the existing page range");
            source.Dispose();
            var live = (classic::PCL.GlassAgentChatView.LiveAssistantHandles)Native.Get(classic, "_live")!;
            Native.Check(live.Text is { } prefix &&
                new TextRange(prefix.Document.ContentStart, prefix.Document.ContentEnd).Text.Contains("已检查实例目录。"),
                "The replacement began typing the existing response from scratch.");
            Native.Check(Native.Get(source, "_observation") == null && Native.Get(source, "_ticker") == null &&
                ((TextBox)Native.Get(classic, "_inputBox")!).Text == "尚未发送" &&
                !ReferenceEquals(oldLive, Native.Get(classic, "_live")) && model.Calls.Count == 1,
                "A replacement retained the source visual, timer or subscription, sent a second request, or dropped a draft.");
            using var returned = new GlassAgentChatView(conversation);
            window.Content = returned;
            VisualAssetChecks.Pump(() => returned.IsHistoryReady && returned.IsBusy &&
                ((Panel)Native.Get(returned, "_messagesPanel")!).Children.Count == visible, "return to the modern chat");
            classic.Dispose();
            model.First.SetResult();
            VisualAssetChecks.Pump(() => turn.IsCompleted, "finish the original turn after two replacements");
            turn.GetAwaiter().GetResult();
            Native.Check(ReferenceEquals(modelSession, conversation.ModelSession) && ReferenceEquals(thread, conversation.ActiveThread) &&
                model.Calls.Count == 1 && !returned.IsBusy && thread.Messages.Count == archived + 2 &&
                ((Panel)Native.Get(returned, "_messagesPanel")!).Children.Count == visible &&
                ((TextBox)Native.Get(returned, "_inputBox")!).Text == "尚未发送" &&
                history.LoadAll().Single().Messages[^1].Text == "已检查实例目录。共 2 个实例。",
                "Handoff duplicated or truncated the reply, or consumed unrelated composer text.");
        } finally {
            model.First.TrySetResult();
            field.SetValue(classicConfig, previousConfig);
            window.Content = null;
            window.Close();
        }
    }

    private static void CheckPagedHistory(FixtureEnvironment environment)
    {
        var history = new LauncherAgentChatHistoryStore(Path.Combine(environment.Root, "chat-paging"), LauncherApplicationServices.Session.Platform.Credentials!);
        var medium = new AgentChatThreadRecord { Messages = Enumerable.Range(1, 59)
            .Select(i => new AgentChatMessageRecord { Text = $"line {i}" }).ToList() };
        medium.Messages.Insert(12, new() { Role = "assistant", ToolSummaries = ["mod_inspect"] });
        medium.Messages.Insert(31, new() { Role = "assistant" });
        history.SaveThread(medium);
        var large = new AgentChatThreadRecord { Messages = Enumerable.Range(1, 1000)
            .Select(i => new AgentChatMessageRecord { Text = $"message {i}" }).ToList() };
        history.SaveThread(large);

        using var conversation = new AgentConversation(LauncherAgentConfigStore.Storage, history,
            LauncherAgentRuntimeHost.CreateBridges());
        using var view = new GlassAgentChatView(conversation);
        var window = new Window { Width = 775, Height = 540, Content = view, Left = -24000, Top = -24000,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        var rows = ((StackPanel)Native.Get(view, "_messagesPanel")!).Children;
        var input = (TextBox)Native.Get(view, "_inputBox")!;
        var scroll = view.Scroll;
        double maxSubmitMs = 0;
        bool AtBottom() => scroll.ScrollableHeight > 0 && Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset) < 2;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Task Send(PausedModel model, string text) {
            Native.Set(view.Conversation, "_runtime", LauncherAgentRuntimeHost.CreateRuntime(model, new SessionScopedApprovalGate()));
            Native.Set(view.Conversation, "_runtimeConfig", LauncherAgentConfigStore.Current);
            input.Text = text;
            long start = Stopwatch.GetTimestamp();
            var pending = (Task)Native.Call(view.GetType(), "SubmitInputAsync", view)!;
            maxSubmitMs = Math.Max(maxSubmitMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            return pending;
        }
        try {
            long started = Stopwatch.GetTimestamp();
            window.Show();
            VisualAssetChecks.Pump(() => view.IsHistoryReady && AtBottom(), "open recent messages only");
            double initialMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var threads = (List<AgentChatThreadRecord>)Native.Get(view.Conversation, "_threads")!;
            var original = threads.Single(t => t.Id == large.Id);
            var next = threads.Single(t => t.Id == medium.Id);
            int page = rows.Count - 1;
            Native.Check(original.Messages.Count == 1000 && page is > 0 and <= 32 && rows[0] is Button &&
                ((TextBox)((Border)rows[^1]).Child).Text == "message 1000", "The first page lost the newest bubble or replayed all history.");

            scroll.ScrollToVerticalOffset(18);
            VisualAssetChecks.Pump(() => Math.Abs(scroll.VerticalOffset - 18) < 1, "position history reader");
            var anchor = (FrameworkElement)rows[1];
            double top = anchor.TranslatePoint(default, scroll).Y;
            Click((Button)rows[0]);
            ((FrameworkElement)rows[^1]).MinHeight = 180; // Simultaneous output below the anchor.
            VisualAssetChecks.Pump(() => rows.Count == 2 * page + 1 &&
                Math.Abs(anchor.TranslatePoint(default, scroll).Y - top) < 1 &&
                scroll.VerticalOffset > 180, "prepend a page without including output growth in the anchor");
            scroll.ScrollToTop();
            VisualAssetChecks.Pump(() => rows.Count == 3 * page + 1 && scroll.VerticalOffset > 1, "page automatically at the top");
            Click((Button)rows[0]);
            Native.Call(view.GetType(), "SelectThread", view, next);
            VisualAssetChecks.Pump(AtBottom, "ignore pending anchor from another thread");
            Native.Check(rows.Count == page + 1 && ((TextBox)((Border)rows[^1]).Child).Text == "line 59",
                "Switching threads retained an old page or scroll operation.");

            var model = new PausedModel();
            var turn = Send(model, "continue here");
            VisualAssetChecks.Pump(() => model.Calls.Count == 1 && AtBottom(), "start a live reply on a paged transcript");
            Native.Check(next.Messages[^1].Text.Length == 0 && history.LoadAll().First().Messages[^1].Text == "（已停止生成）",
                "The interrupted-turn status was absent on disk or appeared in the live reply.");
            var live = rows[^1];
            var request = new AgentApprovalRequest("mod_toggle", AgentApprovalTier.L1ScopedWrite, "fixture");
            var decision = (Task<AgentApprovalDecision>)Native.Call(typeof(AgentConversation), "RequestApprovalAsync", view.Conversation,
                request, CancellationToken.None)!;
            var approval = (FrameworkElement)Native.Get(view, "_approvalCard")!;
            VisualAssetChecks.Pump(() => approval.IsVisible, "display approval while paging");
            while (rows[0] is Button more) {
                int previous = rows.Count;
                Click(more);
                VisualAssetChecks.Drain();
                Native.Check(rows.Count > previous && rows.Count <= previous + page && ReferenceEquals(rows[^1], live) &&
                    approval.IsVisible && !decision.IsCompleted, "Paging replaced a live bubble or its approval.");
            }
            Click((Button)Native.Get(view, "_denyApprovalBtn")!);
            Native.Check(decision.IsCompletedSuccessfully && decision.Result.Outcome == AgentApprovalOutcome.Denied,
                "Paged approval did not reach the waiting tool.");
            model.First.SetResult();
            VisualAssetChecks.Pump(() => turn.IsCompleted, "finish the live reply and its archive write");
            turn.GetAwaiter().GetResult();
            var users = rows.OfType<Border>().Select(row => row.Child).OfType<TextBox>().Select(box => box.Text);
            Native.Check(rows.Count == 62 && users.SequenceEqual(next.Messages.Where(m => m.Role == "user").Select(m => m.Text)) &&
                ReferenceEquals(live, rows[^1]) && next.Messages[^1].Text == "已检查实例目录。共 2 个实例。",
                "Paging lost a tool-only message, exposed placeholders, or duplicated a reply.");
            string file = (string)Native.Get(history, "HistoryFilePath")!;
            Native.Check(LauncherAgentChatHistoryStore.ReadHistory(file, LauncherApplicationServices.Session.Platform.Credentials!, migrate: false)!.First().Messages
                .Select(m => m.Text).SequenceEqual(next.Messages.Select(m => m.Text)), "A turn completed before its full archive was committed.");

            void DeleteCurrent() {
                var delete = (Task)Native.Call(view.GetType(), "DeleteConfirmedThreadAsync", view, next)!;
                VisualAssetChecks.Pump(() => delete.IsCompleted, "delete a selected conversation");
                delete.GetAwaiter().GetResult();
            }
            input.Text = "unsent draft";
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                DeleteCurrent();
                Native.Check(view.Conversation.ActiveThread == next && threads.Contains(next) &&
                    input.IsEnabled && input.Text == "unsent draft" && ReferenceEquals(live, rows[^1]),
                    "A rejected archive replacement removed a draft, thread or visible messages.");
            }
            DeleteCurrent();
            Native.Call(view.GetType(), "SelectThread", view, next);
            Native.Check(threads.Single() == original && view.Conversation.ActiveThread == original &&
                history.LoadAll().Single().Id == original.Id, "A stale drawer entry reopened a deleted conversation.");

            var closingModel = new PausedModel();
            var closing = Send(closingModel, "close during this turn");
            VisualAssetChecks.Pump(() => closingModel.Calls.Count == 1, "start interrupted turn");
            // Only process shutdown interrupts the stream. Hold the real writer behind an unrelated
            // operation so neither a view detach nor shutdown can synchronously drain the writer.
            using var releaseWriter = new ManualResetEventSlim();
            var blocker = (Task<bool>)Native.Method(history.GetType(), "Enqueue").MakeGenericMethod(typeof(bool))
                .Invoke(null, [new Func<bool>(() => releaseWriter.Wait(TimeSpan.FromSeconds(4)))])!;
            Task<List<AgentChatThreadRecord>> reopened;
            try {
                view.Dispose();
                Native.Check(conversation.IsBusy && !closing.IsCompleted, "Detaching a view stopped its model session.");
                conversation.Dispose();
                reopened = new LauncherAgentChatHistoryStore(Path.GetDirectoryName(file)!, LauncherApplicationServices.Session.Platform.Credentials!).LoadAllAsync();
                Native.Check(!blocker.IsCompleted && !reopened.IsCompleted, "Shutting down waited for or bypassed the chat queue.");
            } finally { releaseWriter.Set(); }
            var interrupted = reopened.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult().Single().Messages;
            Native.Check(interrupted.Count == 1002 && interrupted[^2].Text == "close during this turn" &&
                interrupted[^1].Text == "（已停止生成）" && interrupted[^1].ElapsedMs != null,
                "Closing during streaming left only an in-flight placeholder.");
            history.ClearAll();
            VisualAssetChecks.Pump(() => closing.IsCompleted, "drain a turn after the view closed");
            closing.GetAwaiter().GetResult();
            Native.Check(history.LoadAll().Count == 0, "A late completion recreated the closed conversation.");
            Console.WriteLine($"CHAT messages=1000 firstPage={page} showToBottomMs={initialMs:F2} " +
                $"maxSynchronousSubmitMs={maxSubmitMs:F2} samples=2");
        } finally { window.Content = null; window.Close(); }
    }

    private static void CheckToolExit(GlassAgentChatView view, LauncherAgentChatHistoryStore history, string file)
    {
        int calls = 0;
        async Task<string> Probe(string path, CancellationToken token) {
            if (path != "private-argument") throw new InvalidOperationException("Missing synthetic tool argument.");
            Interlocked.Increment(ref calls);
            await Task.Delay(60, token);
            return """{"emittedLines":5,"details":"private-result"}""";
        }
        var model = new PausedModel(probeTool: true);
        var options = new PCLLF.Agent.Core.Runtime.PclAgentOptions {
            EnableAgentSkills = false,
            ExtraTools = [AIFunctionFactory.Create(Probe, "fixture_probe")]
        };
        Native.Set(view.Conversation, "_runtime", LauncherAgentRuntimeHost.CreateRuntime(model, new SessionScopedApprovalGate(), options));
        Native.Set(view.Conversation, "_runtimeConfig", LauncherAgentConfigStore.Current);
        ((TextBox)Native.Get(view, "_inputBox")!).Text = "check records";
        var turn = (Task)Native.Call(view.GetType(), "SubmitInputAsync", view)!;
        var current = view.Conversation.ActiveThread!;
        VisualAssetChecks.Pump(() => turn.IsCompleted || (model.Calls.Count == 2 &&
            current.Messages[^1].Actions is [{ State: AgentActionState.Completed }] &&
            view.Conversation.ActiveActions is AgentActionLog { Answer.Length: > 0 }), "pause after the first tool result");
        Native.Check(!turn.IsCompleted && calls == 1, "The offline tool did not run exactly once before the simulated exit.");

        // The normal termination host kills the process without raising Window.Closed.
        // Run that path on a worker with the dispatcher deliberately not pumping.
        string? atExit = null;
        bool flushed = false;
        Task.Run(() => PCLCS.Startup.LegacyMainTermination.EndProgramForce(0, new PCLCS.Startup.LegacyMainTerminationHost {
            MarkEnding = () => { }, DisableAnimations = () => { }, SaveAll = () => { }, DescribeCode = _ => "fixture",
            FlushLog = () => flushed = true, Kill = () => atExit = File.ReadAllText(file)
        })).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        var saved = history.LoadAll().Single();
        var reply = saved.Messages[^1];
        Native.Check(flushed && atExit != null && atExit == File.ReadAllText(file) && view.IsBusy &&
            saved.Id == current.Id && reply.Text == "（已停止生成）" && reply.ElapsedMs is > 0 &&
            reply.Actions is [{ Tool: "fixture_probe", State: AgentActionState.Completed, Progress: "正在检查记录。", Summary: "5 行" }] &&
            reply.Actions[0].DurationMs == current.Messages[^1].Actions[0].DurationMs &&
            reply.ElapsedMs >= reply.Actions[0].DurationMs && !System.Text.Json.JsonSerializer.Serialize(saved).Contains("private-"),
            "Force exit lost public tool progress or disclosed a raw draft, argument, call identifier or result.");

        model.First.SetResult();
        VisualAssetChecks.Pump(() => turn.IsCompleted, "finish the interrupted-turn fixture");
        turn.GetAwaiter().GetResult();
        Native.Check(history.LoadAll().Single().Messages[^1].Text == "检查完成。", "The recovery snapshot replaced a final answer.");
        var clear = view.ClearAllHistoryAsync();
        VisualAssetChecks.Pump(() => clear.IsCompleted, "erase the tool fixture");
        clear.GetAwaiter().GetResult();
    }

    private static void CheckUnresponsiveClear(GlassAgentChatView view, LauncherAgentChatHistoryStore history, string file)
    {
        var model = new PausedModel(ignoreCancellation: true);
        Native.Set(view.Conversation, "_runtime", LauncherAgentRuntimeHost.CreateRuntime(model, new SessionScopedApprovalGate()));
        Native.Set(view.Conversation, "_runtimeConfig", LauncherAgentConfigStore.Current);
        var input = (TextBox)Native.Get(view, "_inputBox")!;
        var send = (Button)Native.Get(view, "_actionCircleButton")!;
        var queue = (Panel)Native.Get(view, "_queuePanel")!;
        var rows = (Panel)Native.Get(view, "_messagesPanel")!;
        var previous = view.Conversation.ActiveThread;
        Task Submit() => (Task)Native.Call(view.GetType(), "SubmitInputAsync", view)!;
        input.Text = "unresponsive model";
        var turn = Submit();
        try {
            VisualAssetChecks.Pump(() => model.Paused.Task.IsCompleted, "wait for provider ignoring cancellation");
            input.Text = "queued, never sent";
            Native.Check(Submit().IsCompletedSuccessfully, "Queue submission did not return immediately.");
            input.Text = "preserve my draft";
            history.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var blocked = view.ClearAllHistoryAsync();
                VisualAssetChecks.Pump(() => blocked.IsCompleted, "report failed clear before the provider returns");
                Native.Check(blocked.Exception?.GetBaseException() is IOException && !turn.IsCompleted &&
                    view.Conversation.ActiveThread == previous && queue.Children.Count == 1 &&
                    rows.Children.Count == 2 && input.Text == "preserve my draft", "A failed clear lost the live conversation or draft.");
            }
            var clear = view.ClearAllHistoryAsync();
            VisualAssetChecks.Pump(() => clear.IsCompleted, "erase visible history before the provider returns");
            clear.GetAwaiter().GetResult();
            Native.Check(!File.Exists(file) && view.Conversation.ActiveThread != previous && !turn.IsCompleted &&
                queue.Children.Count == 0 && rows.Children.Count == 0 && input.Text == "preserve my draft" && !send.IsEnabled,
                "The canceled provider held cleared messages on screen, lost a draft or re-enabled submission.");
            input.Text = "draft for the next thread";
            Native.Check(Submit().IsCompletedSuccessfully && input.Text == "draft for the next thread" &&
                model.Calls.Count == 1 && queue.Children.Count == 0, "A replacement draft was delivered to an obsolete session.");
        } finally { model.First.TrySetResult(); }
        VisualAssetChecks.Pump(() => turn.IsCompleted, "release the request slot after delayed cancellation");
        turn.GetAwaiter().GetResult();
        Native.Check(!view.IsBusy && send.IsEnabled && model.Calls.Count == 1 && !File.Exists(file) &&
            rows.Children.Count == 0 && queue.Children.Count == 0 && input.Text == "draft for the next thread",
            "The delayed response revived a cleared conversation or consumed new input.");
        input.Clear();
    }

    private static void CheckQueue(GlassAgentChatView view, Action<string> capture)
    {
        view.StartNewThread();
        var model = new PausedModel();
        var runtime = LauncherAgentRuntimeHost.CreateRuntime(model, new SessionScopedApprovalGate());
        Native.Set(view.Conversation, "_runtime", runtime);
        Native.Set(view.Conversation, "_runtimeConfig", LauncherAgentConfigStore.Current);
        var input = (TextBox)Native.Get(view, "_inputBox")!;
        var queue = (StackPanel)Native.Get(view, "_queuePanel")!;
        var thread = view.Conversation.ActiveThread!;
        Task Send(string text) {
            input.Text = text;
            return (Task)Native.Call(view.GetType(), "SubmitInputAsync", view)!;
        }
        var turn = Send("查看实例目录");
        VisualAssetChecks.Pump(() => model.Calls.Count == 1, "start queued conversation");
        Send("然后检查模组").GetAwaiter().GetResult();
        Send("保留原来的配置").GetAwaiter().GetResult();
        Send("最后列出建议").GetAwaiter().GetResult();
        Native.Check(queue.Children.Count == 3 && thread.Messages.Count == 2, "Pending messages were sent too early.");
        input.Text = "还在编辑";
        capture("queue");
        var scroller = (ScrollViewer)Native.Get(view, "_steeringBar")!;
        void WholeRows() {
            foreach (DockPanel row in queue.Children) {
                var card = (Border)row.Children[1];
                double top = card.TranslatePoint(new Point(), scroller).Y;
                double bottom = top + card.ActualHeight;
                if (bottom > 0 && top < scroller.ActualHeight)
                    Native.Check(top >= 0 && bottom <= scroller.ActualHeight + .1, "Queue clipped a visible message.");
            }
        }
        WholeRows();
        Send("测试队列滚动后移除这条消息").GetAwaiter().GetResult();
        input.Text = "还在编辑";
        capture("overflow");
        Native.Check(scroller.ScrollableHeight > 0 && scroller.VerticalOffset > 0, "Queue did not follow the latest row.");
        WholeRows();
        scroller.LineUp();
        VisualAssetChecks.Drain();
        WholeRows();
        var host = Window.GetWindow(view);
        var oldSize = (host.Width, host.Height);
        (host.Width, host.Height) = (475, 394);
        capture("queue-small");
        WholeRows();
        (host.Width, host.Height) = oldSize;
        VisualAssetChecks.Drain();
        var extra = (Border)((DockPanel)queue.Children[3]).Children[1];
        ((Button)((DockPanel)extra.Child).Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        VisualAssetChecks.Drain();
        WholeRows();
        var disc = (PCLLF.Wpf.Glass.GlassSurface)((DockPanel)queue.Children[1]).Children[0];
        var arrow = (Button)disc.Child;
        Native.Check(disc.ActualWidth == disc.ActualHeight && disc.CornerRadius.TopLeft == disc.Width / 2, "Arrow lost its glass disc.");
        Native.Check((string)arrow.ToolTip == "直接发送", "Direct send missing.");
        arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        model.First.SetResult();
        VisualAssetChecks.Pump(() => model.Calls.Count >= 2 || turn.IsCompleted, "deliver injected message");
        VisualAssetChecks.Observe(150);
        capture("steering");
        Native.Check(queue.Children.Count == 2 && thread.Messages.Count == 4 &&
            thread.Messages[1].Text == "已检查实例目录。共 2 个实例。" && thread.Messages[2].Text == "保留原来的配置" &&
            model.Calls.ElementAt(1).Count(m => m == "保留原来的配置") == 1 &&
            !model.Calls.ElementAt(1).Contains("然后检查模组"),
            "Wrong reply boundary: " + string.Join("/", thread.Messages.Select(m => m.Text)) + " queue=" + queue.Children.Count);
        model.Second.SetResult();
        VisualAssetChecks.Pump(() => turn.IsCompleted, "drain queue");
        turn.GetAwaiter().GetResult();
        Native.Check(model.Calls.Count == 4 && thread.Messages.Count == 8 && queue.Children.Count == 0 &&
            thread.Messages[3].Text == "我会保留原来的配置。" && thread.Messages[4].Text == "然后检查模组" &&
            thread.Messages[6].Text == "最后列出建议" && input.Text == "还在编辑", "FIFO, draft or split response lost.");
        var blocked = Send("正在执行");
        VisualAssetChecks.Pump(() => model.Calls.Count >= 5, "wait for cancellation");
        Send("尚未执行").GetAwaiter().GetResult();
        var history = view.Conversation.History;
        string file = (string)Native.Get(history, "HistoryFilePath")!;
        string unrelated = file + ".notes.tmp", temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(unrelated, "keep");
        File.WriteAllText(temp, "staged");
        var clear = view.ClearAllHistoryAsync();
        VisualAssetChecks.Pump(() => clear.IsCompleted, "cancel and erase chat archive");
        clear.GetAwaiter().GetResult();
        VisualAssetChecks.Pump(() => blocked.IsCompleted, "release the canceled request");
        Native.Check(blocked.IsCompleted && model.Calls.Count == 5 && queue.Children.Count == 0 &&
            ((Panel)Native.Get(view, "_messagesPanel")!).Children.Count == 0 &&
            !File.Exists(file) && !File.Exists(temp) && File.Exists(unrelated) &&
            view.Conversation.ModelSession == null && !view.IsBusy, "Clearing while busy retained messages or removed unrelated files.");
        CheckToolExit(view, history, file);
        CheckUnresponsiveClear(view, history, file);
    }

    private static void Check(FixtureEnvironment environment, bool dark, int width, int height, bool wallpaper = false)
    {
        var history = new LauncherAgentChatHistoryStore(Path.Combine(environment.Root, "ui-" + width), LauncherApplicationServices.Session.Platform.Credentials!);
        using var conversation = new AgentConversation(LauncherAgentConfigStore.Storage, history,
            LauncherAgentRuntimeHost.CreateBridges());
        using var home = new GlassHomePage(conversation);
        var stage = new Grid { Background = new SolidColorBrush(dark ? Color.FromRgb(26,27,31) : Color.FromRgb(238,241,245)) };
        stage.Resources["GlassTextBrush"] = dark ? Brushes.WhiteSmoke : Brushes.Black;
        PCLLF.Wpf.Glass.GlassMaterial.SetFallbackColor(stage, dark ? Color.FromRgb(42, 43, 47) : Color.FromRgb(250, 250, 251));
        PCLLF.Wpf.Glass.GlassMaterial.SetAlphaFallback(stage, true);
        if (wallpaper) {
            var bitmap = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "assets", "DefaultBackgroundNight.png")));
            bitmap.Freeze();
            var plane = new Image { Source = bitmap, Stretch = Stretch.UniformToFill, ClipToBounds = true };
            stage.Children.Add(plane);
            PCLLF.Wpf.Glass.GlassMaterial.SetWallpaperSource(stage, bitmap);
            PCLLF.Wpf.Glass.GlassMaterial.SetWallpaperHost(stage, plane);
        }
        stage.Children.Add(home);
        var window = new Window { Content = stage, Width = width, Height = height, Left = -24000, Top = -24000,
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        void Capture(string name) {
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            window.UpdateLayout();
            if (Environment.GetEnvironmentVariable("PCLLF_CHAT_TEST_RENDER") is not { Length: > 0 } output) return;
            Directory.CreateDirectory(output);
            var image = new RenderTargetBitmap((int)stage.ActualWidth, (int)stage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(stage);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = File.Create(Path.Combine(output, $"{name}-{width}.png"));
            encoder.Save(stream);
        }
        try {
            window.Show();
            home.SetActiveMode(true);
            var view = (GlassAgentChatView)Native.Get(home, "_agentChatView")!;
            var iconHost = (ContentPresenter)Native.Get(view, "_modelIconHost")!;
            object? idleIcon = iconHost.Content;
            for (int i = 0; i < 100; i++) home.RefreshAppearance();
            Native.Check(idleIcon != null && ReferenceEquals(iconHost.Content, idleIcon), "Idle refresh rebuilt the Agent icon.");
            VisualAssetChecks.Pump(() => view.IsHistoryReady, "load isolated assistant history");
            Capture("empty");
            void CheckSwitcherCorners() {
                if (!wallpaper || SystemParameters.HighContrast) return;
                var pill = (PCLLF.Wpf.Glass.GlassSurface)Native.Get(home, "_modeSwitcherBar")!;
                var plane = (FrameworkElement)Native.Get(Native.Get(pill, "_material")!, "_wallpaper")!;
                // Replay the actual wallpaper drawing without relying on a separate visual clip.
                // Both the base tint and the wallpaper must end at the same curved edge.
                var paint = VisualTreeHelper.GetDrawing(plane);
                Native.Check(paint != null && plane.ActualHeight > 0, "Switcher wallpaper did not render.");
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) dc.DrawDrawing(paint);
                foreach (int dpi in new[] { 96, 120, 144, 192 }) {
                    int w = (int)(plane.ActualWidth * dpi / 96), h = (int)(plane.ActualHeight * dpi / 96);
                    var bitmap = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
                    bitmap.Render(visual);
                    var pixels = new int[w * h];
                    bitmap.CopyPixels(pixels, w * 4, 0);
                    Native.Check(pixels[h / 2 * w + w / 2] != 0 && pixels[0] == 0 && pixels[w-1] == 0 &&
                        pixels[(h-1)*w] == 0 && pixels[^1] == 0, $"Wallpaper escaped the Home/Living pill at {dpi} DPI.");
                }
            }
            CheckSwitcherCorners();
            Native.Check(ReferenceEquals(home.ActiveScroll, view.Scroll), "AI page lost the active scroll target.");
            Native.Check(!Directory.Exists(Path.Combine(environment.Root, "ui-" + width)),
                "Opening an empty assistant must not create a conversation on disk.");
            var input = (TextBox)Native.Get(view, "_inputBox")!;
            var suggestions = (StackPanel)Native.Get(view, "_suggestions")!;
            var send = (Button)Native.Get(view, "_actionCircleButton")!;
            Native.Check(suggestions.IsVisible && !send.IsEnabled, "Expected empty state with example prompts.");
            ((Button)suggestions.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(input.Text.Contains("报错") && send.IsEnabled && !view.IsBusy, "Example prompt sent instead of filling the draft.");
            ((Button)suggestions.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(input.Text.Contains("报错") && input.Text.Contains("模组"), "An example erased the draft.");
            input.Clear();
            var attachments = view.Conversation.Draft.Files;
            var png = GlassAgentChatView.ReadAttachment(Path.Combine(AppContext.BaseDirectory, "assets", "DefaultBackground.png"));
            Native.Check(png.MediaType == "image/png" && png.ImageBytes is { Length: > 0 } && png.Text.Length == 0, "Lost PNG attachment.");
            attachments.Add(png);
            Native.Call(view.GetType(), "RefreshAttachments", view);
            Native.Check(send.IsEnabled, "A picture alone must be sendable.");
            Capture("attached");
            var strip = (WrapPanel)Native.Get(view, "_attachmentStrip")!;
            ((Button)strip.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(!send.IsEnabled && attachments.Count == 0, "Attachment not removed.");
            void CheckMenus(string prefix)
            {
                foreach (var (name, field) in new[] { ("ApprovalMenu", "_approvalButton"),
                    ("EffortMenu", "_effortButton"), ("ModelMenu", "_modelSelectorButton"), ("Context", "_usageButton"),
                    ("Attachments", "_plusButton") }) {
                    var button = (Button)Native.Get(view, field)!;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Capture(prefix + name);
                    var layer = (Canvas)Native.Get(view, "_pickerLayer")!;
                    Native.Check(layer.Children.Count == 1, "Expected one picker for " + name);
                    var menu = (PCLLF.Wpf.Glass.GlassSurface)layer.Children[0];
                    Native.Check(menu.BlurRadius > 0 && menu.Background is SolidColorBrush { Color.A: < 255 }, "Picker needs a glass surface.");
                    var anchor = button.TranslatePoint(new Point(), layer);
                    var pos = menu.TranslatePoint(new Point(), layer);
                    Native.Check(Math.Abs(pos.Y + menu.ActualHeight + 6 - anchor.Y) < 2 ||
                        Math.Abs(pos.Y - anchor.Y - button.ActualHeight - 6) < 2, "Menu detached vertically " + name);
                    Native.Check(pos.X >= 0 && pos.X <= anchor.X + button.ActualWidth &&
                        pos.X + menu.ActualWidth >= anchor.X && pos.X + menu.ActualWidth <= layer.ActualWidth + 1 &&
                        pos.Y >= 0 && pos.Y + menu.ActualHeight <= layer.ActualHeight + 1, "Picker clipped " + name);
                    // Simulate the press feedback still active when the menu opens.
                    var transform = button.RenderTransform;
                    var resting = new Point(Canvas.GetLeft(menu), Canvas.GetTop(menu));
                    button.RenderTransform = new ScaleTransform(MotionTokens.PressedScale, MotionTokens.PressedScale,
                        button.ActualWidth / 2, button.ActualHeight / 2);
                    window.UpdateLayout();
                    Native.Call(view.GetType(), "PositionPicker", view, null, EventArgs.Empty);
                    button.RenderTransform = transform;
                    Native.Check((new Point(Canvas.GetLeft(menu), Canvas.GetTop(menu)) - resting).Length < .01,
                        "Button press moved the open picker " + name);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Native.Check(layer.Children.Count == 0, "Picker did not close on second click.");
                }
            }
            CheckMenus("empty-");
            var thread = view.Conversation.ActiveThread!;
            thread.Title = "排查 Fabric 启动时的模组冲突";
            thread.Messages.Add(new() { Text = "为什么安装模组后启动不了？" });
            thread.Messages.Add(new() { Role = "assistant", ElapsedMs = 73200, Actions = [
                    new() { Progress = "我先看一下最新的启动日志，再核对实例里的模组。", Tool = "fs_read", Target = "latest.log", Summary = "126 行", State = AgentActionState.Completed, DurationMs = 220 },
                    new() { Tool = "mod_inspect", Summary = "52 个模组", State = AgentActionState.Completed, DurationMs = 1260 },
                    new() { Progress = "日志提到了加载器，我会对照崩溃报告确认原因。", Tool = "crash_analyze", State = AgentActionState.Completed, DurationMs = 457 }
                ],
                Text = "当前实例使用 **Fabric**。可以先检查以下两项：\n\n- 核对游戏版本与模组加载器。\n- 查看日志中的 \u0060Caused by\u0060，定位缺少的前置。" });
            var threads = (List<AgentChatThreadRecord>)Native.Get(view.Conversation, "_threads")!;
            threads.Add(new() { Title = "如何调整游戏内存和自定义 Java 参数", UpdatedAt = DateTimeOffset.UtcNow.AddHours(-2) });
            Native.Call(view.GetType(), "RenderActiveThreadMessages", view, false);
            Native.Call(view.GetType(), "RenderHistoryList", view);
            Capture("chat");
            var usage = (Button)Native.Get(view, "_usageButton")!;
            Native.Check(LauncherAgentConfigStore.Current.MaxContextWindowTokens == 856000, "Unexpected default context.");
            Native.Set(view.Conversation, "_contextTokens", 813199L);
            Native.Set(view.Conversation, "_receivedUsage", true);
            Native.Call(view.GetType(), "UpdateUsage", view);
            Native.Check(usage.ToolTip.ToString()!.Contains("94%") && usage.ToolTip.ToString()!.Contains("95%"), "Threshold rounded early.");
            Native.Set(view.Conversation, "_contextTokens", 214000L);
            Native.Set(view.Conversation, "_receivedUsage", true);
            Native.Call(view.GetType(), "UpdateUsage", view);
            Native.Check(usage.ToolTip.ToString()!.Contains("25%"), "Wrong context fraction.");
            Capture("activity");
            CheckMenus("");
            var panel = (StackPanel)Native.Get(view, "_messagesPanel")!;
            var bubble = (StackPanel)((Border)panel.Children[1]).Child;
            var answer = bubble.Children[^1];
            var sample = """
                ### 模组兼容性

                | 模组 | 加载器 | 版本 | 建议 |
                | :--- | :---: | ---: | --- |
                | **钠** | Fabric | `0.8.1` | 保留 |
                | Iris | Fabric | 1.10 | [查看 **更新**](https://example.invalid/iris) |
                | 光影 | — | 2.0 | A &amp; B<br>需要确认 |
                """;
            RichTextBox Markdown(string source) =>
                (RichTextBox)Native.Call(view.GetType(), "RenderMarkdownElement", view, source)!;
            var rendered = Markdown(sample);
            bubble.Children.Remove(answer);
            bubble.Children.Add(rendered);
            Capture("markdown");
            var table = rendered.Document.Blocks.OfType<Table>().SingleOrDefault();
            Native.Check(table?.RowGroups[0].Rows.Count == 4, "Markdown table or its rows disappeared.");
            var rows = table!.RowGroups[0].Rows;
            Native.Check(rows[0].Cells.Count == 4 && rows[1].Cells[1].TextAlignment == TextAlignment.Center &&
                rows[1].Cells[2].TextAlignment == TextAlignment.Right, "Lost Markdown table alignment.");
            var range = new TextRange(rendered.Document.ContentStart, rendered.Document.ContentEnd);
            Native.Check(range.Text.Contains("查看 更新") && range.Text.Contains("A & B") &&
                range.Text.Contains("需要确认") && range.Text.Contains("0.8.1"), "Lost table inlines.");
            bubble.Children.Remove(rendered);
            bubble.Children.Add(answer);
            var formats = Markdown("""
                3. 第三项
                   - 子项
                4. 第四项

                - [x] 已检查
                - [ ] ~~待修复~~

                ---

                > 引用 **粗体** [查看 `日志`](https://example.invalid)

                ```txt
                | 此处 | 不是表格 |
                | --- | --- |
                ```
                """);
            var doc = formats.Document;
            var content = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Native.Check(doc.Blocks.OfType<System.Windows.Documents.List>().First().StartIndex == 3 &&
                content.Contains("子项") && content.Contains("☑") && content.Contains("☐") &&
                content.Contains("查看 日志") && content.Contains("| 此处 |") && !doc.Blocks.OfType<Table>().Any() &&
                doc.Blocks.OfType<Paragraph>().Any(p => p.BorderThickness.Top > 0), "Markdown block regression.");
            var pending = new AgentChatMessageRecord { Role = "assistant" };
            var pendingLog = new AgentActionLog(pending);
            var response = (Border)view.BuildMessageBubble(pending, out var live, true);
            var stack = (StackPanel)response.Child;
            pendingLog.Answer.Append(sample[..(sample.Length / 2)]);
            live!.Refresh(pendingLog, 100);
            Native.Check(!stack.Children.OfType<RichTextBox>().Any() && live.Status.Text == "正在生成回复…" && pending.Text == "",
                "Partial table appeared as raw Markdown.");
            pendingLog.Answer.Append(sample[(sample.Length / 2)..]);
            pending.Text = pendingLog.TakeVisibleText();
            Native.Call(view.GetType(), "FinishActivity", view, live, pending, 300L);
            var complete = stack.Children.OfType<RichTextBox>().Single();
            Native.Check(complete.Document.Blocks.OfType<Table>().Count() == 1 && !complete.HasAnimatedProperties &&
                !stack.Children.Contains(live.Pending), "Expected one complete table without motion under reduced motion.");
            if (wallpaper) {
                var interrupted = new AgentChatMessageRecord { Role = "assistant" };
                var partial = new AgentActionLog(interrupted);
                var loading = (Border)view.BuildMessageBubble(interrupted, out var handles, true);
                panel.Children.RemoveAt(1);
                panel.Children.Add(loading);
                partial.Answer.Append("| 未完成的草稿 |");
                handles!.Refresh(partial, 100);
                Capture("pending");
                interrupted.Text = "（已停止生成）";
                Native.Call(view.GetType(), "FinishActivity", view, handles, interrupted, 280L);
                var stopped = ((Panel)loading.Child).Children.OfType<RichTextBox>().Single().Document;
                Native.Check(new TextRange(stopped.ContentStart, stopped.ContentEnd).Text.Trim() == interrupted.Text,
                    "Cancellation exposed an unfinished table.");
                panel.Children.Remove(loading);
                panel.Children.Add(response);
                MotionPreferences.Suppressed = false;
                if (MotionPreferences.AllowsAnimation) {
                    GlassAgentMarkdown.Reveal(complete);
                    Native.Check(complete.HasAnimatedProperties && complete.Opacity < 1, "Reply skipped fade-in.");
                    VisualAssetChecks.Pump(() => complete.Opacity >= .9999, "complete Markdown fade-in");
                }
                MotionPreferences.Suppressed = true;
                panel.Children.Remove(response);
                panel.Children.Add((Border)bubble.Parent);
            }
            var activity = bubble.Children.OfType<GlassAgentActivity>().Single();
            var toggle = (Button)activity.Children[0];
            var process = (Grid)activity.Children[1];
            var guide = (Border)process.Children[0];
            var timeline = (StackPanel)process.Children[1];
            Native.Check(timeline.Visibility == Visibility.Collapsed && bubble.Children[^1] is RichTextBox &&
                System.Windows.Automation.AutomationProperties.GetName(toggle).Contains("1 分 13 秒"),
                "Expected a collapsed timed summary and separate final answer.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(timeline.Children.Count == 4 && timeline.Children[0] is RichTextBox && timeline.Children[2] is RichTextBox,
                "Each batch must follow its commentary.");
            Capture("expanded");
            var group = (StackPanel)timeline.Children[1];
            ((Button)group.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Native.Check(((Panel)group.Children[1]).Children.Count == 2, "Lost grouped calls.");
            Capture("details");
            Native.Check(guide.IsVisible && guide.ActualHeight >= timeline.ActualHeight - 1 && timeline.Margin.Left > guide.Width,
                "Expanded progress lost its guide or indentation.");
            var last = thread.Messages.Last().Actions.Last();
            activity.Refresh(false, 0);
            last.State = AgentActionState.Running;
            bubble.Children[^1].Visibility = Visibility.Collapsed;
            activity.Refresh(true, 2400);
            Native.Check(!toggle.IsVisible && timeline.IsVisible && !guide.IsVisible, "Live activity has a history guide.");
            var liveBatch = (Panel)timeline.Children[3];
            Native.Check(System.Windows.Automation.AutomationProperties.GetName(liveBatch.Children[0]).Contains("正在分析崩溃日志"),
                "Missing live operation description.");
            Capture("running");
            last.State = AgentActionState.Completed;
            bubble.Children[^1].Visibility = Visibility.Visible;
            activity.Refresh(false, 73200);
            Native.Check(timeline.Visibility == Visibility.Collapsed && toggle.IsVisible, "Completion did not fold all earlier activity.");
            Native.Check(send.TranslatePoint(new Point(send.ActualWidth, 0), stage).X <= stage.ActualWidth,
                "The model selector pushed the send action off screen.");
            var setup = (Task)Native.Call(typeof(AgentConversation), "EnsureSessionAsync", view.Conversation, LauncherAgentConfigStore.Current, CancellationToken.None)!;
            VisualAssetChecks.Pump(() => setup.IsCompleted, "prepare offline UI session");
            setup.GetAwaiter().GetResult();
            Native.Check(view.Conversation.Runtime is not null, "No runtime to exercise thread isolation.");
            Native.Check(!suggestions.IsVisible && view.Scroll.IsVisible, "Suggestions overlapped the messages.");
            view.ToggleHistoryDrawer();
            Capture("history");
            var drawer = (Grid)Native.Get(view, "_drawerOverlay")!;
            Native.Check(drawer.IsVisible && drawer.IsHitTestVisible && drawer.Opacity == 1 &&
                ((Panel)Native.Get(view, "_historyListPanel")!).Children.Count == 2, "Drawer failed with reduced motion.");
            if (wallpaper) {
                view.CloseHistoryDrawer();
                WithDispatcherContext(() => CheckQueue(view, Capture));
                // Simulate returning to a long authored preset with LivingAgent enabled.
                home.SetActiveMode(false);
                string preset = string.Concat(Enumerable.Repeat(
                    "<TextBlock Text=\"离线新闻条目 · " + new string('测', 100) + "\"/>", 160));
                home.Loader.LoadContent(preset);
                var original = home.Homepage.Children[0];
                Native.Check(home.PreferFadeOnly, "Long homepage still scales its entire tree.");
                var preview = new LauncherMarkupImage { Source = ModBase.PathImage + "Icons/NoIcon.png", Width = 30, Height = 30 };
                home.Homepage.Children.Add(preview);
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                var bitmap = ((Image)preview).Source;
                Native.Check(bitmap != null, "Embedded homepage image did not load.");
                for (int n = 0; n < 3; n++) {
                    home.SetActiveMode(true);
                    stage.Children.Remove(home);
                    VisualAssetChecks.Drain();
                    stage.Children.Add(home);
                    home.SetActiveMode(false);
                    home.Loader.LoadContent(preset);
                    window.UpdateLayout();
                    VisualAssetChecks.Drain();
                    CheckSwitcherCorners();
                    Native.Check(ReferenceEquals(original, home.Homepage.Children[0]) &&
                        ReferenceEquals(bitmap, ((Image)preview).Source), "Returning to Home recreated the layout or decoded an unchanged image.");
                }
                home.SetActiveMode(true);
                int revision = (int)Native.Get(home.Loader, "_refreshRevision")!;
                home.Open();
                Native.Check((int)Native.Get(home.Loader, "_refreshRevision")! == revision, "Hidden preset refreshed behind Living.");
                using var settings = new GlassAgentSettingsPage(() => { }, home.ClearAgentHistoryAsync);
                stage.Children.Remove(home);
                stage.Children.Add(settings);
                Capture("clear-history");
                settings.Open();
                var chooseOfficial = (Button)Native.Get(settings, "_chooseOfficialTile")!;
                var officialExpander = (Expander)Native.Get(settings, "_officialExpander")!;
                var baseUrlBox = (TextBox)Native.Get(settings, "_baseUrlBox")!;
                var modelCombo = (ComboBox)Native.Get(settings, "_modelIdCombo")!;
                var localTile = (Button)Native.Get(settings, "_localTile")!;
                chooseOfficial.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(officialExpander.IsExpanded, "Official services expander did not open.");
                var officialGrid = (UniformGrid)officialExpander.Content;
                var claudeTile = officialGrid.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Claude");
                var deepSeekTile = officialGrid.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "DeepSeek");
                claudeTile.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Native.Check(baseUrlBox.IsReadOnly && modelCombo.Text == "claude-sonnet-4-6", "Claude preset did not lock BaseUrl or set default model.");
                deepSeekTile.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(baseUrlBox.IsReadOnly && modelCombo.Text == "deepseek-chat" &&
                    !(modelCombo.ItemsSource?.Cast<string>().Any(m => m.Contains("claude", StringComparison.OrdinalIgnoreCase)) ?? false),
                    "Switching official providers leaked the previous provider's model ID.");
                Capture("settings-official-expanded");
                localTile.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Native.Check(!baseUrlBox.IsReadOnly && !officialExpander.IsExpanded, "Local preset did not unlock BaseUrl or collapse expander.");
                var secret = (PasswordBox)Native.Get(settings, "_apiKeyBox")!;
                secret.Password = "draft-only";
                Native.Check(LauncherAgentRuntimeHost.Current.BlocksSwitch, "A private editor draft did not block handoff.");
                stage.Children.Remove(settings);
                settings.Dispose();
                Native.Check(!LauncherAgentRuntimeHost.Current.BlocksSwitch && secret.Password.Length == 0,
                    "An abandoned settings page retained its credential draft or blocked future handoffs.");
                return;
            }
            view.CloseHistoryDrawer();
            Native.Check(drawer.Visibility == Visibility.Collapsed && !drawer.IsHitTestVisible, "Hidden drawer blocked interaction.");

            var messages = (StackPanel)Native.Get(view, "_messagesPanel")!;
            messages.Children.Add(new Border { Height = 950 });
            window.UpdateLayout();
            VisualAssetChecks.Pump(() => view.Scroll.ScrollableHeight > 200 &&
                view.Scroll.VerticalOffset >= view.Scroll.ScrollableHeight - 2, "follow latest response");
            view.Scroll.ScrollToVerticalOffset(42);
            VisualAssetChecks.Pump(() => Math.Abs(view.Scroll.VerticalOffset - 42) < 1, "read older messages");
            messages.Children.Add(new Border { Height = 130 });
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(Math.Abs(view.Scroll.VerticalOffset - 42) < 1, "Streaming dragged the user away from older messages.");
            Native.Call(view.GetType(), "FollowLatest", view);
            VisualAssetChecks.Pump(() => view.Scroll.VerticalOffset >= view.Scroll.ScrollableHeight - 2, "resume following");

            MotionPreferences.Suppressed = false;
            var motion = (SpringMotion)Native.Get(view, "_drawerMotion")!;
            var depth = (SpringMotion)Native.Get(home, "_depthTransitionSpring")!;
            view.ToggleHistoryDrawer();
            VisualAssetChecks.Observe(55);
            view.CloseHistoryDrawer();
            view.ToggleHistoryDrawer();
            VisualAssetChecks.Pump(() => !motion.IsRunning && drawer.Opacity == 1, "reverse history animation");
            home.SetActiveMode(false);
            VisualAssetChecks.Observe(55);
            home.SetActiveMode(true);
            VisualAssetChecks.Pump(() => !depth.IsRunning && view.Opacity == 1, "reverse page animation");
            Native.Check(view.IsHitTestVisible && !view.IsHistoryDrawerOpen && drawer.Visibility == Visibility.Collapsed,
                "Switching back left a stale overlay.");
            view.StartNewThread();
            Native.Check(view.Conversation.Runtime is null && view.Conversation.ModelSession is null,
                "A new conversation inherited approvals or chat state.");

            // #113: Crash diagnosis must stage editable preview + destination banner, never auto-send without confirmation,
            // and preserve pre-existing composer draft text and attachments when canceled (both idle and busy).
            var diagBar = (Border)Native.Get(view, "_diagnosticReviewBar")!;
            var diagTitle = (TextBlock)Native.Get(view, "_diagnosticReviewTitle")!;
            var diagInput = (TextBox)Native.Get(view, "_inputBox")!;
            var diagCancel = (Button)Native.Get(view, "_diagnosticCancelBtn")!;
            var diagConfirm = (Button)Native.Get(view, "_diagnosticConfirmBtn")!;
            var diagThread = view.Conversation.ActiveThread!;

            // Pre-existing conversation + draft text + attachment survive opening and canceling crash diagnosis while idle.
            diagThread.Messages.Add(new AgentChatMessageRecord { Role = "user", Text = "之前的聊天内容" });
            diagInput.Text = "正在编辑的草稿";
            attachments.Add(png);
            Native.Call(view.GetType(), "RefreshAttachments", view);
            view.StartCrashDiagnosis("Synthetic crash report with C:\\Users\\Test\\secret-server.local");
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(!view.IsBusy && ReferenceEquals(view.Conversation.ActiveThread, diagThread) &&
                diagThread.Messages.Count == 1 && diagBar.Visibility == Visibility.Visible &&
                diagTitle.Text.Contains("example.invalid", StringComparison.Ordinal) &&
                diagInput.Text.Contains("secret-server.local", StringComparison.Ordinal) &&
                attachments.Count == 1 && ReferenceEquals(attachments[0], png),
                "Crash diagnosis auto-submitted, switched conversations prematurely, dropped pre-existing attachments, or failed to show destination preview banner.");
            diagCancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(!view.IsBusy && ReferenceEquals(view.Conversation.ActiveThread, diagThread) &&
                diagThread.Messages.Count == 1 && diagBar.Visibility == Visibility.Collapsed &&
                diagInput.Text == "正在编辑的草稿" && attachments.Count == 1 && ReferenceEquals(attachments[0], png) &&
                strip.Visibility == Visibility.Visible,
                "Canceling idle crash diagnosis preview lost active conversation, pre-existing composer draft, or attachment.");
            diagThread.Messages.Clear();

            // Pre-existing draft text + attachment also survive opening and canceling crash diagnosis while a reply is in flight.
            Native.Set(view.Conversation, "_isBusy", true);
            try
            {
                diagInput.Text = "回复期间的草稿";
                view.StartCrashDiagnosis("Busy crash report with C:\\Users\\Test\\busy-server.local");
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(diagBar.Visibility == Visibility.Visible &&
                    diagInput.Text.Contains("busy-server.local", StringComparison.Ordinal) &&
                    Equals(diagConfirm.Content, "加入队列") &&
                    attachments.Count == 1 && ReferenceEquals(attachments[0], png),
                    "Busy crash diagnosis preview did not stage queue banner or dropped attachments.");
                diagCancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                window.UpdateLayout();
                VisualAssetChecks.Drain();
                Native.Check(diagBar.Visibility == Visibility.Collapsed &&
                    diagInput.Text == "回复期间的草稿" && attachments.Count == 1 && ReferenceEquals(attachments[0], png) &&
                    strip.Visibility == Visibility.Visible,
                    "Canceling busy crash diagnosis preview lost pre-existing composer draft or attachment.");
            }
            finally
            {
                Native.Set(view.Conversation, "_isBusy", false);
                diagInput.Clear();
                attachments.Clear();
                Native.Call(view.GetType(), "RefreshAttachments", view);
            }

            // Empty composer opening & canceling crash diagnosis returns cleanly to empty composer.
            view.StartCrashDiagnosis("Synthetic crash report with C:\\Users\\Test\\secret-server.local");
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(!view.IsBusy && diagThread.Messages.Count == 0 && diagBar.Visibility == Visibility.Visible &&
                diagTitle.Text.Contains("example.invalid", StringComparison.Ordinal) &&
                diagInput.Text.Contains("secret-server.local", StringComparison.Ordinal),
                "Crash diagnosis auto-submitted or failed to show destination preview banner.");
            diagCancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
            VisualAssetChecks.Drain();
            Native.Check(!view.IsBusy && diagThread.Messages.Count == 0 && diagBar.Visibility == Visibility.Collapsed &&
                diagInput.Text.Length == 0,
                "Canceling crash diagnosis preview did not clear staged report cleanly.");

            var composer = (SpringMotion)Native.Get(view, "_composerStateSpring")!;
            VisualAssetChecks.Pump(() => !composer.IsRunning && suggestions.IsVisible, "return composer to center");
            MotionPreferences.Suppressed = true;
            WithDispatcherContext(() => CheckRepair(view, Capture));
            home.SetActiveMode(false);
            Native.Check(!view.IsVisible && !view.IsHistoryDrawerOpen, "Hidden chat retained its overlay.");
        } finally { window.Content = null; window.Close(); }
    }

    private sealed class RepairFixture : ILauncherRepairSession, IDisposable
    {
        public RepairSnapshot Snapshot { get; private set; } = new("Forge 1.20.1", "缺少前置 Core", RepairStage.Ready, "检查已禁用的模组。");
        public event Action? Changed;
        public int Subscriptions => Changed?.GetInvocationList().Length ?? 0;
        public int Applies, Undos, Starts;
        public int Disposals;
        public void Dispose() => Disposals++;
        public readonly TaskCompletionSource Applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Emit(RepairSnapshot snapshot) { Snapshot = snapshot; Changed?.Invoke(); }
        public Task PreviewAsync(CancellationToken token) => Task.Run(() => Emit(Snapshot with {
            Stage = RepairStage.Preview, Message = "启用已安装的前置，无需重新下载。", PlanId = "P-7", Changes = ["启用 Core-1.20.1.jar"]
        }), token);
        public async Task ApplyAsync(string id, CancellationToken token)
        {
            if (id != "P-8") throw new InvalidOperationException("Mismatched repair ID.");
            Applies++;
            await Applied.Task;
            Emit(Snapshot with { Stage = RepairStage.Verified, Message = "依赖复查已通过，可选择重新启动游戏。", CanUndo = true, CanRetry = true });
        }
        public Task UndoAsync(string id, CancellationToken token) {
            Undos++;
            Emit(Snapshot with { Stage = RepairStage.Undone, CanUndo = false, CanRetry = false });
            return Task.CompletedTask;
        }
        public Task RelaunchAsync(string id, CancellationToken token) {
            Starts++;
            Emit(Snapshot with { Stage = RepairStage.ProcessStarted, Message = "游戏进程已启动。进入游戏后请手动确认。", CanRetry = false });
            return Task.CompletedTask;
        }
        public void ConfirmInGame(string id) => Emit(Snapshot with { Stage = RepairStage.InGame });
    }

    private static void CheckRepair(GlassAgentChatView view, Action<string> capture)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var fixture = new RepairFixture();
        var composer = (TextBox)Native.Get(view, "_inputBox")!;
        var previous = view.Conversation.ActiveThread!;
        var local = (Button)Native.Get(view, "_localRepairBtn")!;
        var host = (Border)Native.Get(view, "_repairHost")!;
        composer.Text = "preserve my draft";
        Native.Set(view.Conversation, "_isBusy", true);
        view.StartCrashDiagnosis("sensitive synthetic report", fixture);
        Native.Check(view.CurrentRepair is null && !local.IsEnabled && !((Button)Native.Get(view, "_diagnosticConfirmBtn")!).IsEnabled,
            "A new incident could be queued in an unrelated, busy conversation.");
        Native.Call(typeof(AgentConversation), "SetBusy", view.Conversation, false);
        capture("repair-review");
        var accidental = (Task)Native.Call(view.GetType(), "SubmitInputAsync", view)!;
        Native.Check(accidental.IsCompletedSuccessfully && !view.IsBusy && view.Conversation.Runtime == null,
            "Ordinary composer submission bypassed the explicit incident review action.");
        Native.Check(local.IsVisible && local.IsEnabled && composer.Text.Contains(fixture.Snapshot.InstanceName),
            "The local entry or incident owner is missing from the review.");
        Click(local);
        var conversation = view.Conversation.ActiveThread!;
        VisualAssetChecks.Pump(() => fixture.Subscriptions == 1, "attach local repair card");
        Native.Check(view.CurrentRepair == fixture && !view.IsBusy && conversation.Messages.Count == 0 && composer.Text.Length == 0 &&
            previous != conversation && view.Conversation.Runtime == null, "Local repair exposed the original report or started a model turn.");
        view.StartNewThread();
        Native.Check(view.CurrentRepair == null && fixture.Subscriptions == 0 && fixture.Disposals == 0, "Switching threads leaked or destroyed a repair.");
        Native.Call(view.GetType(), "SelectThread", view, previous);
        Native.Check(composer.Text == "preserve my draft" && view.CurrentRepair == null, "The previous draft was lost.");
        Native.Call(view.GetType(), "SelectThread", view, conversation);
        VisualAssetChecks.Pump(() => fixture.Subscriptions == 1, "return to repair");
        var resources = (GlassPageResources)Native.Get(view, "_resources")!;
        bool accept = false, replacePlan = false;
        // Exercise the production record with a local approval stub, without opening a real dialog.
        var card = new GlassDependencyRepairCard(fixture, resources, () => view.CurrentRepair == fixture, (_, _, _) => {
            if (replacePlan) fixture.Emit(fixture.Snapshot with { PlanId = "P-8" });
            return accept;
        });
        // Match SyncRepairCard when replacing the just-mounted view in the same dispatcher turn:
        // WPF may coalesce its Loaded/Unloaded events before the renderer presents a frame.
        ((GlassDependencyRepairCard)host.Child).Detach();
        host.Child = card;
        capture("repair-ready");
        Native.Check(fixture.Subscriptions == 1, "The repair preview has more than one active event listener.");
        var details = (StackPanel)Native.Get(card, "_details")!;
        Button? Find(string name) => details.Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<Button>()).SingleOrDefault(b => b.Name == name);
        Click(Find("PreviewRepair")!);
        VisualAssetChecks.Pump(() => Find("ApplyRepair") is { IsEnabled: true }, "background repair preview");
        capture("repair-plan");
        Click(Find("ApplyRepair")!);
        Native.Check(fixture.Applies == 0, "Declined repair executed.");
        replacePlan = accept = true;
        Click(Find("ApplyRepair")!);
        Native.Check(fixture.Applies == 0, "The plan changed during confirmation but still ran.");
        replacePlan = false;
        var apply = Find("ApplyRepair")!;
        Click(apply);
        Click(apply);
        Native.Check(fixture.Applies == 1, "Double-clicked repair ran twice or never started.");
        fixture.Applied.SetResult();
        VisualAssetChecks.Pump(() => Find("RetryGame") is { IsEnabled: true }, "offer optional relaunch");
        int Completed() => details.Children.OfType<WrapPanel>().Single(p => p.Name == "RepairMilestones")
            .Children.OfType<Border>().Count(chip => ((TextBlock)chip.Child).Text.StartsWith('✓'));
        Native.Check(fixture.Starts == 0 && Find("ConfirmInGame") == null && Completed() == 1, "Dependency verification implied a launch.");
        Click(Find("RetryGame")!);
        Native.Check(fixture.Starts == 1 && fixture.Snapshot.Stage == RepairStage.ProcessStarted && Completed() == 2,
            "Relaunch did not stop at process creation.");
        capture("repair-process");
        Click(Find("ConfirmInGame")!);
        Native.Check(fixture.Snapshot.Stage == RepairStage.InGame && Completed() == 3, "Entry confirmation failed.");
        accept = false;
        Click(Find("UndoRepair")!);
        Native.Check(fixture.Undos == 0, "Declined undo executed.");
        accept = true;
        Click(Find("UndoRepair")!);
        Native.Check(fixture.Undos == 1 && Find("UndoRepair") == null, "Undo was repeatable.");
        view.StartNewThread();
        VisualAssetChecks.Pump(() => fixture.Subscriptions == 0 && view.CurrentRepair is null, "detach repair record");
        var canceled = new RepairFixture();
        view.StartCrashDiagnosis("canceled preview", canceled);
        Click((Button)Native.Get(view, "_diagnosticCancelBtn")!);
        Native.Check(canceled.Disposals == 1 && fixture.Disposals == 0, "Canceling a preview released the wrong session.");
        var clear = view.ClearAllHistoryAsync();
        VisualAssetChecks.Pump(() => clear.IsCompleted, "release repair records after clearing history");
        clear.GetAwaiter().GetResult();
        Native.Check(fixture.Disposals == 1 && view.CurrentRepair == null, "History deletion kept a live repair.");
    }
}
