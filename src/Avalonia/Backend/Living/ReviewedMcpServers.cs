// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.Json;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Desktop.Backend;

// A review is scoped to this process and one explicit connection. Secrets from
// headers and environment variables are never included in status text or logs.
public sealed class ReviewedMcpServers
{
    private readonly McpServerDefinition[] definitions;
    public string Summary { get; }

    private ReviewedMcpServers(McpServerDefinition[] servers)
    {
        definitions = servers;
        var lines = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in servers)
        {
            if (server.Name.Length is 0 or > 80 || server.Name.Any(char.IsControl) || !names.Add(server.Name))
                throw new IOException("MCP 服务器需要不重复的有效名称。");
            if (server.Transport == McpServerTransportKind.Http)
            {
                if (!Uri.TryCreate(server.Url, UriKind.Absolute, out var uri) ||
                    !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) ||
                    uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
                    throw new IOException("MCP 地址须为 HTTPS 或本机 HTTP，禁止在地址中附带凭据。");
                lines.Add($"{server.Name} · HTTP\n{uri.AbsoluteUri}\n请求头 {JsonSerializer.Serialize(server.Headers?.Keys ?? [])}");
            }
            else
            {
                if (string.IsNullOrEmpty(server.Command) || !Path.IsPathFullyQualified(server.Command) ||
                    server.Command.Any(char.IsControl) || !File.Exists(server.Command))
                    throw new IOException("请在 MCP 配置中指定本机可执行文件的完整路径。");
                if (!string.IsNullOrWhiteSpace(server.WorkingDirectory) &&
                    (!Path.IsPathFullyQualified(server.WorkingDirectory) || !Directory.Exists(server.WorkingDirectory)))
                    throw new IOException("请检查 MCP 工作目录的完整路径。");
                lines.Add($"{server.Name} · stdio\n{server.Command}\n参数 {JsonSerializer.Serialize(server.Arguments ?? [])}" +
                    $"\n目录 {JsonSerializer.Serialize(server.WorkingDirectory ?? Environment.CurrentDirectory)}" +
                    $"\n环境变量 {JsonSerializer.Serialize(server.EnvironmentVariables?.Keys ?? [])}");
            }
        }
        Summary = string.Join("\n\n", lines);
    }

    public static ReviewedMcpServers Read(string file)
    {
        if (!File.Exists(file) || new FileInfo(file).LinkTarget != null)
            throw new IOException("请先创建并检查本机 mcp.json 文件。");
        using var input = File.OpenRead(file);
        if (input.Length > 256 * 1024) throw new IOException("MCP 配置超过 256 KiB。");
        var buffer = new byte[checked((int)input.Length)];
        input.ReadExactly(buffer);
        try
        {
            var json = new UTF8Encoding(false, true).GetString(buffer).TrimStart('\uFEFF');
            var servers = AgentMcpManager.ParseConfigJson(json).Where(item => item.Enabled).ToArray();
            if (servers.Length == 0) throw new IOException("未启用任何 MCP 服务器，请检查 mcp.json。");
            return new ReviewedMcpServers(servers);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new IOException("MCP 配置格式错误，请检查 mcp.json。");
        }
    }

    public Task<AgentMcpSession> ConnectAsync(IAgentApprovalGate gate, CancellationToken token) =>
        AgentMcpManager.ConnectReviewedServersAsync(definitions, gate, token);
}
