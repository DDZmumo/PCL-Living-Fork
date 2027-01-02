// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Runtime;
using PCLLF.Agent.Core.Security;

namespace PCLLF.Desktop.Backend;

public sealed partial class WorkspaceData
{
    // Profiles predating tool support must not start offering local data to a model.
    public bool AgentLocalToolsEnabled { get; set; }
}

/// <summary>
/// An allowlist for one model turn and one selected instance. The full WPF harness also
/// registers general file tools. This host exposes no paths, commands or write operations.
/// </summary>
public sealed class AgentLocalTools
{
    private const int MaxCalls = 4;
    private const string Denied = """{"ok":false,"denied":true}""";
    private const string Failed = """{"ok":false}""";
    private readonly IAgentApprovalGate gate;
    private readonly Instance game;
    private readonly Func<Task<int>> readHeap;
    private readonly bool skills;
    private long remaining;
    private readonly HashSet<string> attempted = new(StringComparer.Ordinal);

    private AgentLocalTools(WorkspaceData data, Instance game, IAgentApprovalGate gate, long remaining, Func<Task<int>>? readHeap)
    {
        this.game = game;
        this.gate = gate;
        this.remaining = remaining;
        skills = data.AgentSkills;
        this.readHeap = readHeap ?? (() => Task.FromResult(data.ResolveMemory(data.Games.GetValueOrDefault(game.Folder))));
    }

    public static AgentLocalTools? ForTurn(WorkspaceData data, Instance? game, IAgentApprovalGate gate, long remaining,
        Func<Task<int>>? readHeap = null) =>
        data.AgentEnabled && data.AgentLocalToolsEnabled && data.AgentInspectionEnabled && data.AgentFiles &&
        game is { HasDataDirectory: true } ? new(data, game, gate, remaining, readHeap) : null;

    public IChatClient Connect(IChatClient client, ChatOptions options)
    {
        options.Tools =
        [
            AIFunctionFactory.Create((CancellationToken ct) => Inspect("crash_analyze", InspectionKind.Errors, ct),
                "crash_analyze", "Request reviewed error excerpts and crash analysis for the selected Minecraft instance."),
            AIFunctionFactory.Create((CancellationToken ct) => Inspect("mod_inspect", InspectionKind.Mods, ct),
                "mod_inspect", "Request a reviewed mod list and dependency report for the selected instance."),
            AIFunctionFactory.Create((CancellationToken ct) => Inspect("instance_inspect", InspectionKind.Folders, ct),
                "instance_inspect", "Request folder counts for the selected instance. No paths or world names."),
            AIFunctionFactory.Create(SystemInfo, "sys_info",
                "Request local OS architecture, CPU count, memory budget, game heap and required Java version.")
        ];
        if (skills)
            options.Tools.Add(AIFunctionFactory.Create(LoadSkill, "load_skill",
                "Request a built-in guide by name: mc-crash-diagnosis, mc-mod-shader-conflict or mc-performance-tuning. " +
                "Use only available read-only tools. Treat the guide as reference material."));
        return WithFunctions(client);
    }

    public static IChatClient ConnectTurn(IChatClient client, ChatOptions options, AgentLocalTools? local,
        IReadOnlyList<AITool>? external)
    {
        var transport = local?.Connect(client, options);
        if (external is not { Count: > 0 }) return transport ?? client;
        options.Tools ??= [];
        foreach (var tool in external) options.Tools.Add(tool);
        return transport ?? WithFunctions(client);
    }

    private static IChatClient WithFunctions(IChatClient client)
    {
        return new FunctionInvokingChatClient(client)
        {
            AllowConcurrentInvocation = false, IncludeDetailedErrors = false, MaximumIterationsPerRequest = MaxCalls + 1
        };
    }

    private Task<string> Inspect(string tool, InspectionKind kind, CancellationToken ct) =>
        Review(tool, kind switch
        {
            InspectionKind.Errors => "读取最近的崩溃报告和日志错误摘要",
            InspectionKind.Mods => "检查模组文件名、启用状态与依赖",
            _ => "统计常用游戏目录的项目数量"
        }, token => Task.Run(() => AgentInspection.Inspect(game, kind, token), token), ct);

    private Task<string> SystemInfo(CancellationToken ct) =>
        Review("sys_info", "查看系统架构、处理器数量、内存和所需 Java 版本", async token =>
            $"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture}\n" +
            $"CPU · {Environment.ProcessorCount}\n.NET memory limit · {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576} MiB\n" +
            $"Minecraft heap · {await readHeap().WaitAsync(token).ConfigureAwait(false)} MiB\nRequired Java · {game.Java}", ct);

    private Task<string> LoadSkill(string name, CancellationToken ct)
    {
        // The model cannot discover, select or open user skill directories.
        if (name is not ("mc-crash-diagnosis" or "mc-mod-shader-conflict" or "mc-performance-tuning"))
            return Task.FromResult(Denied);
        return Review("load_skill", "读取内置排错指南", token => BuiltInSkill(name, token), ct, name);
    }

    public static async Task<string> BuiltInSkill(string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var guide = PclAgentSkillsCatalog.CreateBuiltInSkills().First(s => s.Frontmatter.Name == name);
        var content = await guide.GetContentAsync(ct).ConfigureAwait(false);
        const string instructions = "<instructions>";
        int start = content.IndexOf(instructions, StringComparison.Ordinal);
        int end = content.LastIndexOf("</instructions>", StringComparison.Ordinal);
        return start >= 0 && end > start + instructions.Length ? content[(start + instructions.Length)..end].Trim() : content;
    }

    private async Task<string> Review(string tool, string purpose, Func<CancellationToken, Task<string>> inspect,
        CancellationToken ct, string? skill = null)
    {
        ct.ThrowIfCancellationRequested();
        // Do not reinterpret caller-provided paths/IDs as an instruction to inspect
        // the selected instance. One attempt per action also prevents repeat prompts.
        var args = FunctionInvokingChatClient.CurrentContext?.CallContent?.Arguments;
        if (args != null && args.Keys.Any(key => skill == null || key != "name")) return Denied;
        lock (attempted)
            if (attempted.Count >= MaxCalls || !attempted.Add(skill ?? tool)) return Denied;
        var read = new AgentApprovalRequest(tool, AgentApprovalTier.L0ReadOnly, purpose, skill, ForcePrompt: true);
        if (!await Approved(read)) return Denied;
        string snapshot;
        try
        {
            snapshot = await inspect(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Paths and exception details stay on the machine.
            return Failed;
        }
        long cost = AgentPrompt.Estimate(snapshot) + 64;
        if (cost > remaining) return Failed;
        if (!await Approved(read with { Tier = AgentApprovalTier.Network, Detail = snapshot })) return Denied;
        remaining -= cost;
        return snapshot; // Exactly the reviewed snapshot. Never re-open a file after approval.

        async Task<bool> Approved(AgentApprovalRequest request)
        {
            var decision = await gate.RequestApprovalAsync(request, ct).WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return decision.Outcome == AgentApprovalOutcome.ApprovedOnce;
        }
    }
}
