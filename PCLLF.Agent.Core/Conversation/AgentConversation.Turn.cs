// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PCLCS;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Agent.Core.Conversation;

public sealed partial class AgentConversation
{
    private bool _useProviderTitles;
    private PclAgentRuntime? _runtime;
    private PclAgentSession? _session;
    private LauncherAgentConfig? _runtimeConfig;
    private CancellationTokenSource? _activeTurnCts;
    private TaskCompletionSource<AgentApprovalDecision>? _pendingApprovalTcs;
    private AgentActionLog? _activeActions;
    private AgentActionRecord? _approvalStep;
    private Stopwatch? _activityClock;
    private string _interruptedStatus = string.Empty;

    private SessionScopedApprovalGate? _gate;
    private long _contextTokens;
    private bool _receivedUsage;

    public PclAgentRuntime? Runtime => _runtime;
    public PclAgentSession? ModelSession => _session;
    public long ContextTokens => _contextTokens;
    public bool ReceivedUsage => _receivedUsage;
    public AgentActionLog? ActiveActions => _activeActions;
    public AgentChatMessageRecord? CurrentReply { get; private set; }
    public AgentApprovalRequest? PendingApproval { get; private set; }
    public long ElapsedMilliseconds => _activityClock?.ElapsedMilliseconds ?? 0;

    private void FinishReply(AgentChatMessageRecord message, long elapsed, bool remove = false)
    {
        _activeActions?.Finish(elapsed);
        _activeActions = null;
        _activityClock = null;
        CurrentReply = null;
        Publish(remove ? AgentChange.EmptyReplyRemoved : AgentChange.ReplyFinished, message);
    }

    private async Task<bool> RunOneTurnAsync(AgentQueuedInput request)
    {
        _turnId = Guid.NewGuid();
        var approvals = Channel.CreateUnbounded<Approval>(new UnboundedChannelOptions { SingleReader = true });
        Volatile.Write(ref _approvals, approvals.Writer);
        Task decisions = ReadApprovalsAsync(approvals.Reader);
        var cfg = _configuration.Current;
        string text = request.Caption;
        var prompt = request.Prompt;
        bool completed = false;

        AgentChatThreadRecord turnThread = _activeThread;
        _interruptedStatus = LauncherText.Get("（已停止生成）");
        if (turnThread.Messages.Count == 0)
            turnThread.Title = LauncherAgentChatHistoryStore.DeriveTitle(text, request.Attachments);
        _threads.Remove(_activeThread);
        _threads.Insert(0, _activeThread);
        if (_threads.Count > 100) {
            foreach (var expired in _threads.Skip(100)) ReleaseRepair(expired);
            _threads.RemoveRange(100, _threads.Count - 100);
        }

        AgentChatMessageRecord BeginReply(
            IEnumerable<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)> entries)
        {
            ReadingStart = null;
            int first = turnThread.Messages.Count;
            foreach (var (caption, atts) in entries)
                turnThread.Messages.Add(new AgentChatMessageRecord { Role = "user", Text = caption, Attachments = [.. atts] });
            var reply = CurrentReply = new AgentChatMessageRecord { Role = "assistant" };
            turnThread.Messages.Add(reply);
            _activeActions = new AgentActionLog(reply);
            _activityClock = Stopwatch.StartNew();
            // A forced exit can skip Dispose. The recovery marker must never enter model context.
            _ = _history.SaveThreadAsync(turnThread, interruptedStatus: _interruptedStatus);
            Publish(AgentChange.ReplyStarted, reply, first);
            return reply;
        }

        _activeTurnCts = new CancellationTokenSource();
        CancellationToken ct = _activeTurnCts.Token;
        var assistantRecord = BeginReply([(text, request.Attachments)]);
        var sw = _activityClock!;
        var actions = _activeActions!;
        var acc = actions.Answer;

