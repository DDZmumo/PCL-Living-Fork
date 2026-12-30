// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;

namespace PCLLF.Agent.Core.Conversation;

/// <summary>A prompt may include attachments. Only its safe caption is used in the transcript.</summary>
public sealed class AgentQueuedInput(string caption, ChatMessage prompt, IReadOnlyList<AgentChatAttachmentRecord>? attachments = null)
{
    public string Caption { get; } = caption;
    internal ChatMessage Prompt { get; } = prompt;
    public IReadOnlyList<AgentChatAttachmentRecord> Attachments { get; } = attachments ?? [];
    public bool Priority { get; internal set; }
    public bool Paused { get; internal set; }
    internal Task? Injection;
}

public sealed partial class AgentConversation
{
    private readonly ConditionalWeakTable<AgentChatThreadRecord, List<AgentQueuedInput>> _threadQueues = new();
    private List<AgentQueuedInput> PendingInputs => _threadQueues.GetOrCreateValue(_activeThread);
    private readonly List<AgentQueuedInput> _injections = new();
    private bool _finishingTurn;
    // A cleared turn still owns the single request slot until its provider returns.
    // Its callbacks cannot touch the replacement conversation or consume a new draft.
    private int? _turnHistoryVersion;
    public bool StoppingClearedTurn => _turnHistoryVersion is int version && version != _historyVersion;
    private bool TurnDiscarded => _disposed || StoppingClearedTurn;

    public IReadOnlyList<AgentQueuedInput> Queue => _activeThread is null ? [] : PendingInputs;

    public Task SendAsync(AgentQueuedInput request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed || ActiveHistoryChanging || _activeThread is null) return Task.CompletedTask;
        var config = _configuration.Current;
        if (!config.Enabled || !config.HasModelCredentials)
            return Task.CompletedTask;
        if (!_isBusy) return RunTurnsAsync(request);
        PendingInputs.Add(request);
        Publish(AgentChange.Queued);
        return Task.CompletedTask;
    }

    public void Remove(AgentQueuedInput item)
    {
        if (_disposed || _activeThread is null || item.Priority || !PendingInputs.Remove(item)) return;
        Publish(AgentChange.Queue);
    }

    private void SetBusy(bool value)
    {
        _isBusy = value;
        Publish(AgentChange.Busy);
    }

    private async Task RunTurnsAsync(AgentQueuedInput current)
    {
        if (_isBusy || _disposed || ActiveHistoryChanging) return;
        _turnHistoryVersion = _historyVersion;
        SetBusy(true);
        try {
            while (!_disposed) {
                _finishingTurn = false;
                bool completed = await RunOneTurnAsync(current);
                if (TurnDiscarded) break;
                if (!completed) {
                    // A stop, error or endpoint change must not silently launch another request.
                    foreach (var waiting in PendingInputs) {
                        waiting.Priority = false;
                        waiting.Paused = true;
                    }
                    break;
                }
                if (_clearingHistory || !_configuration.Current.Enabled) break;
                var next = PendingInputs.FirstOrDefault(item => item.Priority)
                    ?? PendingInputs.FirstOrDefault(item => !item.Paused);
                if (next is null) break;
                PendingInputs.Remove(next);
                Publish(AgentChange.Queue);
                current = next;
            }
        } finally {
            _finishingTurn = false;
            _turnHistoryVersion = null;
            _turnId = null;
            if (!_disposed) {
                SetBusy(false);
                Publish(AgentChange.Queue);
            }
        }
    }

    public async Task SendNowAsync(AgentQueuedInput item)
    {
        if (_disposed || _activeThread is null || ActiveHistoryChanging || item.Priority || !PendingInputs.Contains(item)) return;
        var config = _configuration.Current;
        if (!config.Enabled || !config.HasModelCredentials) return;
        if (!_isBusy) {
            PendingInputs.Remove(item);
            Publish(AgentChange.Queue);
            await RunTurnsAsync(item);
            return;
        }
        item.Priority = true;
        item.Paused = false;
        if (!_finishingTurn && _session is { IsRunning: true } session &&
            _activeTurnCts is { IsCancellationRequested: false }) Inject(item, session);
        // If the session is still connecting, RunOneTurnAsync injects at startup.
        // If the loop is already closing, this item leads the next turn instead.
        Publish(AgentChange.Queue);
    }

    private void Inject(AgentQueuedInput item, PclAgentSession session)
    {
        if (!session.SupportsMidTurnSteering || item.Injection != null) return;
        item.Prompt.MessageId = Guid.NewGuid().ToString("N");
        item.Injection = session.EnqueueSteeringMessageAsync(item.Prompt, _activeTurnCts!.Token);
        _injections.Add(item);
    }

    private async Task<List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)>?> ReconcileInjectionsAsync(bool finishing)
    {
        if (_injections.Count == 0 || _session is not { } session || TurnDiscarded) return null;
        var batch = _injections.ToArray();
        List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)>? delivered = null;
        foreach (var item in batch) {
            try { await item.Injection!; }
            catch (Exception) {
                if (TurnDiscarded) return null;
                // Keep the original bubble available for retry if the SDK rejected it.
                _injections.Remove(item);
                item.Injection = null;
                item.Priority = false;
                item.Paused = true;
                Notify("插话未发送，已保留在队列中。");
            }
        }
        if (TurnDiscarded) return null;
        bool changed = false;
        try {
            var pending = await session.PendingSteeringIdsAsync(reclaim: finishing);
            if (TurnDiscarded) return null;
            foreach (var item in batch) {
                if (item.Injection == null) { changed = true; continue; }
                bool waiting = pending.Contains(item.Prompt.MessageId!);
                if (waiting && !finishing) continue;
                _injections.Remove(item);
                item.Injection = null;
                changed = true;
                if (waiting) continue; // Reclaimed; the ordinary send loop still owns this item.
                PendingInputs.Remove(item);
                (delivered ??= new()).Add((item.Caption, item.Attachments));
            }
        } catch (Exception) {
            if (TurnDiscarded || !finishing) return null;
            // Delivery is uncertain. Do not replay in this or a later model session.
            foreach (var item in _injections) {
                item.Priority = false;
                item.Paused = true;
                item.Injection = null;
            }
            _injections.Clear();
            InvalidateRuntime();
            Notify("无法确认插话是否送达，已暂停重发，请先核对回复。");
            changed = true;
        }
        if (changed) { Publish(AgentChange.Queue); }
        return delivered;
    }

}
