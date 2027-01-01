// SPDX-License-Identifier: MPL-2.0
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using PCLCS;
using PCLLF.Agent.Core.Conversation;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;
using PCLLF.Desktop.Backend;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class WorkspaceLayout : WorkspacePage
{
    internal Func<AgentProviderConfig, IChatClient>? AgentClientFactory { get; set; }

    private sealed partial class LivingView
    {
        private CancellationTokenSource? toolApproval;

        private async Task<AgentApprovalDecision> ApproveTool(AgentApprovalRequest request, AgentProviderConfig provider,
            Instance game, CancellationToken ct)
        {
            if (!Dispatcher.UIThread.CheckAccess())
                return await Dispatcher.UIThread.InvokeAsync(() => ApproveTool(request, provider, game, ct));

            var denied = new AgentApprovalDecision(AgentApprovalOutcome.Denied);
            bool Current() => !ct.IsCancellationRequested && !Vm.Lifetime.IsCancellationRequested &&
                Vm.IsHome && Vm.Living && host.model == provider && ReferenceEquals(Vm.Selected, game) &&
                !current.Archived && Settings.AgentEnabled && Settings.AgentFiles && Settings.AgentLocalToolsEnabled &&
                Settings.AgentInspectionEnabled && (request.ToolName != "load_skill" || Settings.AgentSkills);
            if (!Current() || confirming || picking || overlay.IsVisible || TopLevel.GetTopLevel(Root) is not MainWindow window)
                return denied;

            // Like GlassAgentChatView, do not let a normal composer action approve a tool.
            // Local reads and disclosure to the provider are separate, one-use decisions.
            bool preview = request.Tier == AgentApprovalTier.Network;
            var target = Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var endpoint)
                ? endpoint.Authority : provider.Kind == AgentModelProviderKind.Anthropic ? "api.anthropic.com" : "api.openai.com";
            var content = Stack();
            // Keep Enter on the composer from accepting the permission as the card appears.
            content.Focusable = true;
            if (Settings.AgentPersona && stage.Bounds.Height > 390) content.Children.Add(Persona("Diagnose", 68));
            content.Children.Add(Text(LauncherText.Get(request.Summary) + " · " + game.Id, 14, true));
            if (preview)
            {
                content.Children.Add(Hint(LauncherText.Get("发送至") + " " + target));
                var text = Edit("", request.Detail);
                text.AcceptsReturn = true;
                text.IsReadOnly = true;
                text.TextWrapping = TextWrapping.Wrap;
                text.Height = Math.Clamp(stage.Bounds.Height - 250, 96, 210);
                text.VerticalContentAlignment = VerticalAlignment.Top;
                text.FontSize = 12;
                AutomationProperties.SetName(text, LauncherText.Get("本地检查结果"));
                content.Children.Add(text);
                content.Children.Add(Hint("只发送上方内容。请先检查隐私信息，拒绝后可从加号菜单手动编辑摘要。"));
            }
            else
            {
                if (request.Detail is { } name) content.Children.Add(Hint(name));
                content.Children.Add(Hint("只在本机读取。你可以先查看结果，再决定是否发送给模型。"));
            }
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            confirming = true;
            toolApproval = pending;
            RefreshQueue();
            try
            {
                // Use the shared modal above notifications, with the shell's Esc, focus and shutdown handling.
                var approved = await window.ShowPanelAsync(preview ? "确认发送检查结果" : "允许本次本地检查？", content,
                    preview ? "发送这份结果" : "允许读取一次", preferredWidth: 500, focus: content,
                    cancellation: pending.Token, cancelLabel: "拒绝");
                return approved && !pending.IsCancellationRequested && Current()
                    ? new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce) : denied;
            }
            finally
            {
                confirming = false;
                toolApproval = null;
                RefreshQueue();
            }
        }

        // GlassAgentActivity keeps tool arguments and raw results out of the timeline.
        private Control ActivityDetails(AgentChatMessageRecord activity)
        {
            var details = Stack();
            details.Spacing = 4;
            details.Margin = new Thickness(18, 0, 0, 6);
            details.IsVisible = false;
            var arrow = AgentIcon("M1,1 L5,5 L1,9", 9);
            var rotation = new RotateTransform();
            arrow.RenderTransform = rotation;
            var title = LauncherText.Get("执行过程") + " · " + activity.Actions.Count;
            var toggle = host.Btn(title, () =>
            {
                details.IsVisible = !details.IsVisible;
                rotation.Angle = details.IsVisible ? 90 : 0;
            });
            toggle.Classes.Clear();
            toggle.Classes.Add("row");
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Content = Row(arrow, Hint(title));
            AutomationProperties.SetName(toggle, title);
            foreach (var step in activity.Actions)
            {
                if (!string.IsNullOrWhiteSpace(step.Progress)) details.Children.Add(FormattedAnswer(step.Progress));
                string status = step.State switch
                {
                    AgentActionState.Denied => "已拒绝", AgentActionState.Completed => "已完成",
                    AgentActionState.Failed => "失败", _ => "已中断"
                };
                details.Children.Add(Pair(Hint(step.Title),
                    Hint(LauncherText.Get(status) + $" · {step.DurationMs / 1000d:0.0} s")));
            }
            var group = Stack(toggle, details);
            group.Spacing = 2;
            return group;
        }
    }
}