        // Split at SDK delivery, never at the time a user clicks the queue arrow.
        void ContinueBelow(List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)> entries)
        {
            string earlier = actions.TakeVisibleText();
            bool remove = string.IsNullOrWhiteSpace(earlier) && actions.Steps.Count == 0;
            if (remove) turnThread.Messages.Remove(assistantRecord);
            else assistantRecord.Text = earlier;
            FinishReply(assistantRecord, sw.ElapsedMilliseconds, remove);
            assistantRecord = BeginReply(entries);
            actions = _activeActions!;
            acc = actions.Answer;
            sw = _activityClock!;
        }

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
                if (_injections.Count != 0 && await ReconcileInjectionsAsync(finishing: false) is { } delivered && !TurnDiscarded)
                    ContinueBelow(delivered);
                ct.ThrowIfCancellationRequested();
                bool toolChanged = false;
                foreach (AIContent content in update.Contents)
                {
                    if (content is TextContent { Text: { Length: > 0 } chunk })
                    {
                        acc.Append(chunk);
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
                        toolChanged = true;
                    }
                    else if (content is FunctionResultContent result)
                    {
                        actions.End(result.CallId, result.Result, result.Exception is not null, sw.ElapsedMilliseconds);
                        toolChanged = true;
                    }
                    else if (content is UsageContent usage)
                    {
                        RecordUsage(usage.Details);
                    }
                }

                if (toolChanged) StageToolProgress();
                Publish(AgentChange.Output, assistantRecord);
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
            _finishingTurn = true;
            Interlocked.Exchange(ref _approvals, null);
            approvals.Writer.TryComplete();
            await decisions;
            if (await ReconcileInjectionsAsync(finishing: true) is { } delivered && !TurnDiscarded) {
                string status = assistantRecord.Text;
                ContinueBelow(delivered);
                assistantRecord.Text = completed ? LauncherText.Get("（本次插话没有返回新内容）") : status;
            }
            if (!TurnDiscarded) {
                if (_session?.CompactedLastTurn == true) _receivedUsage = false;
                if (!_receivedUsage) EstimateUsage();
                FinishReply(assistantRecord, sw.ElapsedMilliseconds);
                var saved = _history.SaveThreadAsync(turnThread);
                Publish(AgentChange.History);
                ResolvePendingApproval(AgentApprovalOutcome.Denied);
                if (await saved && !TurnDiscarded && completed && !ct.IsCancellationRequested && _useProviderTitles &&
                    !turnThread.TitleAutoNamed && cfg.HasModelCredentials)
                {
                    _ = TryAutoNameThreadAsync(turnThread, text, request.Attachments, assistantRecord.Text, cfg);
                }
            }
            _activeTurnCts?.Dispose();
            _activeTurnCts = null;
            _turnId = null;
            if (!TurnDiscarded && _runtimeConfig is { } active && !active.SameRuntime(_configuration.Current))
                InvalidateRuntime();
        }
        return completed && !ct.IsCancellationRequested && cfg.SameRuntime(_configuration.Current);
    }

    private async Task EnsureSessionAsync(LauncherAgentConfig cfg, CancellationToken ct)
    {
        if (_runtime is null || _runtimeConfig?.SameRuntime(cfg) != true)
        {
            if (_runtime is not null) InvalidateRuntime();
            var gate = new SessionScopedApprovalGate(RequestApprovalAsync) { Mode = cfg.ApprovalMode };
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
                    _configuration.McpConfigFilePath,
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
                    Notify($"外部 MCP 服务器连接失败：{summary}（本次对话仍可继续）");
                }
            }

            try
            {
                ct.ThrowIfCancellationRequested();
                PclAgentOptions options = cfg.ToAgentOptions(_configuration.SkillsDirectory, extraTools, connectedMcpServers, ownedDisposables);
                var provider = cfg.ToProviderConfig();
                var client = _clientFactory?.Invoke(provider) ?? AgentProviderFactory.CreateChatClient(provider);
                _runtime = new PclAgentRuntime(client, _bridges, gate, options);
                _useProviderTitles = _clientFactory is null;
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

    // Tool callbacks may arrive on any SDK worker. Only the conversation consuming the turn
    // mutates the transcript, records approval progress and notifies attached observers.
    private sealed record Approval(AgentApprovalRequest Request, string? CallId, CancellationToken Token,
        TaskCompletionSource<AgentApprovalDecision> Decision);
    private ChannelWriter<Approval>? _approvals;

    private Task<AgentApprovalDecision> RequestApprovalAsync(AgentApprovalRequest request, CancellationToken ct)
    {
        var decision = new TaskCompletionSource<AgentApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new Approval(request, FunctionInvokingChatClient.CurrentContext?.CallContent?.CallId, ct, decision);
        var writer = Volatile.Read(ref _approvals);
        var cancellation = ct.Register(() => {
            if (decision.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Cancelled")))
                writer?.TryWrite(item); // Remove a canceled decision that had already reached a card.
        });
        _ = decision.Task.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (writer is null || !writer.TryWrite(item))
            decision.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "审批已失效。"));
        return decision.Task;
    }

    private async Task ReadApprovalsAsync(ChannelReader<Approval> reader)
    {
        await foreach (var item in reader.ReadAllAsync())
        {
            if (item.Token.IsCancellationRequested || item.Decision.Task.IsCompleted)
            {
                if (ReferenceEquals(item.Decision, _pendingApprovalTcs)) ResolvePendingApproval(AgentApprovalOutcome.Denied);
                else item.Decision.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "Cancelled"));
                continue;
            }
            if (_disposed || !_isBusy || _finishingTurn || ActiveHistoryChanging ||
                !_configuration.Current.Enabled || _pendingApprovalTcs is not null)
            {
                item.Decision.TrySetResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied, "审批已失效或已有待确认操作。"));
                continue;
            }
            PendingApproval = item.Request;
            _pendingApprovalTcs = item.Decision;
            _approvalStep = _activeActions?.AwaitApproval(item.CallId, item.Request.ToolName);
            if (_approvalStep != null) StageToolProgress();
            Publish(AgentChange.Approval);
        }
    }

    public bool ResolveApproval(AgentApprovalRequest request, AgentApprovalOutcome outcome)
    {
        // A click from an obsolete card must never approve a later request, even with identical text.
        if (!ReferenceEquals(PendingApproval, request) || _pendingApprovalTcs is null ||
            (outcome == AgentApprovalOutcome.ApprovedForSession && request.Tier != AgentApprovalTier.L1ScopedWrite))
            return false;
        return ResolvePendingApproval(outcome);
    }

    private bool ResolvePendingApproval(AgentApprovalOutcome outcome)
    {
        if (_pendingApprovalTcs is not { } tcs) return false;
        _pendingApprovalTcs = null;
        PendingApproval = null;
        bool resolved = tcs.TrySetResult(new AgentApprovalDecision(outcome,
            outcome == AgentApprovalOutcome.Denied ? "用户拒绝了该操作。" : null));
        if (_approvalStep is { } step)
        {
            step.State = !resolved || outcome == AgentApprovalOutcome.Denied ? AgentActionState.Denied : AgentActionState.Running;
            _approvalStep = null;
            StageToolProgress();
        }
        Publish(AgentChange.Approval);
        return resolved;
    }

    public void CancelActiveTurn()
    {
        ResolvePendingApproval(AgentApprovalOutcome.Denied);
        _activeTurnCts?.Cancel();
    }

    private void RecordUsage(UsageDetails usage)
    {
        long used = usage.TotalTokenCount ?? ((usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0));
        if (used <= 0) return;
        _receivedUsage = true;
        _contextTokens = used;
        Publish(AgentChange.Usage);
    }

    private void EstimateUsage()
    {
        _contextTokens = _session?.EstimateHistoryTokens() ?? 0;
        Publish(AgentChange.Usage);
    }

    private void InvalidateRuntime()
    {
        _session = null;
        _runtime?.Dispose();
        _runtime = null;
        _useProviderTitles = false;
        _runtimeConfig = null;
        _gate = null;
        _contextTokens = 0;
        _receivedUsage = false;
        Publish(AgentChange.Usage);
    }
}
