// SPDX-License-Identifier: MPL-2.0
using System.Text;
using PCLCS;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Desktop.Backend;

namespace PCLLF.Modern;

public sealed partial class WorkspaceHost
{
    private sealed partial class LivingView
    {
        private sealed class Conversation
        {
            internal readonly List<ChatMessage> Messages = [];
            internal DateTime Updated;
            internal long Tokens;
            internal bool AllowFiles;
            internal string Title => Messages.FirstOrDefault()?.Text.Split('\n')[0] ?? "新对话";
        }

        private sealed record Request(ChatMessage Message, long Tokens);
        private readonly List<Conversation> threads = [];
        private Conversation current = new();
        private readonly List<Request> queued = [];
        private readonly List<AgentAttachment> files = [];
        private CancellationTokenSource? response;
        private bool confirming;
        internal bool Busy => response != null || confirming;
        private bool HasDraft => !string.IsNullOrWhiteSpace(draft.Text) || files.Count > 0;
        private static int Estimate(string? text) => string.IsNullOrEmpty(text) ? 0 : (Encoding.UTF8.GetByteCount(text) + 2) / 3;
        private long DraftTokens => Estimate(draft.Text) + files.Sum(f => f.Image != null ? 1024 : Estimate(f.Text) + 12);
        private long Usage => current.Tokens + DraftTokens + queued.Sum(q => q.Tokens) + Estimate(Settings.AgentInstructions);

        private void History()
        {
            var menu = Stack(Option("新建对话", Plus, NewChat), Divider(),
                Pair(MenuLabel("聊天记录"), MenuLabel(threads.Count.ToString())));
            if (threads.Count == 0) menu.Children.Add(MenuLabel("暂无聊天记录"));
            foreach (var thread in threads.OrderByDescending(x => x.Updated))
            {
                var choose = host.Btn(thread.Title, () => { Dismiss(); Select(thread); });
                choose.Classes.Clear(); choose.Classes.Add("row");
                choose.Content = Stack(SingleLine(thread.Title, 13, thread == current),
                    Hint(thread.Updated.ToString("MM-dd HH:mm")));
                var remove = Circle(Filled(LegacyBaseIcons.IconButtonDelete), "删除对话", () => _ = host.Guard(async () =>
                {
                    Dismiss();
                    if (!await Vm.Confirm("删除对话", "删除这条聊天记录？")) return;
                    threads.Remove(thread);
                    if (thread == current) NewChat();
                }));
                menu.Children.Add(Pair(choose, remove));
            }
            ShowMenu(history, 292, menu);
        }

        internal void Clear()
        {
            if (Busy) throw new IOException("请先停止当前回复。");
            threads.Clear();
            NewChat();
        }

        internal void RefreshConfig()
        {
            if (!Settings.AgentFiles) files.Clear();
            if (!Settings.AgentImages) files.RemoveAll(f => f.Image != null);
            RefreshFiles();
            Sync();
            if (!Busy) RenderMessages();
            Position();
        }

        private void NewChat()
        {
            if (!Busy) Select(new());
        }

        private void Select(Conversation thread)
        {
            if (Busy) return;
            current = thread;
            queued.Clear();
            RefreshQueue();
            draft.Clear();
            files.Clear();
            RefreshFiles();
            RenderMessages();
            if (thread.Messages.Count == 0) Present();
            else draft.Focus();
        }

        private void RenderMessages()
        {
            messages.Children.Clear();
            foreach (var message in current.Messages)
                messages.Children.Add(MessageView(message.Role, message.Text, message.Contents.OfType<DataContent>().Count()));
            slide.To(current.Messages.Count > 0 ? 1 : 0, !Settings.Motion);
            Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
        }

        private Control AssistantHeader()
        {
            if (!Settings.AgentPersona) return Row(AgentIcon(Icon(Route.Agent), 16), Text("LivingAgent", 13, true));
            var avatar = Persona("Avatar", 24);
            avatar.Width = 24;
            avatar.Clip = new EllipseGeometry(new Rect(0, 0, 24, 24));
            return Row(avatar, Text("予生 · LivingAgent", 13, true));
        }

        private Control MessageView(ChatRole role, string text, int images)
        {
            var user = role == ChatRole.User;
            var body = Stack();
            body.Spacing = 6;
            if (!user) body.Children.Add(AssistantHeader());
            body.Children.Add(user ? Paragraph(text) : FormattedAnswer(text));
            if (images > 0) body.Children.Add(Hint($"附加图片 × {images}"));
            return new GlassPanel { Child = body, Padding = user ? new(14, 9) : new(16, 12),
                CornerRadius = user ? new(18, 18, 6, 18) : new(18, 18, 18, 6),
                HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                Margin = user ? new(92, 4, 4, 12) : new(4, 2, 42, 14) };
        }

