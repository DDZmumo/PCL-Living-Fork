// SPDX-License-Identifier: MPL-2.0
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Security;
using PCLLF.Desktop.Backend;
using PCLLF.Desktop.Platform;
using static PCLLF.Modern.WorkspaceControls;

namespace PCLLF.Modern;

internal sealed partial class LivingPage
{
    private AgentMcpSession? mcp;
    private CancellationTokenRegistration mcpShutdown;
    private bool connecting;
    internal IReadOnlyList<AITool>? ExternalTools => Data.AgentEnabled ? mcp?.Tools : null;

    private async Task DisconnectMcpAsync()
    {
        var session = mcp;
        mcp = null;
        mcpShutdown.Dispose();
        if (session != null) await session.DisposeAsync();
    }

    private Task<AgentApprovalDecision> RequestMcpApproval(AgentApprovalRequest request, CancellationToken token)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.InvokeAsync(() => RequestMcpApproval(request, token));
        if (mcp == null || livingView == null || model == null || !Data.AgentEnabled || token.IsCancellationRequested)
            return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.Denied));
        return livingView.ApproveTool(request, model, null, token);
    }

    private StackPanel McpSettings()
    {
        var page = Token;
        string path = Path.Combine(DesktopPaths.Config, "mcp.json");
        var status = Hint("");
        string Describe() => mcp == null ? "未连接" :
            string.Join("\n", mcp.Statuses.Select(server => server.Name + " · " +
                (server.Connected ? $"{server.ToolCount} 个工具" : "连接失败，请检查程序、权限和网络。")));
        status.Text = Describe();
        var open = Btn("配置文件夹", () =>
        {
            if (new FileInfo(path).LinkTarget != null) throw new IOException("请选择普通配置文件。");
            AgentMcpManager.EnsureTemplateFile(path);
            Open(DesktopPaths.Config);
        });
        var disconnect = AsyncBtn("断开", async () =>
        {
            if (Busy || connecting) throw new IOException("请先停止回复或等待连接完成。");
            await DisconnectMcpAsync();
            if (!page.IsCancellationRequested) status.Text = Describe();
        });
        var connect = AsyncBtn("审查并连接", async () =>
        {
            if (Busy || connecting) throw new IOException("请先停止回复或等待连接完成。");
            if (mcp != null) throw new IOException("请先断开当前连接。");
            if (!Data.AgentEnabled || model is not { } current) throw new IOException("请先开启 LivingAgent 并保存模型服务。");
            if (TopLevel.GetTopLevel(deck) is not MainWindow window) return;
            var reviewed = ReviewedMcpServers.Read(path);
            var text = Edit("", reviewed.Summary);
            text.IsReadOnly = text.AcceptsReturn = true;
            text.TextWrapping = TextWrapping.Wrap;
            text.Height = 200;
            var panel = Stack(Hint("仅连接你信任的服务器。stdio 会在本机运行下列程序，HTTP 会联系列出的地址。请先在配置文件中核实参数、环境变量和请求头。"),
                text, Hint("本次运行会将工具说明提供给当前模型。每次调用及发送结果均需单独确认，重启后需重新连接。"));
            if (!await window.ShowPanelAsync("启用外部 MCP 工具？", panel, "连接本次会话", preferredWidth: 540,
                focus: text, cancellation: page, cancelLabel: "取消") || page.IsCancellationRequested ||
                model != current || !Data.AgentEnabled || Busy || connecting || mcp != null) return;
            connecting = true;
            status.Text = "正在连接…";
            try
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(page, vm.Lifetime.Token);
                var session = await reviewed.ConnectAsync(new SessionScopedApprovalGate(RequestMcpApproval), cancellation.Token);
                if (cancellation.IsCancellationRequested || model != current || !Data.AgentEnabled || Busy)
                {
                    await session.DisposeAsync();
                    return;
                }
                mcp = session;
                mcpShutdown = vm.Lifetime.Token.Register(session.Dispose);
                status.Text = Describe();
                if (session.Tools.Count == 0) await DisconnectMcpAsync();
            }
            finally { connecting = false; }
        });
        return SectionBox("MCP 服务器（高级）",
            Caption("外部工具", "编辑配置目录的 mcp.json 后手动连接。示例默认关闭。本地程序需填写完整路径。"),
            Row(open, connect, disconnect), status);
    }
}
