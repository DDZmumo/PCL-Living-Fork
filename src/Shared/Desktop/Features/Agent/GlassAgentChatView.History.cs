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
using System.Windows.Automation;
using System.Windows.Controls;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private bool _clearingHistory => Conversation.IsClearingHistory;
    private bool ActiveHistoryChanging => Conversation.ActiveHistoryChanging;
    private IReadOnlyList<AgentChatThreadRecord> _threads => Conversation.Threads;
    private AgentChatThreadRecord _activeThread => Conversation.ActiveThread!;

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
        if (Conversation.StartNewThread(clearDraft, repair)) FocusComposer();
    }

    internal Task ClearAllHistoryAsync() => Conversation.ClearAllHistoryAsync();

    private async void BindConversation(object sender, RoutedEventArgs args)
    {
        Loaded -= BindConversation;
        if (_disposed) return;
        int ticket = _focusTicket;
        await Conversation.LoadAsync();
        if (_disposed) return;
        _bound = true;
        _mainStage.IsEnabled = true;
        _observation = Conversation.Observe(OnConversationChanged);
        if (_pendingDiagnosticPrompt is { Length: > 0 } pending)
        {
            _pendingDiagnosticPrompt = null;
            LaunchDiagnosticPrompt(pending);
        }
        if (ticket == _focusTicket && IsVisible) FocusComposer();
    }

    private void SelectThread(AgentChatThreadRecord thread)
    {
        if (_disposed || ActiveHistoryChanging || !_threads.Contains(thread)) return;
        if (_isBusy)
        {
            AgentUi.Hint(LauncherText.Get("当前回复进行中，请先停止或等待结束后再切换会话。"), ModMain.HintType.Blue);
            return;
        }
        if (Conversation.SelectThread(thread)) CloseHistoryDrawer();
    }

    private async void DeleteThread(AgentChatThreadRecord thread)
    {
        if (_disposed || _clearingHistory || Conversation.IsDeleting || !_threads.Contains(thread)) return;
        if (_isBusy && ReferenceEquals(_activeThread, thread))
        {
            AgentUi.Hint(LauncherText.Get("请先停止生成，再删除当前对话。"), ModMain.HintType.Blue);
            return;
        }

        if ((thread.Messages.Count > 0 || Conversation.RepairFor(thread) != null) &&
            AgentUi.MyMsgBox(LauncherText.Format("删除「{0}」后无法恢复。", thread.Title),
                LauncherText.Get("删除对话"), LauncherText.Get("删除"), LauncherText.Get("取消"), IsWarn: true) != 1) return;
        await DeleteConfirmedThreadAsync(thread);
    }

    private async Task DeleteConfirmedThreadAsync(AgentChatThreadRecord thread)
    {
        // The confirmation dialog pumps dispatcher work. Recheck ownership before submitting.
        if (_disposed || _clearingHistory || Conversation.IsDeleting || !_threads.Contains(thread)) return;
        bool active = ReferenceEquals(_activeThread, thread);
        if (active && _isBusy) return;
        if (active) _mainStage.IsEnabled = false;
        try { await Conversation.DeleteThreadAsync(thread); }
        finally { if (active && !_disposed) _mainStage.IsEnabled = true; }
    }

    private void RestoreComposer()
    {
        _draftRevision++;
        _inputBox.Text = Conversation.Draft.Text;
        _inputBox.CaretIndex = _inputBox.Text.Length;
        RefreshAttachments();
        UpdateDiagnosticReviewBanner();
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
}
