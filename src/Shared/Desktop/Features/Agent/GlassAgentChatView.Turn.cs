// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private PclAgentRuntime? _runtime => Conversation.Runtime;
    private PclAgentSession? _session => Conversation.ModelSession;
    private AgentApprovalRequest? _shownApproval;
    private FrameworkElement? _streamElement;
    private LiveAssistantHandles? _live;
    private DispatcherTimer? _flush;
    private DispatcherTimer? _ticker;

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_imeComposing && e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            _ = SubmitInputAsync();
        }
    }

    private Task OnActionCircleClickedAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (AwaitingRepairThread || _isBusy && _attachments.Count == 0 && string.IsNullOrWhiteSpace(_inputBox.Text))
        {
            Conversation.CancelActiveTurn();
            return Task.CompletedTask;
        }

        return SubmitInputAsync();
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

    private Task SendReviewedInputAsync()
    {
        if (_disposed || ActiveHistoryChanging || !IsHistoryReady || _addingFiles || AwaitingRepairThread || !LauncherAgentConfigStore.Current.Enabled) return Task.CompletedTask;
        string text = _inputBox.Text.Trim();
        if (string.IsNullOrEmpty(text) && _attachments.Count == 0) return Task.CompletedTask;
        var prompt = PromptWithAttachments(text);
        IReadOnlyList<AgentChatAttachmentRecord> attachmentRecords = _attachments.Count > 0
            ? _attachments.Select(a => a.ToRecord()).ToList()
            : Array.Empty<AgentChatAttachmentRecord>();

        if (!CheckSendConfig()) return Task.CompletedTask;
        if (!_isBusy && _startNewThreadForDiagnostic)
        {
            _startNewThreadForDiagnostic = false;
            StartNewThreadCore(clearDraft: false, _diagnosticRepair);
        }
        ClearDraft();
        CloseModelPickerPopup();
        return Conversation.SendAsync(new AgentQueuedInput(text, prompt, attachmentRecords));
    }

    private long _renderedVersion = -1;

    private void OnConversationChanged(AgentConversationChange change)
    {
        if (_disposed) return;
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.InvokeAsync(() => OnConversationChanged(change));
            return;
        }
        if (_renderedVersion >= change.Version) return;
        _renderedVersion = change.Version;
        switch (change.Kind)
        {
            case AgentChange.Snapshot:
            case AgentChange.Selection:
            case AgentChange.Cleared:
                if (change.Kind == AgentChange.Cleared)
                {
                    _historyListPanel.Children.Clear();
                    DismissOverlays();
                }
                RestoreComposer();
                RenderActiveThreadMessages(animateComposerTransition: change.Kind == AgentChange.Selection);
                RenderHistoryList();
                SyncApproval();
                SetBusyUi(_isBusy);
                UpdateUsage();
                break;
            case AgentChange.ReplyStarted:
                if (!_hasConversationMessages) SetConversationStageVisible(true, animate: true);
                // Keep paged rows and their scroll anchor. Only append newly delivered user inputs.
                for (int i = change.FirstMessage; i < _activeThread.Messages.Count - 1; i++)
                    _messagesPanel.Children.Add(BuildMessageBubble(_activeThread.Messages[i]));
                AttachLiveReply(change.Message!);
                FollowLatest();
                break;
            case AgentChange.Output:
                if (!_sleeping && _flush is { IsEnabled: false } flush) flush.Start();
                break;
            case AgentChange.EmptyReplyRemoved:
                if (_streamElement != null) _messagesPanel.Children.Remove(_streamElement);
                DetachLiveReply();
                break;
            case AgentChange.ReplyFinished:
                if (_live != null && change.Message is { } reply) FinishActivity(_live, reply, reply.ElapsedMs ?? 0);
                DetachLiveReply(completed: true);
                QueueFollow();
                break;
            case AgentChange.Approval:
                SyncApproval();
                break;
            case AgentChange.Queue:
            case AgentChange.Queued:
                RenderQueue(scrollToEnd: change.Kind == AgentChange.Queued);
                QueueFollow();
                break;
            case AgentChange.History:
                RenderHistoryList();
                break;
            case AgentChange.Busy:
                SetBusyUi(_isBusy);
                break;
            case AgentChange.Configuration:
                RefreshConfigChrome();
                break;
            case AgentChange.Usage:
                UpdateUsage();
                _onHeaderStateChanged?.Invoke();
                break;
        }
    }

    // The model stream never depends on a timer. Timers batch only the visible updates and
    // are stopped both when the window sleeps and when this view leaves the host session.
    private void AttachLiveReply(AgentChatMessageRecord reply, bool restoring = false)
    {
        DetachLiveReply();
        if (CurrentRepair is not null) SizeRepairCard(((DockPanel)_repairHost.Parent).ActualHeight);
        _streamElement = BuildMessageBubble(reply, out _live, streaming: true);
        _messagesPanel.Children.Add(_streamElement);
        _flush = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(MotionPreferences.Suppressed ? 80 : 33)
        };
        _flush.Tick += FlushOutput;
        _ticker = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _ticker.Tick += RefreshElapsed;
        if (restoring && Conversation.ActiveActions is { } actions)
        {
            // A candidate can be inactive until the handoff is committed. Its initial frame
            // must already contain the delivered prefix, even with animation suspended.
            _live!.Show(actions.PeekVisibleText(), QueueFollow, restoring: true);
            _live.Refresh(actions, Conversation.ElapsedMilliseconds);
            if (!_sleeping) _ticker.Start();
        }
        else ChangeRendering(_sleeping);
    }

    private void DetachLiveReply(bool completed = false)
    {
        if (!completed) _live?.Text?.Dispose();
        if (_ticker is { } ticker) { ticker.Stop(); ticker.Tick -= RefreshElapsed; }
        if (_flush is { } flush) { flush.Stop(); flush.Tick -= FlushOutput; }
        _ticker = _flush = null;
        _streamElement = null;
        _live = null;
    }

    private void ChangeRendering(bool sleeping)
    {
        if (sleeping || _disposed) { _flush?.Stop(); _ticker?.Stop(); return; }
        if (_live is null) return;
        FlushOutput(null, EventArgs.Empty);
        _ticker?.Start();
    }

    private void FlushOutput(object? sender, EventArgs args)
    {
        _flush?.Stop();
        if (_disposed || _sleeping || _live is not { } live || Conversation.ActiveActions is not { } actions) return;
        live.Show(actions.PeekVisibleText(), QueueFollow);
        live.Refresh(actions, Conversation.ElapsedMilliseconds);
        QueueFollow();
    }

    private void RefreshElapsed(object? sender, EventArgs args)
    {
        if (!_disposed && !_sleeping && Conversation.ActiveActions is { } actions)
            _live?.Refresh(actions, Conversation.ElapsedMilliseconds);
    }

    private void ResolvePendingApproval(AgentApprovalOutcome outcome)
    {
        if (!_disposed && _shownApproval is { } request) Conversation.ResolveApproval(request, outcome);
    }

    private void SyncApproval()
    {
        _shownApproval = Conversation.PendingApproval;
        if (_shownApproval is { } request)
        {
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
            QueueFollow();
        }
        else
        {
            _approvalCard.Visibility = Visibility.Collapsed;
            _approvalSummaryText.Text = _approvalDetailBox.Text = string.Empty;
        }
        RefreshElapsed(null, EventArgs.Empty);
        SyncThinkingBuddyState(animate: true);
        SyncDiagnoseBuddyState(animate: true);
    }

    private void SetBusyUi(bool busy)
    {
        _approvalButton.IsEnabled = _effortButton.IsEnabled = !busy;
        _modelSelectorButton.IsEnabled = !busy;
        _modelSelectorButton.Opacity = busy ? .72 : 1;
        _onHeaderStateChanged?.Invoke();
        SyncComposerVisualState();
        SyncThinkingBuddyState(animate: true);
    }
}
