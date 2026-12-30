// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private readonly LauncherAgentChatHistoryStore _history;
    private bool _clearingHistory;
    private Task? _clearOperation;
    private AgentChatThreadRecord? _deletingThread;
    private bool ActiveHistoryChanging => _clearingHistory || StoppingClearedTurn ||
        (_deletingThread is not null && ReferenceEquals(_deletingThread, _activeThread));
    private int _historyVersion;
    private CancellationTokenSource? _titleCts;
    private readonly HashSet<string> _autoNamingThreads = new(StringComparer.OrdinalIgnoreCase);
    private List<AgentChatThreadRecord> _threads = new();
    private AgentChatThreadRecord _activeThread = null!;

    private void ApplyDrawer(double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        _drawerScale.ScaleX = _drawerScale.ScaleY = MotionTokens.RevealScale + t * (1 - MotionTokens.RevealScale);
        _drawerShift.Y = -MotionTokens.PopoverTravel * (1 - t);
        _drawerOverlay.Opacity = t;
        if (t == 0 && !_historyDrawerOpen) _drawerOverlay.Visibility = Visibility.Collapsed;
    }

    internal void ToggleHistoryDrawer()
    {
        if (!IsHistoryReady || _disposed || _clearingHistory) return;
        CloseModelPickerPopup();
        if (_historyDrawerOpen) { CloseHistoryDrawer(); return; }
        _focusTicket++;
        _historyDrawerOpen = true;
        RenderHistoryList();
        _drawerOverlay.Visibility = Visibility.Visible;
        _drawerOverlay.IsHitTestVisible = true;
        _drawerMotion.Retarget(1);
        _onHeaderStateChanged?.Invoke();
    }

    internal void CloseHistoryDrawer(bool immediate = false)
    {
        if (!_historyDrawerOpen && !immediate) return;
        _historyDrawerOpen = false;
        _drawerOverlay.IsHitTestVisible = false;
        _drawerMotion.Retarget(0, immediate);
        _onHeaderStateChanged?.Invoke();
    }

    internal void StartNewThread() => StartNewThreadCore(clearDraft: true);

    private void StartNewThreadCore(bool clearDraft, ILauncherRepairSession? repair = null)
    {
        if (!IsHistoryReady || _disposed || ActiveHistoryChanging) return;
        if (_isBusy)
        {
            AgentUi.Hint(LauncherText.Get("请先等待当前回复完成或点击停止。"), ModMain.HintType.Blue);
            return;
        }

        CloseHistoryDrawer();
        CloseModelPickerPopup();
        if (clearDraft)
        {
            ClearDraft();
        }

        InvalidateRuntime();
        if (_activeThread.Messages.Count > 0 || CurrentRepair is not null || _savedRepairDrafts.TryGetValue(_activeThread, out _))
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Insert(0, _activeThread);
        }
        if (repair is not null) BindRepair(repair);

        RenderHistoryList();
        RenderActiveThreadMessages(animateComposerTransition: true);
        FocusComposer();
    }

    // -------- Threads & History --------

    internal Task ClearAllHistoryAsync() =>
        _clearOperation is { IsCompleted: false } ? _clearOperation : _clearOperation = ClearHistoryCoreAsync();

    private async Task ClearHistoryCoreAsync()
    {
        _clearingHistory = true;
        try {
            CancelAutoNaming();
            if (_isBusy) CancelActiveTurn();
            // The archive operation decides success. A provider ignoring cancellation
            // must not delay an error or keep erased conversations on screen.
            await _history.ClearAllAsync();
            if (_disposed) return;
            _historyVersion++;
            if (StoppingClearedTurn) {
                _activityChanged?.Invoke(true);
                _activeActions = null;
                _liveActivity = null;
                _activityClock = null;
            }
            _pendingDiagnosticPrompt = null;
            // Discard a staged diagnostic report, not the user's unsent text and files.
            CancelDiagnosticPreview();
            ClearRepairs();
            DismissOverlays();
            _threadQueues.Clear();
            _injections.Clear();
            _historyListPanel.Children.Clear();
            _threads.Clear();
            _activeThread = new AgentChatThreadRecord();
            _threads.Add(_activeThread);
            _mainStage.IsEnabled = true;
            InvalidateRuntime();
            RenderActiveThreadMessages(false);
            RenderHistoryList();
            SyncComposerVisualState();
        } finally {
            _clearingHistory = false;
        }
    }

    private async void LoadThreadsAndSelectFirst(object sender, RoutedEventArgs args)
    {
        Loaded -= LoadThreadsAndSelectFirst;
        if (_disposed) return;
        var ticket = _focusTicket;
        int version = _historyVersion;
        var history = await _history.LoadAllAsync();
        if (_disposed || version != _historyVersion) return;
        _threads = history;
        if (_threads.Count == 0)
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Insert(0, _activeThread);
        }
        else
        {
            _activeThread = _threads[0];
        }

        _mainStage.IsEnabled = true;
        RenderActiveThreadMessages(animateComposerTransition: false);
        _onHeaderStateChanged?.Invoke();
        if (_pendingDiagnosticPrompt is { Length: > 0 } pendingPrompt)
        {
            _pendingDiagnosticPrompt = null;
            LaunchDiagnosticPrompt(pendingPrompt);
        }
        if (ticket == _focusTicket && IsVisible) FocusComposer();
    }

    private void SelectThread(AgentChatThreadRecord thread)
    {
        if (_disposed || ActiveHistoryChanging || thread == _deletingThread || !_threads.Contains(thread)) return;
        if (_isBusy)
        {
            AgentUi.Hint(LauncherText.Get("当前回复进行中，请先停止或等待结束后再切换会话。"), ModMain.HintType.Blue);
            return;
        }

        if (!ReferenceEquals(_activeThread, thread))
        {
            ClearDraft();
            InvalidateRuntime();
            _activeThread = thread;
            RestoreRepairDraft();
            RenderActiveThreadMessages(animateComposerTransition: true);
        }

        CloseHistoryDrawer();
    }

    private async void DeleteThread(AgentChatThreadRecord thread)
    {
        if (_disposed || _clearingHistory || _deletingThread != null || !_threads.Contains(thread)) return;
        if (_isBusy && ReferenceEquals(_activeThread, thread))
        {
            AgentUi.Hint(LauncherText.Get("请先停止生成，再删除当前对话。"), ModMain.HintType.Blue);
            return;
        }

        if ((thread.Messages.Count > 0 || _repairCards.TryGetValue(thread, out _)) &&
            AgentUi.MyMsgBox(LauncherText.Format("删除「{0}」后无法恢复。", thread.Title),
                LauncherText.Get("删除对话"), LauncherText.Get("删除"), LauncherText.Get("取消"), IsWarn: true) != 1) return;
        await DeleteConfirmedThreadAsync(thread);
    }

    private async Task DeleteConfirmedThreadAsync(AgentChatThreadRecord thread)
    {
        // The confirmation dialog pumps dispatcher work. Recheck ownership before submitting.
        if (_disposed || _clearingHistory || _deletingThread != null || !_threads.Contains(thread)) return;
        bool active = ReferenceEquals(_activeThread, thread);
        if (active && _isBusy) return;
        _deletingThread = thread;
        if (active) _mainStage.IsEnabled = false;
        try {
            if (!await _history.DeleteThreadAsync(thread.Id) || _disposed || !_threads.Remove(thread)) return;
        } finally {
            _deletingThread = null;
            if (active && !_disposed) _mainStage.IsEnabled = true;
        }
        if (active) ClearDraft();
        _threadQueues.Remove(thread);
        ReleaseRepair(thread);
        if (_threads.Count == 0)
        {
            _activeThread = new AgentChatThreadRecord();
            _threads.Add(_activeThread);
            InvalidateRuntime();
        }
        else if (ReferenceEquals(_activeThread, thread))
        {
            _activeThread = _threads[0];
            RestoreRepairDraft();
            InvalidateRuntime();
        }

        RenderHistoryList();
        if (active) RenderActiveThreadMessages(animateComposerTransition: true);
    }

    private void RenderHistoryList()
    {
        if (!_historyDrawerOpen) return;
        _historyListPanel.Children.Clear();
        _historyCountText.Text = $"{_threads.Count} 条";

        foreach (AgentChatThreadRecord thread in _threads)
        {
            bool selected = ReferenceEquals(thread, _activeThread);
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var innerGrid = new Grid();
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(thread.Title) ? LauncherText.Get("新对话") : thread.Title,
                FontSize = 12.5,
                FontWeight = selected ? FontWeights.Medium : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");

            var age = new TextBlock
            {
                Text = FormatRelativeAge(thread.UpdatedAt),
                FontSize = 11,
                Margin = new Thickness(8, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            age.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");

            Grid.SetColumn(title, 0);
            Grid.SetColumn(age, 1);
            innerGrid.Children.Add(title);
            innerGrid.Children.Add(age);

            var selectBtn = new Button
            {
                Content = innerGrid,
                Style = _resources.Style("GlassPresentationRowButton"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 7, 6, 7),
                Margin = new Thickness(0, 0, 0, 2)
            };
            if (selected)
            {
                selectBtn.SetResourceReference(Control.BackgroundProperty, "GlassPresentationSelected");
            }

            AgentChatThreadRecord captured = thread;
            selectBtn.Click += (_, _) => SelectThread(captured);
            Grid.SetColumn(selectBtn, 0);
            rowGrid.Children.Add(selectBtn);

            var delBtn = GlassControls.Close("删除该对话", 24, 11, () => DeleteThread(captured));
            delBtn.SetResourceReference(Control.ForegroundProperty, "GlassPresentationSecondary");
            delBtn.VerticalAlignment = VerticalAlignment.Center;
            delBtn.Margin = new Thickness(2, 0, 0, 2);
            AutomationProperties.SetName(delBtn, "删除对话 " + thread.Title);
            Grid.SetColumn(delBtn, 1);
            rowGrid.Children.Add(delBtn);

            _historyListPanel.Children.Add(rowGrid);
        }
    }

    private static string FormatRelativeAge(DateTimeOffset updatedAt)
    {
        TimeSpan diff = DateTimeOffset.UtcNow - updatedAt.ToUniversalTime();
        if (diff.TotalMinutes < 1) return "刚刚";
        if (diff.TotalHours < 1) return $"{Math.Max(1, (int)diff.TotalMinutes)} 分钟前";
        if (diff.TotalDays < 1) return $"{(int)diff.TotalHours} 小时前";
        if (diff.TotalDays < 30) return $"{(int)diff.TotalDays} 天前";
        return updatedAt.ToLocalTime().ToString("MM-dd");
    }

    private void CancelAutoNaming()
    {
        try { _titleCts?.Cancel(); } catch { }
        _titleCts?.Dispose();
        _titleCts = null;
        _autoNamingThreads.Clear();
    }

    private async Task TryAutoNameThreadAsync(
        AgentChatThreadRecord thread,
        string userText,
        IReadOnlyList<AgentChatAttachmentRecord> attachments,
        string assistantReply,
        LauncherAgentConfig cfg)
    {
        if (_disposed || _clearingHistory || thread.TitleAutoNamed || !_autoNamingThreads.Add(thread.Id)) return;
        _titleCts ??= new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_titleCts.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            IReadOnlyList<string> names = attachments.Count > 0
                ? attachments.Select(a => a.Name).ToList()
                : Array.Empty<string>();
            string? title = await Task.Run(
                () => PclAgentRuntime.GenerateConversationTitleAsync(
                    cfg.ToProviderConfig(),
                    userText,
                    names,
                    assistantReply,
                    linked.Token),
                linked.Token);
            if (_disposed || _clearingHistory || linked.IsCancellationRequested || thread == _deletingThread ||
                string.IsNullOrWhiteSpace(title) || !_threads.Contains(thread))
                return;
            thread.Title = title;
            thread.TitleAutoNamed = true;
            RenderHistoryList();
            // Naming may finish after a newer reply. Do not replace messages or reorder threads.
            await _history.SaveTitleAsync(thread);
        }
        catch
        {
            // Keep the clean instant fallback title if the provider rejects or times out on title generation.
        }
        finally
        {
            _autoNamingThreads.Remove(thread.Id);
        }
    }

    private void StageToolProgress()
    {
        // The exit thread may be about to kill the process. Give it a detached
        // public tool summary now, without requiring a callback into WPF on exit.
        if (!TurnViewDetached && !_clearingHistory && _activeActions is { Steps.Count: > 0 } && _activityClock != null)
            _history.StageInterruptedTurn(_activeThread, _activityClock.ElapsedMilliseconds, _interruptedStatus);
    }

    private void QueueInterruptedTurnOnClose()
    {
        // A replacement shell issues LoadAllAsync on the same ordered queue. Only
        // process exit drains the queue synchronously. Never store the raw draft.
        if (_activeActions is { } actions && _activeThread.Messages.LastOrDefault() is { Role: "assistant" } reply) {
            actions.Finish(_activityClock?.ElapsedMilliseconds ?? 0);
            if (string.IsNullOrEmpty(reply.Text)) reply.Text = LauncherText.Get("（已停止生成）");
            _ = _history.SaveThreadAsync(_activeThread);
        }
    }
}
