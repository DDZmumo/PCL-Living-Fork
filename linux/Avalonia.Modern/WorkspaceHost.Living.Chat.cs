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
        private readonly List<AgentThread> threads = [];
        private AgentThread current = new();
        private readonly List<AgentAttachment> files = [];
        private CancellationTokenSource? response;
        private Action? flushVisibleResponse;
        private bool confirming, picking;
        internal bool Busy => response != null || confirming || picking;
        internal bool HasActiveHistory => threads.Any(t => !t.Archived && t.HasContent) ||
            !current.Archived && (current.HasContent || HasDraft);
        private bool HasDraft => !string.IsNullOrWhiteSpace(draft.Text) || files.Count > 0;
        private static long Estimate(string? text) => AgentPrompt.Estimate(text);
        private long attachmentTokens;
        private long DraftTokens => Estimate(draft.Text) + attachmentTokens;
        private long WaitingTokens => current.Queue.Sum(q => q.Input.Tokens);
        private long UsedTokens => current.Tokens + (response == null ? 0 : current.Replies[^1].Input.Tokens);
        private long Usage => UsedTokens + DraftTokens + WaitingTokens + Estimate(Settings.AgentInstructions);

        private void RememberDraft()
        {
            if (current.Archived) return;
            current.Draft = HasDraft ? new AgentPrompt(draft.Text ?? "", files) : null;
            if (current.HasContent && !threads.Contains(current)) threads.Add(current);
            if (!current.HasContent) threads.Remove(current);
        }

        private void History()
        {
            RememberDraft();
            var menu = Stack(Option("新建对话", Plus, NewChat), Divider(),
                Pair(MenuLabel("聊天记录"), MenuLabel(threads.Count.ToString())));
            if (threads.Count == 0) menu.Children.Add(MenuLabel("暂无聊天记录"));
            foreach (var thread in threads.OrderByDescending(x => x.Updated))
            {
                var choose = host.Btn(thread.Title, () => { Dismiss(); Select(thread); });
                choose.Classes.Clear(); choose.Classes.Add("row");
                string status = thread.Archived ? "只读 · 旧服务" : thread.Queue.Count > 0 ? $"暂停 {thread.Queue.Count} 条" :
                    thread.Draft != null ? "草稿" : thread == current ? "当前对话" : "";
                choose.Content = Stack(SingleLine(thread.Title, 13, thread == current),
                    Hint((thread.Updated.ToString("MM-dd HH:mm") + "  " + status).TrimEnd()));
                var remove = Circle(Filled(LegacyBaseIcons.IconButtonDelete), "删除对话", () => _ = host.Guard(async () =>
                {
                    Dismiss();
                    if (!await Vm.Confirm("删除对话", "删除这条聊天记录及其中的草稿、附件和排队消息？此操作无法撤销。") || Busy) return;
                    threads.Remove(thread);
                    if (thread == current) Select(new(), remember: false);
                }));
                menu.Children.Add(Pair(choose, remove));
            }
            ShowMenu(history, 292, menu);
        }

        internal void Clear()
        {
            if (Busy) throw new IOException("请先停止当前回复。");
            threads.Clear();
            Select(new(), remember: false);
        }

        internal void ArchiveForProviderChange()
        {
            RememberDraft();
            foreach (var thread in threads) thread.Archive();
            Select(new(), remember: false);
        }

        internal void Stop()
        {
            current.Pause();
            approvalRequest?.TrySetResult(false);
            response?.Cancel();
        }

        internal void RefreshConfig(bool personaChanged)
        {
            current.AllowFiles = false;
            foreach (var thread in threads) thread.AllowFiles = false;
            Sync();
            if (personaChanged && !Busy) RenderMessages();
            Position();
        }

        private void NewChat()
        {
            if (Busy) Vm.Notify("请先停止当前回复或完成附件操作。");
            else Select(new());
        }

        private void Select(AgentThread thread, bool remember = true)
        {
            if (Busy || current == thread) return;
            if (remember) RememberDraft();
            current = thread;
            RestoreDraft(thread.Draft);
            RefreshQueue();
            RenderMessages();
            if (thread.Replies.Count == 0) Present();
            else draft.Focus();
        }

        private void RestoreDraft(AgentPrompt? input)
        {
            // Undo in a different conversation must not recover text from the previous one.
            draft.IsUndoEnabled = false;
            draft.Text = input?.Text ?? "";
            draft.IsUndoEnabled = !current.Archived;
            draft.CaretIndex = draft.Text.Length;
            files.Clear();
            if (input != null) files.AddRange(input.Files);
            RefreshFiles();
        }

        private void EditInput(AgentPrompt input)
        {
            if (current.Archived || confirming || picking) return;
            if (HasDraft) throw new IOException("请先发送或清空当前草稿。");
            RestoreDraft(input);
            draft.Focus();
        }

        private void RenderMessages()
        {
            messages.Children.Clear();
            foreach (var reply in current.Replies)
            {
                var body = AppendTurn(reply.Input);
                RenderReply(reply, body);
            }
            slide.To(current.Replies.Count > 0 ? 1 : 0, !Settings.Motion);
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

        private StackPanel AppendTurn(AgentPrompt input)
        {
            var prompt = Stack();
            if (!string.IsNullOrWhiteSpace(input.Text)) prompt.Children.Add(Paragraph(input.Text.Trim()));
            if (input.Files.Count > 0)
                prompt.Children.Add(AttachmentButton(input.Files));
            messages.Children.Add(new GlassPanel { Child = prompt, Padding = new(14, 9), CornerRadius = new(18, 18, 6, 18),
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new(92, 4, 4, 12) });
            var body = Stack(AssistantHeader());
            body.Spacing = 6;
            messages.Children.Add(new GlassPanel { Child = body, Padding = new(16, 12), CornerRadius = new(18, 18, 18, 6),
                Margin = new(4, 2, 42, 14) });
            return body;
        }

        private Button AttachmentButton(IReadOnlyList<AgentAttachment> attachments)
        {
            string names = string.Join("、", attachments.Select(f => f.Name));
            var open = host.Btn("查看附件", () =>
            {
                var preview = Stack(Pair(Text("附件快照", 15, true), Circle(Cross, "关闭", () => Dismiss())));
                foreach (var file in attachments)
                {
                    preview.Children.Add(Divider());
                    if (file.Text is { } text)
                    {
                        preview.Children.Add(Pair(SingleLine(file.Name, 13, true), host.AsyncBtn("复制", () => host.Copy(text))));
                        preview.Children.Add(Paragraph(text, 12));
                    }
                    else preview.Children.Add(Caption(file.Name, $"{file.MediaType} · {file.Image?.Length / 1024d:N1} KiB"));
                }
                ShowMenu(add, 460, preview, center: true);
            });
            open.Content = SingleLine("附件 · " + names, 12);
            open.MaxWidth = 260;
            ToolTip.SetTip(open, names);
            return open;
        }

        private void RenderReply(AgentReply reply, StackPanel body)
        {
            if (reply.Answer.Length > 0) body.Children.Add(FormattedAnswer(reply.Answer));
            var actions = Row();
            if (reply.State != AgentReplyState.Complete)
            {
                body.Children.Add(Hint(reply.State switch
                {
                    AgentReplyState.Stopped => "回复已停止，本轮未加入后续上下文。",
                    AgentReplyState.Empty => "模型没有返回文字。",
                    _ => "请求未完成，请检查网络、模型与接口设置。"
                }));
                if (!current.Archived)
                {
                    actions.Children.Add(host.AsyncBtn("重试", () => Retry(reply)));
                    actions.Children.Add(host.Btn("重新编辑", () => EditInput(reply.Input)));
                }
            }
            if (reply.Answer.Length > 0)
                actions.Children.Add(host.AsyncBtn("复制回复", () => host.Copy(reply.Answer)));
            if (actions.Children.Count > 0) body.Children.Add(actions);
        }

        private async Task PickAttachments()
        {
            if (current.Archived || picking || confirming) return;
            if (!Settings.AgentFiles) { Vm.Notify("请在 LivingAgent 工具设置中开启文件附件。"); return; }
            if (TopLevel.GetTopLevel(Root) is not { } top) return;
            picking = true;
            SyncSend();
            try { await AddFiles(top, current); }
            finally { picking = false; RefreshFiles(); }
        }

        private async Task AddFiles(TopLevel top, AgentThread owner)
        {
            var selected = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "添加文件等内容", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("日志、配置、文本或图片")
                { Patterns = ["*.txt", "*.log", "*.md", "*.json", "*.toml", "*.properties", "*.cfg", "*.yml", "*.yaml", "*.png", "*.jpg", "*.jpeg", "*.webp"] }]
            });
            foreach (var item in selected)
            {
                if (files.Count >= 4) throw new IOException("每条消息最多添加四个附件。");
                await using var input = await item.OpenReadAsync();
                var file = await AgentAttachment.ReadAsync(item.Name, input, Vm.Lifetime.Token);
                if (current != owner || !Vm.IsHome || !Vm.Living || !Settings.AgentFiles || !Settings.AgentEnabled) return;
                if (file.Image != null && !Settings.AgentImages) throw new IOException("图片附件已关闭。");
                files.Add(file);
            }
            draft.Focus();
        }

        private void RefreshFiles()
        {
            attachmentTokens = new AgentPrompt("", files).Tokens;
            fileStrip.Children.Clear();
            fileStrip.IsVisible = files.Count > 0;
            foreach (var file in files)
            {
                var remove = Circle(Cross, "移除附件", () => { files.Remove(file); RefreshFiles(); });
                remove.IsVisible = !current.Archived;
                var row = Pair(AttachmentButton([file]), remove);
                ToolTip.SetTip(row, file.Text is { } text ? text[..Math.Min(400, text.Length)] : file.MediaType);
                fileStrip.Children.Add(row);
            }
            SyncSend();
        }

        private static ChatMessage Compose(AgentPrompt input)
        {
            var message = new ChatMessage(ChatRole.User, input.PromptText());
            foreach (var file in input.Files)
                if (file.Image != null) message.Contents.Add(new DataContent(file.Image, file.MediaType!));
            return message;
        }

        private void RefreshQueue()
        {
            thinkingMotion.To(response != null && current.Queue.Count == 0 && !confirming ? 1 : 0, !Settings.Motion);
            queueRows.Children.Clear();
            foreach (var pending in current.Queue)
            {
                var input = pending.Input;
                string status = pending.Paused ? "已暂停" : "排队中";
                if (input.Files.Count > 0) status += $" · 附件 {input.Files.Count}";
                var line = SingleLine(input.Caption.ReplaceLineEndings(" "), 13);
                ToolTip.SetTip(line, input.Caption[..Math.Min(400, input.Caption.Length)]);
                var contents = Leading(Hint(status), line, 10);
                var actions = Row();
                actions.Spacing = 0;
                if (!current.Archived)
                {
                    var send = Circle(SendArrow, pending.Paused ? "发送此消息" : "优先发送",
                        () => _ = host.Guard(() => SendPending(pending)));
                    send.IsEnabled = !confirming && (!pending.Paused || response == null);
                    actions.Children.Add(send);
                    actions.Children.Add(Circle("M4 16L16 4L20 8L8 20H4Z", "移回草稿", () =>
                    {
                        if (confirming || picking || !current.Queue.Contains(pending)) return;
                        EditInput(input);
                        current.Take(pending);
                        RefreshQueue();
                    }));
                    actions.Children.Add(Circle(Cross, "移出队列", () =>
                    {
                        if (confirming || !current.Queue.Contains(pending)) return;
                        current.Take(pending);
                        RefreshQueue();
                    }));
                }
                else
                {
                    if (input.Files.Count > 0) actions.Children.Add(AttachmentButton(input.Files));
                    if (!string.IsNullOrWhiteSpace(input.Text))
                        actions.Children.Add(host.AsyncBtn("复制", () => host.Copy(input.Text)));
                }
                var panel = Surface(Pair(contents, actions), "Sheet", 14);
                panel.Padding = new(12, 2, 4, 2);
                queueRows.Children.Add(panel);
            }
            SyncSend();
        }

        private TaskCompletionSource<bool>? approvalRequest;

        private async Task<bool> ApproveFiles(AgentProviderConfig provider, AgentPrompt input)
        {
            if (current.AllowFiles || input.Files.Count == 0 || Approval == 2 ||
                Approval == 1 && input.Files.All(f => f.Image == null)) return true;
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
            content.Children.Add(Hint(string.Join("、", input.Files.Select(f => f.Name))));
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

        private bool CheckInput(AgentPrompt input)
        {
            if (current.Archived || !Settings.AgentEnabled || !Vm.Living || !Vm.IsHome) return false;
            if (!input.Allowed(Settings.AgentFiles, Settings.AgentImages) ||
                current.Context.Any(item => !item.Input.Allowed(Settings.AgentFiles, Settings.AgentImages)))
                throw new IOException("此消息或对话历史中含有已禁用的附件。请重新开启权限，或新建无附件的对话。");
            if (current.Tokens + input.Tokens + Estimate(Settings.AgentInstructions) > Limit)
                throw new IOException("预计超出上下文窗口，消息已保留。请精简内容或新建对话。");
            return true;
        }

        private async Task Submit()
        {
            if (confirming || picking || current.Archived) return;
            if (!HasDraft) { Stop(); return; }
            if (host.model is not { } provider)
            {
                host.Go(Route.Agent);
                Vm.Notify("请先配置模型服务。草稿已保留。");
                return;
            }
            if (response != null && current.Queue.Count >= 3) throw new IOException("请先发送或移除队列中的消息。");
            var request = new AgentPrompt(draft.Text ?? "", files);
            var active = response == null ? null : current.Replies[^1];
            if (!CheckInput(request) || !await ApproveFiles(provider, request) ||
                host.model != provider || !CheckInput(request)) return;
            if ((draft.Text ?? "") != request.Text || !files.SequenceEqual(request.Files))
                throw new IOException("草稿已更改，请确认后重新发送。");
            if (active != null && active.State is not (AgentReplyState.Sending or AgentReplyState.Complete))
                throw new IOException("上一条回复已中断，草稿未发送。");
            if (response != null) current.Enqueue(request);
            current.Draft = null;
            RestoreDraft(null);
            if (response != null) { RefreshQueue(); return; }
            await RunTurns(provider, request);
        }

        private async Task Retry(AgentReply reply)
        {
            if (Busy) { Vm.Notify("请先等待当前操作完成。"); return; }
            if (!current.Replies.Contains(reply) || !CheckInput(reply.Input)) return;
            if (host.model is not { } provider) { host.Go(Route.Agent); return; }
            if (await ApproveFiles(provider, reply.Input) && host.model == provider && CheckInput(reply.Input))
                await RunTurns(provider, reply.Input);
        }

        private async Task SendPending(AgentPending item)
        {
            if (confirming || picking || !current.Queue.Contains(item) || !CheckInput(item.Input)) return;
            if (response != null)
            {
                if (!item.Paused) current.Prioritize(item);
                RefreshQueue();
                return;
            }
            if (host.model is not { } provider) { host.Go(Route.Agent); return; }
            if (!await ApproveFiles(provider, item.Input) || host.model != provider || !CheckInput(item.Input)) return;
            await RunTurns(provider, current.Take(item));
        }

        private async Task RunTurns(AgentProviderConfig provider, AgentPrompt request)
        {
            try
            {
                while (true)
                {
                    await RunTurn(provider, request);
                    if (Vm.Lifetime.IsCancellationRequested || !Settings.AgentEnabled || host.model != provider ||
                        !Vm.IsHome || !Vm.Living)
                    {
                        current.Pause();
                        break;
                    }
                    var next = current.Next(Limit - Estimate(Settings.AgentInstructions), out bool overflow);
                    if (overflow) Vm.Notify("回复已占满上下文，后续消息已暂停。可移回草稿编辑，或调整上下文窗口。");
                    if (next == null) break;
                    request = next;
                }
            }
            finally
            {
                response = null;
                RefreshQueue();
                if (Vm.IsHome && Vm.Living && !overlay.IsVisible) draft.Focus();
            }
        }

        private async Task RunTurn(AgentProviderConfig provider, AgentPrompt request)
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(Vm.Lifetime.Token);
            var reply = current.Begin(request);
            response = source;
            if (!threads.Contains(current)) threads.Add(current);
            var body = AppendTurn(request);
            if (current.Replies.Count == 1) slide.To(1, !Settings.Motion);
            var output = Paragraph("思考中…");
            var live = Pair(output, Circle(Cross, "停止生成", Stop));
            body.Children.Add(live);
            Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
            RefreshQueue();
            var answer = new StringBuilder();
            // Batch visual updates, not provider reads. Only the active response is redrawn.
            var flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Settings.Motion ? 33 : 80) };
            void ShowOutput()
            {
                flush.Stop();
                if (answer.Length == 0 || response != source || !Vm.IsHome || !Vm.Living) return;
                bool follow = NearEnd();
                output.Text = answer.ToString();
                if (follow) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
            }
            flushVisibleResponse = ShowOutput;
            flush.Tick += (_, _) => ShowOutput();
            var state = AgentReplyState.Failed;
            try
            {
                using var client = AgentProviderFactory.CreateChatClient(provider);
                var options = new ChatOptions { Reasoning = ((AgentReasoningEffortLevel)Effort).ToReasoningOptions() };
                var input = new List<ChatMessage>();
                if (!string.IsNullOrWhiteSpace(Settings.AgentInstructions))
                    input.Add(new ChatMessage(ChatRole.System, Settings.AgentInstructions));
                foreach (var turn in current.Context)
                {
                    input.Add(Compose(turn.Input));
                    input.Add(new ChatMessage(ChatRole.Assistant, turn.Answer));
                }
                input.Add(Compose(request));
                await foreach (var part in client.GetStreamingResponseAsync(input, options, source.Token))
                {
                    source.Token.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(part.Text)) continue;
                    answer.Append(part.Text);
                    if (!flush.IsEnabled && Vm.IsHome && Vm.Living) flush.Start();
                }
                source.Token.ThrowIfCancellationRequested();
                state = AgentReplyState.Complete;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { state = AgentReplyState.Stopped; }
            catch (Exception)
            {
                // Provider exceptions can contain request fragments or credentials.
                state = source.IsCancellationRequested ? AgentReplyState.Stopped : AgentReplyState.Failed;
            }
            finally
            {
                flush.Stop();
                flushVisibleResponse = null;
                current.Finish(answer.ToString(), state);
                response = null;
                bool follow = NearEnd();
                body.Children.Remove(live);
                RenderReply(reply, body);
                if (follow) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
            }
        }

        private bool NearEnd() => scroll.Extent.Height - scroll.Viewport.Height - scroll.Offset.Y < 42;
    }
}
