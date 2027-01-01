// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Conversation;
using PCLLF.Agent.Core.Security;
using PCLLF.Desktop.Backend;
using Xunit;

namespace PCLLF.Modern.Tests;

public sealed class AgentLocalToolTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("agent-local-");
    private Instance Game => new(root.FullName, "fixture", "1.21.1", null);
    private readonly WorkspaceData data = new() { AgentLocalToolsEnabled = true };
    private readonly List<AgentApprovalRequest> requests = [];
    private static readonly AgentApprovalDecision Once = new(AgentApprovalOutcome.ApprovedOnce);
    private static readonly AgentApprovalDecision Deny = new(AgentApprovalOutcome.Denied);

    public void Dispose() => root.Delete(true);

    private SessionScopedApprovalGate Gate(Func<AgentApprovalRequest, AgentApprovalDecision> decide) =>
        new((request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(decide(request));
        }) { Mode = AgentApprovalMode.Full };

    private void WriteLog(string error)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "logs"));
        File.WriteAllText(Path.Combine(folder.FullName, "latest.log"), "ERROR " + error + "\nERROR accessToken=ignore-this");
    }

    [Fact]
    public void OnlyOptedInProfilesWithReadableCurrentInstanceOfferTools()
    {
        var gate = Gate(_ => Once);
        Assert.Null(AgentLocalTools.ForTurn(JsonSerializer.Deserialize<WorkspaceData>("{}")!, Game, gate, 1000));
        Assert.Null(AgentLocalTools.ForTurn(data, null, gate, 1000));
        Assert.Null(AgentLocalTools.ForTurn(data, Game with { ManagedId = Guid.NewGuid() }, gate, 1000));
        Assert.Null(AgentLocalTools.ForTurn(data, Game with { Problem = "broken" }, gate, 1000));
        data.AgentFiles = false;
        Assert.Null(AgentLocalTools.ForTurn(data, Game, gate, 1000));
        data.AgentFiles = true;
        data.AgentInspectionEnabled = false;
        Assert.Null(AgentLocalTools.ForTurn(data, Game, gate, 1000));
        data.AgentInspectionEnabled = true;
        data.AgentSkills = false;
        var options = new ChatOptions();
        using var client = AgentLocalTools.ForTurn(data, Game, gate, 1000)!.Connect(new Model(), options);
        Assert.Equal(["crash_analyze", "mod_inspect", "instance_inspect", "sys_info"], options.Tools!.Select(t => t.Name));
        Assert.Empty(requests);
    }

    [Fact]
    public async Task FullModeStillPromptsTwiceAndReturnsOnlyTheReviewedSnapshot()
    {
        WriteLog("first");
        var gate = Gate(request =>
        {
            if (request.Tier == AgentApprovalTier.Network) WriteLog("changed");
            return Once;
        });
        var model = new Model();
        var activity = await Run(model, gate);
        Assert.Equal([AgentApprovalTier.L0ReadOnly, AgentApprovalTier.Network], requests.Select(r => r.Tier));
        Assert.All(requests, r => Assert.True(r.ForcePrompt));
        Assert.Contains("first", model.Sent);
        Assert.Equal(requests[1].Detail, model.Sent);
        Assert.DoesNotContain("changed", model.Sent);
        Assert.DoesNotContain("ignore-this", model.Sent);
        Assert.DoesNotContain(root.FullName, model.Sent);
        Assert.Equal(AgentActionState.Completed, Assert.Single(activity.Steps).State);
        Assert.DoesNotContain("first", JsonSerializer.Serialize(activity.Steps));
        Assert.Equal("done", activity.TakeVisibleText());
    }

    [Fact]
    public void DiagnosticUsesSharedCrashDetectorAndNoRawEnvironment()
    {
        WriteLog("java.lang.OutOfMemoryError: Java heap space");
        var analysis = AgentInspection.Inspect(Game, InspectionKind.Errors);
        Assert.Contains("内存不足", analysis);
        Assert.DoesNotContain("ignore-this", analysis);
        Assert.DoesNotContain(root.FullName, analysis);
    }

    [Theory]
    [InlineData("accessToken:\n", "ERROR private-value")]
    [InlineData("Authorization: Bearer test\n", " ERROR private-value\n\tERROR second-private-value")]
    public void ClippedLogDoesNotRevealTheFirstCredentialValue(string header, string value)
    {
        var logs = root.CreateSubdirectory("logs");
        var tail = "\n" + value + "\nplain line\nERROR visible-test-entry\n";
        File.WriteAllText(Path.Combine(logs.FullName, "latest.log"),
            "prefix\n" + header.TrimEnd('\n') + tail.PadRight(128 * 1024, 'x'));
        var result = AgentInspection.Inspect(Game, InspectionKind.Errors);
        Assert.DoesNotContain("private-value", result);
        Assert.Contains("visible-test-entry", result);
    }

    [Fact]
    public async Task SystemInfoReadsHeapOnlyAfterApproval()
    {
        var model = new Model("sys_info");
        await Run(model, Gate(request =>
        {
            if (request.Tier == AgentApprovalTier.L0ReadOnly)
                data.Games[Game.Folder] = new GameSettings { Memory = 3456 };
            return Once;
        }));
        Assert.Contains("3456 MiB", model.Sent);
        Assert.Equal(requests[1].Detail, model.Sent);
    }

    [Fact]
    public void NewestCrashAfterTheFirstThousandEntriesIsStillSelected()
    {
        var reports = root.CreateSubdirectory("crash-reports");
        for (int i = 0; i <= 1000; i++)
            File.WriteAllText(Path.Combine(reports.FullName, $"crash-{i:D4}.txt"), "ERROR obsolete");
        var last = reports.EnumerateFiles("crash-*.txt").Last();
        File.WriteAllText(last.FullName, "ERROR selected latest");
        File.SetLastWriteTimeUtc(last.FullName, DateTime.UtcNow.AddMinutes(1));
        var evidence = AgentInspection.Inspect(Game, InspectionKind.Errors);
        Assert.Contains("selected latest", evidence);
        Assert.DoesNotContain("obsolete", evidence);
    }

    [Theory]
    [InlineData(AgentApprovalTier.L0ReadOnly)]
    [InlineData(AgentApprovalTier.Network)]
    public async Task DenialReturnsNoRawData(AgentApprovalTier denyAt)
    {
        WriteLog("private");
        var model = new Model();
        var activity = await Run(model, Gate(request => request.Tier == denyAt ? Deny : Once));
        Assert.Equal(denyAt == AgentApprovalTier.Network ? 2 : 1, requests.Count);
        Assert.DoesNotContain("private", model.Sent);
        Assert.Equal(AgentActionState.Denied, Assert.Single(activity.Steps).State);
    }

    [Fact]
    public async Task PreviewErrorDoesNotReturnFilePathOrProceedToSend()
    {
        WriteLog("private");
        using var locked = File.Open(Path.Combine(root.FullName, "logs", "latest.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var model = new Model();
        var activity = await Run(model, Gate(_ => Once));
        Assert.Single(requests);
        Assert.Equal("""{"ok":false}""", model.Sent);
        Assert.Equal(AgentActionState.Failed, Assert.Single(activity.Steps).State);
    }

    [Theory]
    [InlineData(AgentApprovalTier.L0ReadOnly)]
    [InlineData(AgentApprovalTier.Network)]
    public async Task CancelOrShutdownWhilePromptIsPendingNeverResumesProvider(AgentApprovalTier pending)
    {
        WriteLog("private");
        using var source = new CancellationTokenSource();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<AgentApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new SessionScopedApprovalGate((request, _) =>
        {
            if (request.Tier != pending) return Task.FromResult(Once);
            reached.SetResult();
            return response.Task;
        });
        var model = new Model();
        var run = Run(model, gate, source.Token);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        response.SetResult(Once);
        Assert.Equal(1, model.Calls);
        Assert.Null(model.Sent);
    }

    [Fact]
    public async Task OnlyBuiltInMarkdownCanBeRequestedAndReportsRespectRemainingContext()
    {
        var gate = Gate(_ => Once);
        var model = new Model("load_skill", "../custom/SKILL.md");
        await Run(model, gate);
        Assert.Empty(requests);
        Assert.Contains("denied", model.Sent);
        model = new Model("load_skill", "mc-performance-tuning");
        await Run(model, gate);
        Assert.Equal(2, requests.Count);
        Assert.Contains("Performance", model.Sent);
        Assert.DoesNotContain("<instructions>", model.Sent);
        requests.Clear();
        model = new Model("sys_info");
        await Run(model, gate, remaining: 3);
        Assert.Single(requests);
        Assert.Equal("""{"ok":false}""", model.Sent);
    }

    [Fact]
    public async Task UnexpectedArgumentsAndRepeatedCallsCannotExpandTheScopeOrRepeatApproval()
    {
        var gate = Gate(_ => Deny);
        var malformed = new Model("instance_inspect", "../unsafe");
        await Run(malformed, gate);
        Assert.Empty(requests);
        Assert.Contains("denied", malformed.Sent);
        var options = new ChatOptions();
        using var client = AgentLocalTools.ForTurn(data, Game, gate, 8192)!.Connect(new Model(), options);
        var functions = options.Tools!.OfType<AIFunction>().ToDictionary(tool => tool.Name);
        await functions["mod_inspect"].InvokeAsync();
        await functions["mod_inspect"].InvokeAsync();
        Assert.Single(requests);
        await functions["instance_inspect"].InvokeAsync();
        await functions["sys_info"].InvokeAsync();
        await functions["crash_analyze"].InvokeAsync();
        await functions["load_skill"].InvokeAsync(new AIFunctionArguments { ["name"] = "mc-crash-diagnosis" });
        Assert.Equal(4, requests.Count);
    }

    private async Task<AgentActionLog> Run(Model model, IAgentApprovalGate gate, CancellationToken ct = default,
        long remaining = 8000)
    {
        var options = new ChatOptions();
        using var client = AgentLocalTools.ForTurn(data, Game, gate, remaining)!.Connect(model, options);
        var activity = new AgentActionLog(new AgentChatMessageRecord());
        await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "fixture")], options, ct))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in update.Contents)
            {
                if (item is FunctionCallContent call) activity.Begin(call.CallId, call.Name, null, 0);
                if (item is FunctionResultContent result) activity.End(result.CallId, result.Result, result.Exception != null, 1);
                if (item is TextContent text) activity.Answer.Append(text.Text);
            }
        }
        activity.Finish(2);
        return activity;
    }

    private sealed class Model(string tool = "crash_analyze", string? skill = null) : IChatClient
    {
        public int Calls { get; private set; }
        public string? Sent { get; private set; }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (++Calls == 1)
            {
                var args = new Dictionary<string, object?>();
                if (skill != null) args.Add("name", skill);
                yield return new ChatResponseUpdate(ChatRole.Assistant, "checking");
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("id", tool, args)])
                    { FinishReason = ChatFinishReason.ToolCalls };
            }
            else
            {
                Sent = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result?.ToString();
                yield return new ChatResponseUpdate(ChatRole.Assistant, "done") { FinishReason = ChatFinishReason.Stop };
            }
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
