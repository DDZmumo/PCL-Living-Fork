// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCLLF.Wpf.Glass;

namespace PCL;

internal sealed partial class GlassAgentChatView
{
    private IReadOnlyList<AgentQueuedInput> PendingInputs => Conversation.Queue;
    private readonly StackPanel _queuePanel = new();
    private const double QueueRowHeight = 42;
    private bool StoppingClearedTurn => Conversation.StoppingClearedTurn;

    private static bool CheckSendConfig()
    {
        var cfg = LauncherAgentConfigStore.Current;
        if (!cfg.Enabled) return false;
        if (cfg.HasModelCredentials) return true;
        AgentUi.Hint("请先在「更多 → LivingAgent」填写模型服务和 API Key。", ModMain.HintType.Red);
        return false;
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
            send.Click += (_, _) => {
                if (!_disposed && CheckSendConfig()) _ = Conversation.SendNowAsync(item);
            };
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
                    if (!_disposed) Conversation.Remove(item);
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
