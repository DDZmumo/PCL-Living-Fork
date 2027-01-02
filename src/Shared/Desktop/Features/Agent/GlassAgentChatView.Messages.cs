// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PCLLF.Wpf.Glass;
using PCLLF.Wpf.Motion;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private const int MessagePageSize = 24;
    private int _firstMessageIndex;
    private FrameworkElement? _historyAnchor;
    private DispatcherOperation? _restoreHistory;
    private bool _followOutput = true;
    private bool _scrollQueued;

    private void RenderActiveThreadMessages(bool animateComposerTransition)
    {
        StopRestoringHistory();
        DetachLiveReply();
        RenderQueue();
        SmoothScroll.Stop(_messagesScroll);
        _historyAnchor = null;
        _messagesPanel.Children.Clear();
        SyncRepairCard();
        var pending = Conversation.CurrentReply;
        _firstMessageIndex = _activeThread.Messages.Count - (pending is null ? 0 : 1);
        var reading = Conversation.ReadingStart;
        _followOutput = reading is null || reading >= _firstMessageIndex;
        PrependMessagePage(_followOutput ? 0 : reading.GetValueOrDefault());
        if (pending != null) AttachLiveReply(pending, restoring: true);
        bool hasContent = _messagesPanel.Children.Count != 0 || CurrentRepair is not null;
        SetConversationStageVisible(hasContent, animate: animateComposerTransition);
        if (hasContent && _followOutput) FollowLatest();
        else if (reading is int first) RestoreHistoryRange(first);
    }

    private void StopRestoringHistory()
    {
        _restoreHistory?.Abort();
        _restoreHistory = null;
    }

    private void RestoreHistoryRange(int first)
    {
        if (_firstMessageIndex <= first) return;
        // Keep a frame responsive even when the reader had paged through a large archive.
        // The shell applies its relative scroll position at ContextIdle, after these batches.
        _restoreHistory = Dispatcher.InvokeAsync(() => {
            _restoreHistory = null;
            if (_disposed || _followOutput || first != Conversation.ReadingStart) return;
            PrependMessagePage(first);
            RestoreHistoryRange(first);
        }, DispatcherPriority.Background);
    }

    private static bool HasMessageContent(AgentChatMessageRecord message) =>
        !string.IsNullOrEmpty(message.Text) || message.Actions.Count != 0 ||
        message.ToolSummaries.Count != 0 || message.Attachments.Count != 0;

    private void PrependMessagePage(int stopAt = 0)
    {
        // Index the full transcript, including empty in-flight placeholders. Appending a
        // reply (or splitting it at a steering boundary) never shifts this prefix.
        var messages = _activeThread.Messages;
        int end = _firstMessageIndex;
        int count = 0;
        while (_firstMessageIndex > stopAt && count < MessagePageSize) {
            if (HasMessageContent(messages[--_firstMessageIndex])) count++;
        }
        while (_firstMessageIndex > stopAt && !HasMessageContent(messages[_firstMessageIndex - 1]))
            _firstMessageIndex--;

        var rows = _messagesPanel.Children;
        if (_firstMessageIndex > 0 && rows.Count == 0) {
            var more = GlassControls.Command(LauncherText.Get("加载更早的消息"), size: GlassControls.Size.Compact);
            more.HorizontalAlignment = HorizontalAlignment.Center;
            more.Margin = new Thickness(0, 0, 0, 8);
            more.Click += (_, _) => { if (more.Parent == _messagesPanel) LoadEarlierMessages(); };
            rows.Add(more);
        } else if (_firstMessageIndex == 0 && rows.Count > 0) {
            rows.RemoveAt(0);
        }

        int at = _firstMessageIndex > 0 ? 1 : 0;
        for (int i = _firstMessageIndex; i < end; i++) {
            if (HasMessageContent(messages[i])) rows.Insert(at++, BuildMessageBubble(messages[i]));
        }
    }

    private void LoadEarlierMessages()
    {
        if (_disposed || _clearingHistory || _firstMessageIndex == 0 || _historyAnchor != null) return;
        StopRestoringHistory();
        SmoothScroll.Stop(_messagesScroll);
        _followOutput = false;
        // Anchor to the original bubble itself. ExtentHeight also includes incoming
        // streaming text below it, so an extent delta would move the reader.
        var anchor = _historyAnchor = (FrameworkElement)_messagesPanel.Children[1];
        double top = anchor.TranslatePoint(default, _messagesPanel).Y;
        double offset = _messagesScroll.VerticalOffset;
        PrependMessagePage();
        Conversation.RememberReadingRange(_activeThread, _firstMessageIndex);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            if (_disposed || _historyAnchor != anchor) return;
            _historyAnchor = null;
            _messagesScroll.ScrollToVerticalOffset(offset + anchor.TranslatePoint(default, _messagesPanel).Y - top);
        }));
    }

    private void FollowLatest()
    {
        StopRestoringHistory();
        _historyAnchor = null;
        _followOutput = true;
        if (IsHistoryReady) Conversation.RememberReadingRange(_activeThread, null);
        QueueFollow();
    }

    private void OnMessagesScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (_disposed || !IsHistoryReady || !ReferenceEquals(e.OriginalSource, _messagesScroll) || _historyAnchor != null) return;
        if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && e.VerticalChange != 0) {
            StopRestoringHistory();
            _followOutput = _messagesScroll.ScrollableHeight - e.VerticalOffset < 6;
            Conversation.RememberReadingRange(_activeThread, _followOutput ? null : _firstMessageIndex);
            if (e.VerticalChange < 0 && e.VerticalOffset <= 1) LoadEarlierMessages();
        } else if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
            QueueFollow();
    }

    private void QueueFollow()
    {
        if (!_followOutput || _scrollQueued || _disposed) return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
            _scrollQueued = false;
            if (!_disposed && _followOutput && _messagesScroll.IsVisible)
                _messagesScroll.ScrollToEnd();
        }));
    }

    // -------- Frosted Glass Chat Bubbles (User & AI) --------

    internal sealed record LiveAssistantHandles(StackPanel Pending, TextBlock Status, GlassAgentActivity Activity)
    {
        /// <summary>The answer as it streams in; added under the bubble once the first visible text arrives.</summary>
        internal GlassAgentLiveText? Text { get; private set; }

        internal void Refresh(AgentActionLog actions, long elapsed)
        {
            Activity.Refresh(true, elapsed);
            Sync(actions);
        }

        // The pending row shows while nothing is being said and no tool is running.
        internal void Sync(AgentActionLog actions)
        {
            Pending.Visibility = Text?.HasText == true || actions.Steps.Any(step => step.Pending) ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = actions.Answer.Length > 0 ? LauncherText.Get("正在生成回复…") : actions.Steps.Count == 0 ? LauncherText.Get("思考中…") : LauncherText.Get("正在整理结果…");
        }

        internal void Show(string text, Action rendered, bool restoring = false)
        {
            if (Text is null)
            {
                if (text.Length == 0 || Pending.Parent is not Panel panel) return;
                Text = new GlassAgentLiveText();
                Text.Rendered += rendered;
                panel.Children.Add(Text);
            }
            if (restoring) Text.Restore(text);
            else Text.SetTarget(text);
        }
    }

    internal FrameworkElement BuildMessageBubble(AgentChatMessageRecord msg, out LiveAssistantHandles? liveHandles, bool streaming)
    {
        bool isUser = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase);
        liveHandles = null;

        if (isUser)
        {
            UIElement userContent;
            if (msg.Attachments.Count > 0)
            {
                var userStack = new StackPanel();
                userStack.Children.Add(BuildUserAttachmentsPanel(msg.Attachments));
                if (!string.IsNullOrWhiteSpace(msg.Text))
                {
                    var tb = new TextBox
                    {
                        Text = msg.Text,
                        IsReadOnly = true,
                        BorderThickness = new Thickness(0),
                        Background = Brushes.Transparent,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 14,
                        Padding = new Thickness(0),
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    tb.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
                    userStack.Children.Add(tb);
                }
                userContent = userStack;
            }
            else
            {
                var tb = new TextBox
                {
                    Text = msg.Text,
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Padding = new Thickness(0)
                };
                tb.SetResourceReference(Control.ForegroundProperty, "GlassPresentationText");
                userContent = tb;
            }

            var userBubble = new GlassSurface
            {
                Child = userContent,
                CornerRadius = new CornerRadius(18, 18, 6, 18),
                Padding = new Thickness(14, 9, 14, 9),
                Margin = new Thickness(92, 4, 4, 12),
                HorizontalAlignment = HorizontalAlignment.Right,
                BorderThickness = new Thickness(0.85),
                BlurRadius = 26,
                TintOpacity = 1,
                HighlightOpacity = 0
            };
            userBubble.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
            userBubble.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationPrimaryEdge");
            return userBubble;
        }

        // Assistant frosted glass bubble — legible over ANY bright or dark wallpaper
        var contentStack = new StackPanel();

        var activity = new GlassAgentActivity(msg, _resources, RenderMarkdownElement);

        bool showPersona = GlassLivingPersonaAssets.IsEnabled;
        Border? avatarBadge = showPersona ? GlassLivingPersonaAssets.CreateAvatarBadge(24, 0.9, new Thickness(0, 0, 8, 0)) : null;
        var agentName = new TextBlock { Text = avatarBadge is not null ? "予生 · LivingAgent" : "LivingAgent", FontWeight = FontWeights.SemiBold,
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        agentName.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationText");
        var author = new DockPanel { MinHeight = 24, Margin = new Thickness(0, 0, 0, 6) };
        if (avatarBadge is not null) author.Children.Add(avatarBadge);
        else author.Children.Add(Icon(SparkGlyph, 16, "GlassPresentationText", 7));
        author.Children.Add(agentName);
        contentStack.Children.Add(author);
        contentStack.Children.Add(activity);

        if (!streaming)
        {
            if (!string.IsNullOrEmpty(msg.Text)) contentStack.Children.Add(RenderMarkdownElement(msg.Text));
        }
        else
        {
            var liveBody = new TextBlock
            {
                Text = LauncherText.Get("思考中…"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            };
            liveBody.SetResourceReference(TextBlock.ForegroundProperty, "GlassPresentationSecondary");
            var spinner = new BlockCurveLoader { Width = 17, Height = 17, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            spinner.SetResourceReference(BlockCurveLoader.ForegroundProperty, "GlassPresentationSecondary");
            var pending = new StackPanel { Orientation = Orientation.Horizontal };
            pending.Children.Add(spinner);
            pending.Children.Add(liveBody);
            contentStack.Children.Add(pending);
            liveHandles = new LiveAssistantHandles(pending, liveBody, activity);
        }

        var aiBubble = new GlassSurface
        {
            Child = contentStack,
            CornerRadius = new CornerRadius(18, 18, 18, 6),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(4, 2, 42, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0.8),
            BlurRadius = 26,
            TintOpacity = 1,
            HighlightOpacity = 0
        };
        aiBubble.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
        aiBubble.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationEdge");
        return aiBubble;
    }

    private FrameworkElement BuildMessageBubble(AgentChatMessageRecord msg) => BuildMessageBubble(msg, out _, false);

    private FrameworkElement RenderMarkdownElement(string markdown) => GlassAgentMarkdown.Render(markdown);

    private void FinishActivity(LiveAssistantHandles live, AgentChatMessageRecord message, long elapsed)
    {
        live.Activity.Refresh(false, elapsed);
        if (live.Pending.Parent is Panel panel)
        {
            panel.Children.Remove(live.Pending);
            if (string.IsNullOrWhiteSpace(message.Text)) {
                if (live.Text != null) panel.Children.Remove(live.Text);
                return;
            }
            // A reply that was already typing finishes typing, then settles into its final layout.
            if (live.Text is { } text)
            {
                text.Complete(message.Text);
                return;
            }
            var body = RenderMarkdownElement(message.Text);
            panel.Children.Add(body);
            GlassAgentMarkdown.Reveal(body);
        }
    }
}
