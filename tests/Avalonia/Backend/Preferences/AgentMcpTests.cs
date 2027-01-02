// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Mcp;
using PCLLF.Agent.Core.Security;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AgentMcpTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("LF-mcp-");
    public void Dispose() => folder.Delete(true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConfirmInvocationAndDisclosureSeparatelyEvenInFullMode(bool invoke, bool share)
    {
        var requests = new List<AgentApprovalRequest>();
        int called = 0;
        var inner = AIFunctionFactory.Create((string text) =>
        {
            called++;
            return "reviewed-fixture-" + text;
        }, "lookup");
        var gate = new SessionScopedApprovalGate((request, _) =>
        {
            requests.Add(request);
            bool allow = request.Tier == AgentApprovalTier.L2HighRisk ? invoke : share;
            return Task.FromResult(new AgentApprovalDecision(allow ? AgentApprovalOutcome.ApprovedOnce : AgentApprovalOutcome.Denied));
        }) { Mode = AgentApprovalMode.Full };
        var tool = AgentMcpManager.CreateGatedExternalTool("fixture", "mcp_fixture_lookup", inner, gate, reviewResults: true);
        var result = Assert.IsType<string>(await tool.InvokeAsync(new AIFunctionArguments { ["text"] = "value" }));
        Assert.Equal(invoke ? 1 : 0, called);
        Assert.Equal(invoke ? 2 : 1, requests.Count);
        Assert.All(requests, request => Assert.True(request.ForcePrompt));
        Assert.Contains("value", requests[0].Detail);
        if (invoke)
        {
            Assert.Equal(AgentApprovalTier.Network, requests[1].Tier);
            Assert.Contains("reviewed-fixture", requests[1].Detail);
        }
        Assert.Equal(share, result.Contains("reviewed-fixture"));
        Assert.Equal(!share, result.Contains("denied"));
    }

    [Fact]
    public async Task CancelAfterConfirmationPreventsInvocation()
    {
        using var stop = new CancellationTokenSource();
        int count = 0;
        var inner = AIFunctionFactory.Create(() => ++count, "echo");
        var gate = new SessionScopedApprovalGate((_, _) =>
        {
            stop.Cancel();
            return Task.FromResult(new AgentApprovalDecision(AgentApprovalOutcome.ApprovedOnce));
        });
        var tool = AgentMcpManager.CreateGatedExternalTool("fixture", "echo", inner, gate, reviewResults: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.InvokeAsync(new AIFunctionArguments(), stop.Token).AsTask());
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task ReviewHoldsSnapshotAndHidesAuthenticationHeaders()
    {
        var path = Path.Combine(folder.FullName, "mcp.json");
        AgentMcpManager.EnsureTemplateFile(path);
        Assert.Throws<IOException>(() => ReviewedMcpServers.Read(path));
        File.WriteAllText(path, """
            {"mcpServers":{"first":{"url":"https://example.invalid/mcp","headers":{"Authorization":"private-fixture"}}}}
            """);
        var review = ReviewedMcpServers.Read(path);
        File.WriteAllText(path, """{"mcpServers":{"second":{"url":"https://other.invalid"}}}""");
        Assert.Contains("first", review.Summary);
        Assert.DoesNotContain("private-fixture", review.Summary);
        Assert.DoesNotContain("second", review.Summary);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            review.ConnectAsync(new SessionScopedApprovalGate(), new CancellationToken(true)));
    }

    [Theory]
    [InlineData("""{"servers":{"example":{"command":"relative-program"}}}""")]
    [InlineData("""{"servers":{"example":{"url":"http://example.invalid"}}}""")]
    [InlineData("""{"servers":{"example":{"url":"https://example.invalid?key=private-fixture"}}}""")]
    [InlineData("""{"servers":{"example":{"url":"https://name:private-fixture@example.invalid"}}}""")]
    [InlineData("{")]
    public void InvalidConfigNeverStartsAnything(string json)
    {
        string path = Path.Combine(folder.FullName, "mcp.json");
        File.WriteAllText(path, json);
        var error = Assert.Throws<IOException>(() => ReviewedMcpServers.Read(path));
        Assert.DoesNotContain("private-fixture", error.ToString());
    }
}
