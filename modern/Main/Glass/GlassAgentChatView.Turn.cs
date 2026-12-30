// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private bool _runtimeOwnedByHost;
    private PclAgentRuntime? _runtime;
    private PclAgentSession? _session;
    private LauncherAgentConfig? _runtimeConfig;
    private CancellationTokenSource? _activeTurnCts;
    private TaskCompletionSource<AgentApprovalDecision>? _pendingApprovalTcs;
    private AgentActionLog? _activeActions;
    private AgentActionRecord? _approvalStep;
    private GlassAgentActivity? _liveActivity;
    private Stopwatch? _activityClock;
    private string _interruptedStatus = string.Empty;

    // -------- Turn Execution & Streaming --------

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_imeComposing && e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SubmitInputAsync();
        }
    }

    private async Task OnActionCircleClickedAsync()
    {
        if (AwaitingRepairThread || _isBusy && _attachments.Count == 0 && string.IsNullOrWhiteSpace(_inputBox.Text))
        {
            CancelActiveTurn();
            return;
        }

        await SubmitInputAsync();
    }

    private Task SubmitInputAsync()
    {
        // An incident can arrive while the user is typing. Enter or the normal composer action
        // cannot send a bound report before the user has chosen the explicit review action.
        if (_diagnosticReviewPending && _diagnosticRepair is not null) {
            if (_diagnosticConfirmBtn.IsEnabled) _diagnosticConfirmBtn.Focus();
            return Task.CompletedTask;
        }
        return SendReviewedInputAsync();
    }

    private async Task SendReviewedInputAsync()
    {
        if (_disposed || ActiveHistoryChanging || !IsHistoryReady || _addingFiles || AwaitingRepairThread || !LauncherAgentConfigStore.Current.Enabled) return;
        string text = _inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text) && _attachments.Count == 0) return;
        var prompt = PromptWithAttachments(text);
        IReadOnlyList<AgentChatAttachmentRecord> attachmentRecords = _attachments.Count > 0
            ? _attachments.Select(a => a.ToRecord()).ToList()
            : Array.Empty<AgentChatAttachmentRecord>();

        var request = new QueuedInput(text, prompt, attachmentRecords);
        if (_isBusy) {
            PendingInputs.Add(request);
            ClearDraft();
            CloseModelPickerPopup();
            RenderQueue(scrollToEnd: true);
            return;
        }
        if (!CheckSendConfig()) return;
        if (_startNewThreadForDiagnostic)
        {
            _startNewThreadForDiagnostic = false;
            StartNewThreadCore(clearDraft: false, _diagnosticRepair);
        }
        ClearDraft();
        CloseModelPickerPopup();
        await RunTurnsAsync(request);
    }

    private async Task<bool> RunOneTurnAsync(QueuedInput request)
    {
        var cfg = LauncherAgentConfigStore.Current;
        string text = request.Caption;
        var prompt = request.Prompt;
        bool completed = false;

        AgentChatThreadRecord turnThread = _activeThread;
        _interruptedStatus = LauncherText.Get("（已停止生成）");
        if (turnThread.Messages.Count == 0)
            turnThread.Title = LauncherAgentChatHistoryStore.DeriveTitle(text, request.Attachments);
        if (!_hasConversationMessages) SetConversationStageVisible(true, animate: true);
        _threads.Remove(_activeThread);
        _threads.Insert(0, _activeThread);
        if (_threads.Count > 100) {
            foreach (var expired in _threads.Skip(100)) ReleaseRepair(expired);
            _threads.RemoveRange(100, _threads.Count - 100);
        }

        (AgentChatMessageRecord, FrameworkElement, LiveAssistantHandles) BeginReply(
            IEnumerable<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)> entries)
        {
            foreach (var (caption, atts) in entries) {
                var sent = new AgentChatMessageRecord
                {
                    Role = "user",
                    Text = caption,
                    Attachments = atts.Count > 0 ? atts.ToList() : new()
                };
                _activeThread.Messages.Add(sent);
                _messagesPanel.Children.Add(BuildMessageBubble(sent));
            }
            var record = new AgentChatMessageRecord { Role = "assistant" };
            _activeThread.Messages.Add(record);
            if (CurrentRepair is not null) SizeRepairCard(((DockPanel)_repairHost.Parent).ActualHeight);
            var bubble = BuildMessageBubble(record, out var handles, true);
            _messagesPanel.Children.Add(bubble);
            FollowLatest();
            // A force exit may skip Dispose. The interrupted status belongs only to
            // the recovery snapshot, never to the live bubble or the model context.
            _ = _history.SaveThreadAsync(turnThread, interruptedStatus: _interruptedStatus);
            return (record, bubble, handles!);
        }
        var (assistantRecord, assistantEl, live) = BeginReply([(text, request.Attachments)]);
        _activeTurnCts = new CancellationTokenSource();
        CancellationToken ct = _activeTurnCts.Token;
        var sw = Stopwatch.StartNew();
        var actions = _activeActions = new AgentActionLog(assistantRecord);
        var acc = actions.Answer;
        _liveActivity = live!.Activity;
        _activityClock = sw;
        bool metaDirty = false, textDirty = false;
        void UpdateLiveMeta() => live.Refresh(actions, sw.ElapsedMilliseconds);

        // Split at the SDK's delivery boundary, before appending the new model response.
        // The previous stream can keep producing text after the arrow is clicked.
        void ContinueBelow(List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)> entries)
        {
            string earlier = actions.TakeVisibleText();
            if (string.IsNullOrWhiteSpace(earlier) && actions.Steps.Count == 0) {
                _activeThread.Messages.Remove(assistantRecord);
                _messagesPanel.Children.Remove(assistantEl);
            } else {
                assistantRecord.Text = earlier;
                FinishActivity(live, assistantRecord, sw.ElapsedMilliseconds);
            }
            (assistantRecord, assistantEl, live) = BeginReply(entries);
            actions = _activeActions = new AgentActionLog(assistantRecord);
            acc = actions.Answer;
            _liveActivity = live.Activity;
            sw.Restart();
            _activityClock = sw;
            metaDirty = textDirty = false;
        }

        // Batch stream updates per frame: the visible answer goes to the live text, which types it out and renders
        // its Markdown as it arrives; activity changes refresh the timeline.
        var flush = new DispatcherTimer(DispatcherPriority.Background) {
            Interval = TimeSpan.FromMilliseconds(MotionPreferences.Suppressed ? 80 : 33)
        };
        void FlushOutput()
        {
            flush.Stop();
            if (TurnViewDetached || live is null) return;
            if (textDirty)
            {
                textDirty = false;
                live.Show(actions.PeekVisibleText(), QueueFollow);
                live.Sync(actions);
            }
            if (metaDirty) { UpdateLiveMeta(); metaDirty = false; }
            QueueFollow();
        }
        flush.Tick += (_, _) => FlushOutput();
        var tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tickTimer.Tick += (_, _) => UpdateLiveMeta();
        // Preserve streamed content and tool requests. Only the visual flush sleeps.
        void ChangeRendering(bool sleeping) {
            if (sleeping || TurnViewDetached) { flush.Stop(); tickTimer.Stop(); return; }
            if (textDirty || metaDirty) flush.Start();
            tickTimer.Start();
        }
        _activityChanged += ChangeRendering;
        ChangeRendering(_sleeping);

        try
        {
            await EnsureSessionAsync(cfg, ct);
            ct.ThrowIfCancellationRequested();
            foreach (var queued in PendingInputs.Where(item => item.Priority).ToArray())
                Inject(queued, _session!);

            _receivedUsage = false;
            await foreach (AgentResponseUpdate update in _session!.RunStreamingAsync(prompt, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (_injections.Count != 0 && await ReconcileInjectionsAsync(finishing: false) is { } delivered && !TurnViewDetached)
                    ContinueBelow(delivered);
                ct.ThrowIfCancellationRequested();
                bool toolChanged = false;
                foreach (AIContent content in update.Contents)
                {
                    if (content is TextContent { Text: { Length: > 0 } chunk })
                    {
                        if (acc.Length == 0) metaDirty = true;
                        acc.Append(chunk);
                        textDirty = true;
                    }
                    else if (content is FunctionCallContent call && !string.IsNullOrWhiteSpace(call.Name))
                    {
                        object? target = null;
                        if (call.Arguments is { } args)
                        {
                            string key = call.Name switch
                            {
                                "web_fetch" => "url",
                                "fs_glob" => "directory",
                                "load_skill" => "skill_name",
                                _ => "path"
                            };
                            if (!args.TryGetValue(key, out target) && call.Name == "load_skill")
                                args.TryGetValue("name", out target);
                        }
                        // The text so far becomes this step's commentary in the timeline; the live text starts over.
                        actions.Begin(call.CallId, call.Name, target, sw.ElapsedMilliseconds);
                        toolChanged = metaDirty = textDirty = true;
                    }
                    else if (content is FunctionResultContent result)
                    {
                        actions.End(result.CallId, result.Result, result.Exception is not null, sw.ElapsedMilliseconds);
                        toolChanged = metaDirty = true;
                    }
                    else if (content is UsageContent usage)
                    {
                        RecordUsage(usage.Details);
                    }
                }

                if (toolChanged) StageToolProgress();
                if (!_sleeping && (metaDirty || textDirty) && !flush.IsEnabled) flush.Start();
            }

            string answer = actions.TakeVisibleText();
            assistantRecord.Text = !string.IsNullOrWhiteSpace(answer) ? answer :
                actions.Steps.Count > 0 ? LauncherText.Get("模型未返回总结，可展开操作记录查看执行结果。") : LauncherText.Get("（已完成，无文本输出）");
            completed = true;
        }
        catch (OperationCanceledException)
        {
            assistantRecord.Text = LauncherText.Get("（已停止生成）");
        }
        catch (Exception ex)
        {
            // Only record method names. Provider exceptions may contain the request body or credentials.
            var cause = ex.GetBaseException();
            var frames = new StackTrace(cause, false).GetFrames().Take(10).Select(frame => {
                var method = frame.GetMethod();
                return $"{method?.DeclaringType?.FullName}.{method?.Name}";
            });
            MeloongCore.Logger.Warn($"AI 请求中断（{cause.GetType().Name}，工具调用 {assistantRecord.Actions.Count} 次） " +
                string.Join(" ← ", frames));
            var error = cause is NullReferenceException && assistantRecord.Actions.Count > 0
                ? LauncherText.Get("工具调用后请求中断。可以发送「继续」重试，涉及文件或设置的操作请先核对结果。")
                : LauncherText.Format("请求失败：{0}", new PCLCS.LogExportBackend.LineSanitizer().Clean(ex.Message));
            assistantRecord.Text = error;
        }
        finally
        {
            _activityChanged -= ChangeRendering;
            flush.Stop();
            tickTimer.Stop();
            _finishingTurn = true;
            if (await ReconcileInjectionsAsync(finishing: true) is { } delivered && !TurnViewDetached) {
                string status = assistantRecord.Text;
                ContinueBelow(delivered);
                assistantRecord.Text = completed ? LauncherText.Get("（本次插话没有返回新内容）") : status;
            }
            if (!TurnViewDetached) {
                if (_session?.CompactedLastTurn == true) _receivedUsage = false;
                if (!_receivedUsage) EstimateUsage();
                FinishActivity(live, assistantRecord, sw.ElapsedMilliseconds);
                var saved = _history.SaveThreadAsync(turnThread);
                RenderHistoryList();
                HideApprovalCard();
                QueueFollow();
                if (await saved && !TurnViewDetached && completed && !ct.IsCancellationRequested && _runtimeOwnedByHost &&
                    !turnThread.TitleAutoNamed && cfg.HasModelCredentials)
                {
                    _ = TryAutoNameThreadAsync(turnThread, text, request.Attachments, assistantRecord.Text, cfg);
                }
            }
            _activeTurnCts?.Dispose();
            _activeTurnCts = null;
            if (!TurnViewDetached && _runtimeConfig is { } active && !active.SameRuntime(LauncherAgentConfigStore.Current))
                InvalidateRuntime();
        }
        return completed && !ct.IsCancellationRequested && cfg.SameRuntime(LauncherAgentConfigStore.Current);
    }

    private async Task EnsureSessionAsync(LauncherAgentConfig cfg, CancellationToken ct)
    {
        if (_runtime is null || _runtimeConfig?.SameRuntime(cfg) != true)
        {
            if (_runtime is not null) InvalidateRuntime();
            var gate = new SessionScopedApprovalGate(RequestApprovalOnUiAsync) { Mode = _approvalMode };
            AgentMcpSession? mcpSession = null;
            var repair = CurrentRepair;
            IReadOnlyList<AITool>? extraTools = repair is null ? null :
                [new PCLLF.Agent.Core.Tools.LauncherRepairTools(() => ReferenceEquals(repair, CurrentRepair) ? repair : null).CreateTool()];
            IReadOnlyList<string>? connectedMcpServers = null;
            IReadOnlyList<IDisposable>? ownedDisposables = null;

            // The incident can only be inspected via its launcher-issued, read-only handle.
            // Do not start external MCP processes or expose their tools in a repair thread.
            if (repair is null && cfg.EnableMcpServers)
            {
                mcpSession = await AgentMcpManager.ConnectEnabledServersAsync(
                    LauncherAgentConfigStore.McpConfigFilePath,
                    gate,
                    ct);

                extraTools = mcpSession.Tools;
                connectedMcpServers = mcpSession.Statuses
                    .Where(s => s.Connected)
                    .Select(s => s.Name)
                    .ToList();
                ownedDisposables = [mcpSession];

                var failedMcp = mcpSession.Statuses.Where(s => s.Enabled && !s.Connected).ToList();
                if (failedMcp.Count > 0)
                {
                    string summary = string.Join("、", failedMcp.Select(s => s.Name));
                    MeloongCore.Logger.Warn($"LivingAgent MCP 部分服务器连接失败：{summary}");
                    AgentUi.Hint($"外部 MCP 服务器连接失败：{summary}（本次对话仍可继续）", ModMain.HintType.Blue);
                }
            }

            try
            {
                ct.ThrowIfCancellationRequested();
                PclAgentOptions options = cfg.ToAgentOptions(extraTools, connectedMcpServers, ownedDisposables);
                _runtime = LauncherAgentRuntimeHost.CreateRuntime(cfg.ToProviderConfig(), gate, options);
                _runtimeOwnedByHost = true;
                _gate = gate;
                _runtimeConfig = cfg;
                _session = null;
            }
            catch
            {
                mcpSession?.Dispose();
                throw;
            }
        }

        if (_session is null)
        {
            var session = await _runtime.CreateSessionAsync(ct);
            ct.ThrowIfCancellationRequested();
            _session = session;
        }
    }

    private Task<AgentApprovalDecision> RequestApprovalOnUiAsync(AgentApprovalRequest request, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<AgentApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = FunctionInvokingChatClient.CurrentContext?.CallContent?.CallId;
        ct.Register(() => tcs.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Cancelled")));

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || ActiveHistoryChanging || ct.IsCancellationRequested ||
                !LauncherAgentConfigStore.Current.Enabled || _pendingApprovalTcs is not null)
            {
                tcs.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "审批已失效或已有待确认操作。"));
                return;
            }
            _pendingApprovalTcs = tcs;
            _approvalStep = _activeActions?.AwaitApproval(id, request.ToolName);
            if (_approvalStep != null) StageToolProgress();
            _liveActivity?.Refresh(true, _activityClock?.ElapsedMilliseconds ?? 0);
            string tierTag = request.Tier switch {
                AgentApprovalTier.L2HighRisk => "高风险操作 · 需要确认",
                AgentApprovalTier.Network => "联网请求 · 需要确认",
                _ => "即将修改 · 需要确认"
            };
            _approvalSummaryText.Text = LauncherText.Get(tierTag) + "\n" + request.Summary;
            _approvalDetailBox.Text = string.IsNullOrWhiteSpace(request.Detail) ? request.ToolName : request.Detail;
            _approvalDetailBox.Visibility = string.IsNullOrWhiteSpace(_approvalDetailBox.Text) ? Visibility.Collapsed : Visibility.Visible;
            _approveSessionBtn.Visibility = request.Tier == AgentApprovalTier.L1ScopedWrite ? Visibility.Visible : Visibility.Collapsed;
            _approvalCard.Visibility = Visibility.Visible;
            SyncThinkingBuddyState(animate: true);
            SyncDiagnoseBuddyState(animate: true);
            QueueFollow();
        }));

        return tcs.Task;
    }

    private void ResolvePendingApproval(AgentApprovalOutcome outcome)
    {
        TaskCompletionSource<AgentApprovalDecision>? tcs = _pendingApprovalTcs;
        if (_approvalStep is { } step)
        {
            step.State = outcome == AgentApprovalOutcome.Denied ? AgentActionState.Denied : AgentActionState.Running;
            StageToolProgress();
            _liveActivity?.Refresh(true, _activityClock?.ElapsedMilliseconds ?? 0);
        }
        HideApprovalCard();
        tcs?.TrySetResult(new AgentApprovalDecision(
            outcome,
            outcome == AgentApprovalOutcome.Denied ? "用户拒绝了该操作。" : null));
    }

    private void HideApprovalCard()
    {
        _pendingApprovalTcs = null;
        _approvalStep = null;
        _approvalCard.Visibility = Visibility.Collapsed;
        SyncThinkingBuddyState(animate: true);
        SyncDiagnoseBuddyState(animate: true);
    }



    private void CancelActiveTurn()
    {
        ResolvePendingApproval(AgentApprovalOutcome.Denied);
        _activeTurnCts?.Cancel();
    }

    private void SetBusyUi(bool busy)
    {
        _isBusy = busy;
        _approvalButton.IsEnabled = _effortButton.IsEnabled = !busy;
        _modelSelectorButton.IsEnabled = !busy;
        _modelSelectorButton.Opacity = busy ? .72 : 1;
        _onHeaderStateChanged?.Invoke();
        SyncComposerVisualState();
        SyncThinkingBuddyState(animate: true);
    }

    private void InvalidateRuntime()
    {
        _session = null;
        _runtime?.Dispose();
        _runtime = null;
        _runtimeOwnedByHost = false;
        _runtimeConfig = null;
        _gate = null;
        _approvalMode = LauncherAgentConfigStore.Current.ApprovalMode;
        _contextTokens = 0;
        _receivedUsage = false;
        ApplyApprovalMode();
        UpdateUsage();
        _onHeaderStateChanged?.Invoke();
    }
}