        private async Task PickAttachments()
        {
            if (!Settings.AgentFiles) { Vm.Notify("请在 LivingAgent 工具设置中开启文件附件。"); return; }
            if (TopLevel.GetTopLevel(Root) is not { } top) return;
            var selected = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "添加文件等内容", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("日志、配置、文本或图片")
                { Patterns = ["*.txt", "*.log", "*.md", "*.json", "*.toml", "*.properties", "*.cfg", "*.yml", "*.yaml", "*.png", "*.jpg", "*.jpeg", "*.webp"] }]
            });
            var owner = current;
            foreach (var item in selected)
            {
                if (files.Count >= 4) throw new IOException("每条消息最多添加四个附件。");
                await using var input = await item.OpenReadAsync();
                var file = await AgentAttachment.ReadAsync(item.Name, input, Vm.Lifetime.Token);
                if (current != owner || !Vm.IsHome || !Vm.Living) return;
                if (file.Image != null && !Settings.AgentImages) throw new IOException("图片附件已关闭。");
                files.Add(file);
                RefreshFiles();
            }
            draft.Focus();
        }

        private void RefreshFiles()
        {
            fileStrip.Children.Clear();
            fileStrip.IsVisible = files.Count > 0;
            foreach (var file in files)
            {
                var row = Pair(SingleLine(file.Name, 12), Circle(Cross, "移除附件", () => { files.Remove(file); RefreshFiles(); }));
                ToolTip.SetTip(row, file.Text is { } text ? text[..Math.Min(400, text.Length)] : file.MediaType);
                fileStrip.Children.Add(row);
            }
            SyncSend();
        }

        private Request Compose()
        {
            var text = new StringBuilder(draft.Text?.Trim());
            if (text.Length == 0 && files.Count > 0) text.Append("请查看附件。");
            foreach (var file in files)
            {
                text.Append("\n\n附件 ").AppendLine(file.Name);
                if (file.Text != null) text.Append(file.Text);
            }
            var message = new ChatMessage(ChatRole.User, text.ToString());
            foreach (var file in files)
                if (file.Image != null) message.Contents.Add(new DataContent(file.Image, file.MediaType!));
            return new(message, DraftTokens);
        }

        private void RefreshQueue()
        {
            thinkingMotion.To(response != null && queued.Count == 0 && !confirming ? 1 : 0, !Settings.Motion);
            queueRows.Children.Clear();
            foreach (var request in queued)
            {
                var first = Circle(SendArrow, "优先发送", () =>
                {
                    queued.Remove(request);
                    queued.Insert(0, request);
                    RefreshQueue();
                    response?.Cancel();
                });
                var remove = Circle(Cross, "从队列移除", () => { queued.Remove(request); RefreshQueue(); });
                var line = SingleLine(request.Message.Text, 12);
                var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 6 };
                Grid.SetColumn(line, 1); Grid.SetColumn(remove, 2);
                grid.Children.Add(first); grid.Children.Add(line); grid.Children.Add(remove);
                queueRows.Children.Add(Surface(grid, "Sheet", 9));
            }
            SyncSend();
        }

        private TaskCompletionSource<bool>? approvalRequest;

        private async Task<bool> ApproveFiles(AgentProviderConfig provider)
        {
            if (current.AllowFiles || files.Count == 0 || Approval == 2 ||
                Approval == 1 && files.All(f => f.Image == null)) return true;
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var target = Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var uri) ? uri.Authority : provider.Kind.ToString();
            var actions = new WrapPanel();
            void ActionButton(string label, bool allow, bool session = false)
            {
                var b = host.Btn(label, () =>
                {
                    current.AllowFiles = session;
                    result.TrySetResult(allow);
                    Dismiss();
                }, allow && !session);
                b.Margin = new(3);
                actions.Children.Add(b);
            }
            ActionButton("允许一次", true); ActionButton("本会话允许", true, true); ActionButton("拒绝", false);
            var content = Stack();
            if (Settings.AgentPersona) content.Children.Add(Persona("Diagnose", 74));
            content.Children.Add(Text($"允许将以下附件发送至 {target}？", 14, true));
            content.Children.Add(Hint(string.Join("、", files.Select(f => f.Name))));
            content.Children.Add(Hint("本次对话的后续请求也会包含这些内容。请检查附件中是否有敏感信息。"));
            content.Children.Add(actions);
            ShowMenu(submit, 388, content);
            confirming = true;
            thinkingMotion.To(0, !Settings.Motion);
            approvalRequest = result;
            SyncSend();
            try { return await result.Task.WaitAsync(Vm.Lifetime.Token); }
            finally { confirming = false; approvalRequest = null; RefreshQueue(); }
        }

        private async Task Submit()
        {
            if (confirming) return;
            if (!HasDraft)
            {
                queued.Clear(); RefreshQueue();
                response?.Cancel();
                return;
            }
            if (host.model is not { } provider)
            {
                host.Go(Route.Agent);
                Vm.Notify("请先配置模型服务。草稿已保留。");
                return;
            }
            if (queued.Count >= 3) throw new IOException("请先等待队列中的消息发出。");
            if (Usage > Limit) throw new IOException("预计超出上下文窗口。请精简草稿、移除附件或新建对话。");
            var request = Compose();
            if (!await ApproveFiles(provider) || host.model != provider || !Vm.IsHome || !Vm.Living) return;
            files.Clear(); draft.Clear(); RefreshFiles();
            if (response != null)
            {
                queued.Add(request); RefreshQueue();
                return;
            }
            try
            {
                while (true)
                {
                    await RunTurn(provider, request);
                    if (queued.Count == 0 || Vm.Lifetime.IsCancellationRequested || !Settings.AgentEnabled) break;
                    if (current.Tokens + queued[0].Tokens + Estimate(Settings.AgentInstructions) > Limit)
                        throw new IOException("队列中的消息已超过上下文限制，未发送。");
                    request = queued[0];
                    queued.RemoveAt(0);
                    RefreshQueue();
                }
            }
            finally
            {
                response = null;
                queued.Clear(); RefreshQueue();
                thinkingMotion.To(0, !Settings.Motion);
                if (Vm.IsHome && Vm.Living && !overlay.IsVisible) draft.Focus();
            }
        }

        private async Task RunTurn(AgentProviderConfig provider, Request request)
        {
            using var client = AgentProviderFactory.CreateChatClient(provider);
            using var source = CancellationTokenSource.CreateLinkedTokenSource(Vm.Lifetime.Token);
            response = source;
            current.Updated = DateTime.Now;
            if (!threads.Contains(current)) threads.Add(current);
            current.Messages.Add(request.Message);
            current.Tokens += request.Tokens;
            RenderMessages();
            SyncSend();
            thinkingMotion.To(queued.Count == 0 && !confirming ? 1 : 0, !Settings.Motion);
            var output = new SelectableTextBlock { Text = "思考中…", TextWrapping = TextWrapping.Wrap, FontSize = 14 };
            var body = Stack(AssistantHeader(), output);
            body.Spacing = 6;
            messages.Children.Add(new GlassPanel { Child = body, CornerRadius = new(18, 18, 18, 6), Padding = new(16, 12),
                Margin = new(4, 2, 42, 14) });
            var answer = new StringBuilder();
            try
            {
                var options = new ChatOptions { Reasoning = ((AgentReasoningEffortLevel)Effort).ToReasoningOptions() };
                IEnumerable<ChatMessage> input = current.Messages;
                if (!string.IsNullOrWhiteSpace(Settings.AgentInstructions))
                    input = input.Prepend(new ChatMessage(ChatRole.System, Settings.AgentInstructions));
                await foreach (var part in client.GetStreamingResponseAsync(input, options, source.Token))
                {
                    if (string.IsNullOrEmpty(part.Text)) continue;
                    bool follow = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y < 42;
                    output.Text = answer.Append(part.Text).ToString();
                    if (follow) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
                }
                if (answer.Length == 0) output.Text = "模型没有返回文字。";
            }
            catch (OperationCanceledException) { if (answer.Length == 0) output.Text = "回复已停止。"; }
            catch (Exception)
            {
                output.Text = "请求失败，请检查模型、接口地址和密钥。";
                queued.Clear();
            }
            finally
            {
                if (answer.Length > 0)
                {
                    var text = answer.ToString();
                    current.Messages.Add(new ChatMessage(ChatRole.Assistant, text));
                    current.Tokens += Estimate(text);
                    bool follow = scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y < 42;
                    body.Children.Remove(output);
                    body.Children.Add(FormattedAnswer(text));
                    if (follow) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
                }
                response = null;
            }
        }
    }
}
