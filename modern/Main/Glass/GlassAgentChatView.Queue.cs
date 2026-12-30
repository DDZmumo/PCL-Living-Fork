// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    // The caption is safe for the transcript. The actual prompt, including attachment
    // snapshots, only lives in memory and belongs to the thread where it was entered.
    private sealed class QueuedInput(string caption, ChatMessage prompt, IReadOnlyList<AgentChatAttachmentRecord>? attachments = null)
    {
        internal readonly string Caption = caption;
        internal readonly ChatMessage Prompt = prompt;
        internal readonly IReadOnlyList<AgentChatAttachmentRecord> Attachments = attachments ?? Array.Empty<AgentChatAttachmentRecord>();
        internal bool Priority;
        internal bool Paused;
        internal Task? Injection;
    }

    private readonly ConditionalWeakTable<AgentChatThreadRecord, List<QueuedInput>> _threadQueues = new();
    private List<QueuedInput> PendingInputs => _threadQueues.GetOrCreateValue(_activeThread);
    private readonly List<QueuedInput> _injections = new();
    private readonly StackPanel _queuePanel = new();
    private const double QueueRowHeight = 42;
    private bool _finishingTurn;
    // A cleared turn still owns the single request slot until its provider returns.
    // Its callbacks cannot touch the replacement conversation or consume a new draft.
    private int? _turnHistoryVersion;
    private bool StoppingClearedTurn => _turnHistoryVersion is int version && version != _historyVersion;
    private bool TurnViewDetached => _disposed || StoppingClearedTurn;

    private static bool CheckSendConfig()
    {
        var cfg = LauncherAgentConfigStore.Current;
        if (!cfg.Enabled) return false;
        if (cfg.HasModelCredentials) return true;
        AgentUi.Hint("请先在「更多 → LivingAgent」填写模型服务和 API Key。", ModMain.HintType.Red);
        return false;
    }

    private async Task RunTurnsAsync(QueuedInput current)
    {
        if (_isBusy || _disposed || ActiveHistoryChanging) return;
        _turnHistoryVersion = _historyVersion;
        SetBusyUi(true);
        try {
            while (!_disposed) {
                _finishingTurn = false;
                bool completed = await RunOneTurnAsync(current);
                if (TurnViewDetached) break;
                if (!completed) {
                    // A stop, error or endpoint change must not silently launch another request.
                    foreach (var waiting in PendingInputs) {
                        waiting.Priority = false;
                        waiting.Paused = true;
                    }
                    break;
                }
                if (_clearingHistory || !LauncherAgentConfigStore.Current.Enabled) break;
                var next = PendingInputs.FirstOrDefault(item => item.Priority)
                    ?? PendingInputs.FirstOrDefault(item => !item.Paused);
                if (next is null) break;
                PendingInputs.Remove(next);
                RenderQueue();
                current = next;
            }
        } finally {
            _finishingTurn = false;
            _turnHistoryVersion = null;
            if (!_disposed) {
                SetBusyUi(false);
                RenderQueue();
            }
        }
    }

    private async Task SendNowAsync(QueuedInput item)
    {
        if (_disposed || ActiveHistoryChanging || item.Priority || !PendingInputs.Contains(item) || !CheckSendConfig()) return;
        if (!_isBusy) {
            PendingInputs.Remove(item);
            RenderQueue();
            await RunTurnsAsync(item);
            return;
        }
        item.Priority = true;
        item.Paused = false;
        if (!_finishingTurn && _session is { IsRunning: true } session &&
            _activeTurnCts is { IsCancellationRequested: false }) Inject(item, session);
        // If the session is still connecting, RunOneTurnAsync injects at startup.
        // If the loop is already closing, this item leads the next turn instead.
        RenderQueue();
    }

    private void Inject(QueuedInput item, PclAgentSession session)
    {
        if (!session.SupportsMidTurnSteering || item.Injection != null) return;
        item.Prompt.MessageId = Guid.NewGuid().ToString("N");
        item.Injection = session.EnqueueSteeringMessageAsync(item.Prompt, _activeTurnCts!.Token);
        _injections.Add(item);
    }

    private async Task<List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)>?> ReconcileInjectionsAsync(bool finishing)
    {
        if (_injections.Count == 0 || _session is not { } session || TurnViewDetached) return null;
        var batch = _injections.ToArray();
        List<(string Caption, IReadOnlyList<AgentChatAttachmentRecord> Attachments)>? delivered = null;
        foreach (var item in batch) {
            try { await item.Injection!; }
            catch (Exception) {
                if (TurnViewDetached) return null;
                // Keep the original bubble available for retry if the SDK rejected it.
                _injections.Remove(item);
                item.Injection = null;
                item.Priority = false;
                item.Paused = true;
                AgentUi.Hint("插话未发送，已保留在队列中。", ModMain.HintType.Blue);
            }
        }
        if (TurnViewDetached) return null;
        bool changed = false;
        try {
            var pending = await session.PendingSteeringIdsAsync(reclaim: finishing);
            if (TurnViewDetached) return null;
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
            if (TurnViewDetached || !finishing) return null;
            // Delivery is uncertain. Do not replay in this or a later model session.
            foreach (var item in _injections) {
                item.Priority = false;
                item.Paused = true;
                item.Injection = null;
            }
            _injections.Clear();
            InvalidateRuntime();
            AgentUi.Hint("无法确认插话是否送达，已暂停重发，请先核对回复。", ModMain.HintType.Blue);
            changed = true;
        }
        if (changed) { RenderQueue(); QueueFollow(); }
        return delivered;
    }

    private void RenderQueue(bool scrollToEnd = false)
    {
        _queuePanel.Children.Clear();
        if (_disposed || !IsHistoryReady || PendingInputs.Count == 0) {
            _steeringBar.Visibility = Visibility.Collapsed;
            if (!_disposed) ApplyComposerPosition(_composerStateProgress);
            return;
        }
        foreach (var item in PendingInputs) {
            var row = new DockPanel { Height = QueueRowHeight, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(24, 0, 0, 0) };
            var send = QueueButton(SendArrowGlyph, "直接发送");
            send.IsEnabled = !item.Priority;
            send.Click += async (_, _) => await SendNowAsync(item);
            var disc = new GlassSurface {
                Child = send, Width = 30, Height = 30, CornerRadius = new CornerRadius(15),
                BorderThickness = new Thickness(.8), BlurRadius = 24, IsBackdropSurface = true,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0)
            };
            disc.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
            disc.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationPrimaryEdge");
            GlassMaterial.SetMinimumBackdropOpacity(disc, .72);
            row.Children.Add(disc);

            var contents = new DockPanel();
            if (!item.Priority) {
                var remove = QueueButton("M5 5 L15 15 M15 5 L5 15", "移出队列");
                remove.Click += (_, _) => {
                    if (!item.Priority && PendingInputs.Remove(item)) RenderQueue();
                };
                DockPanel.SetDock(remove, Dock.Right);
                contents.Children.Add(remove);
            }
            var state = Caption(item.Priority ? LauncherText.Get("插话中") : item.Paused ? LauncherText.Get("已暂停") : LauncherText.Get("排队中"), true, 11.5);
            state.Margin = new Thickness(0, 0, 10, 0);
            contents.Children.Add(state);
            string displayCaption = QueueDisplayCaption(item.Caption, item.Attachments);
            var text = Caption(displayCaption.ReplaceLineEndings(" "), false, 13);
            text.ToolTip = displayCaption.Length <= 400 ? displayCaption : displayCaption[..400] + "…";
            contents.Children.Add(text);
            var card = new GlassSurface {
                Child = contents, Margin = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 4, 6, 4),
                CornerRadius = new CornerRadius(16, 16, 6, 16), BorderThickness = new Thickness(.8),
                Height = 36, VerticalAlignment = VerticalAlignment.Center, BlurRadius = 26, IsBackdropSurface = true
            };
            card.SetResourceReference(Border.BackgroundProperty, "GlassPresentationDialogFill");
            card.SetResourceReference(Border.BorderBrushProperty, "GlassPresentationPrimaryEdge");
            row.Children.Add(card);
            _queuePanel.Children.Add(row);
        }
        _steeringBar.Visibility = Visibility.Visible;
        ApplyComposerPosition(_composerStateProgress);
        if (scrollToEnd) _steeringBar.ScrollToEnd();
    }

    private static Button QueueButton(string path, string label)
    {
        var button = GlassControls.Icon(Icon(path, 14, "GlassPresentationText", 0), label, 28);
        button.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetInitialShowDelay(button, 150);
        return button;
    }
}
