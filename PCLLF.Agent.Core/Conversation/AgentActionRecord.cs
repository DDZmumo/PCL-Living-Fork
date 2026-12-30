// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Conversation;

public enum AgentActionState { Unknown, Running, Approval, Completed, Failed, Denied, Interrupted }

/// <summary>Visible assistant commentary and display metadata only. Never persist tool payloads.</summary>
public sealed class AgentActionRecord
{
    public string Progress { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Target { get; set; } = "";
    public string Summary { get; set; } = "";
    public AgentActionState State { get; set; }
    public long DurationMs { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public long Started { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Pending => State is AgentActionState.Running or AgentActionState.Approval;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => Tool switch {
        "workspace_roots" => "查看工作区", "fs_list" => "浏览目录", "fs_glob" => "查找文件",
        "fs_read" => "读取文件", "fs_grep" => "搜索文件内容", "fs_edit" => "编辑文件",
        "fs_write" => "写入文件", "fs_delete" => "删除文件", "settings_search" => "查找启动器设置",
        "settings_get" => "读取设置", "settings_patch" => "修改设置", "settings_undo" => "撤销设置修改",
        "instance_list" => "查看实例列表", "instance_inspect" => "检查实例目录", "mod_inspect" => "检查模组",
        "mod_toggle" => "切换模组状态", "crash_analyze" => "分析崩溃日志", "restore_point_list" => "查看还原点",
        "restore_point_create" => "创建还原点", "mc_resource_search" => "搜索游戏资源",
        "world_find_structure" => "查找附近结构", "world_open_preview" => "打开种子探索器",
        "web_search" => "搜索网页", "web_fetch" => "读取网页", "shell_exec" => "运行命令",
        "sys_open_path" => "打开文件位置", "sys_info" => "查看系统信息", "process_list" => "查看进程",
        "process_kill" => "结束进程", "clipboard_read" => "读取剪贴板", "clipboard_write" => "写入剪贴板",
        "account_list" => "查看账号", "account_switch" => "切换账号", "account_offline_manage" => "管理离线角色",
        "account_ms_signin" => "登录微软账号", "account_ms_signout" => "退出微软账号",
        "account_credential_reset" => "清除账号凭据", "skin_site_manage" => "管理皮肤站",
        "load_skill" => "加载技能", "read_skill_resource" => "读取技能资料", "run_skill_script" => "运行技能脚本",
        _ when Tool.StartsWith("mcp_", StringComparison.Ordinal) => "调用外部 MCP",
        _ => "调用工具"
    };

    internal static string SafeTarget(string tool, object? argument)
    {
        if (argument is not string && argument is not JsonElement { ValueKind: JsonValueKind.String }) return "";
        string text = argument.ToString() ?? "";
        if (text.Length is 0 or > 1024 || text.Any(char.IsControl)) return "";
        if (tool == "web_fetch" && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            return uri.Host;
        if (tool == "load_skill")
            return text.Length <= 64 ? text : "";
        if (!tool.StartsWith("fs_", StringComparison.Ordinal) || AgentWorkspaceGuard.IsSensitivePath(text)) return "";
        var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(text));
        return leaf.Length <= 64 && leaf.IndexOfAny(Path.GetInvalidFileNameChars()) == -1 ? leaf : "";
    }

    internal void Complete(object? result, bool failed)
    {
        if (State == AgentActionState.Denied) return;
        State = failed ? AgentActionState.Failed : AgentActionState.Completed;
        if (failed || result is null) return;
        // Tools return JSON, sometimes wrapped as a JSON string by the provider.
        try {
            if (result is JsonElement { ValueKind: JsonValueKind.Object } obj) { ReadSummary(obj); return; }
            string? text = result is JsonElement { ValueKind: JsonValueKind.String } value ? value.GetString() : result as string;
            if (text is null || text.Length > 1_000_000 || !text.AsSpan().TrimStart().StartsWith("{")) return;
            using var doc = JsonDocument.Parse(text);
            ReadSummary(doc.RootElement);
        } catch (System.Text.Json.JsonException) { State = AgentActionState.Unknown; }
    }

    private void ReadSummary(JsonElement data)
    {
        if (data.TryGetProperty("denied", out var denied) && denied.ValueKind == JsonValueKind.True) {
            State = AgentActionState.Denied;
            return;
        }
        if ((data.TryGetProperty("ok", out var ok) || data.TryGetProperty("Success", out ok) ||
             data.TryGetProperty("success", out ok)) && ok.ValueKind == JsonValueKind.False) {
            State = AgentActionState.Failed;
            return;
        }
        foreach (var key in new[] { "totalMods", "totalEntries", "emittedLines", "restoredCount", "count" }) {
            if (!data.TryGetProperty(key, out var number) || number.ValueKind != JsonValueKind.Number ||
                !number.TryGetInt32(out int n) || n < 0) continue;
            Summary = key switch { "totalMods" => $"{n} 个模组", "emittedLines" => $"{n} 行", _ => $"{n} 项" };
            break;
        }
    }
}

public sealed class AgentActionLog(AgentChatMessageRecord message)
{
    private readonly Dictionary<string, AgentActionRecord> _pending = new(StringComparer.Ordinal);
    // Only text after the last call belongs to the final answer. Consecutive calls share a heading.
    public StringBuilder Answer { get; } = new();
    public List<AgentActionRecord> Steps => message.Actions;

    // Some compatible endpoints put a leading draft in ordinary text chunks. Only
    // inspect the assembled prefix, so split tags work and code examples stay intact.
    public string TakeVisibleText()
    {
        string text = PeekVisibleText();
        Answer.Clear();
        return text;
    }

    /// <summary>The visible part of the text so far, without consuming it (live display while streaming).</summary>
    public string PeekVisibleText()
    {
        string text = Answer.ToString();
        var rest = text.AsSpan().TrimStart();
        int originalLength = rest.Length;
        while (!rest.IsEmpty && rest[0] == '<') {
            string? close = rest.StartsWith("<think>", StringComparison.OrdinalIgnoreCase) ? "</think>" :
                rest.StartsWith("<analysis>", StringComparison.OrdinalIgnoreCase) ? "</analysis>" :
                rest.StartsWith("<draft>", StringComparison.OrdinalIgnoreCase) ? "</draft>" : null;
            if (close is null) break;
            int end = rest.IndexOf(close, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return "";
            rest = rest[(end + close.Length)..].TrimStart();
        }
        return rest.Length == originalLength ? text : rest.ToString();
    }

    public void Begin(string id, string tool, object? target, long now)
    {
        if (string.IsNullOrEmpty(id) || _pending.ContainsKey(id)) return;
        var step = new AgentActionRecord { Tool = tool, Progress = TakeVisibleText().Trim(), Started = now, State = AgentActionState.Running,
            Target = AgentActionRecord.SafeTarget(tool, target) };
        _pending.Add(id, step);
        Steps.Add(step);
        // Titles are fixed local labels. Never log arguments, paths, or tool output.
        MeloongCore.Logger.Info($"LivingAgent 开始操作：{step.Title}");
    }

    public AgentActionRecord? AwaitApproval(string? id, string tool)
    {
        var step = id is null ? _pending.Values.FirstOrDefault(s => s.Tool == tool && s.State == AgentActionState.Running)
            : _pending.GetValueOrDefault(id);
        if (step is not null) step.State = AgentActionState.Approval;
        return step;
    }

    public void End(string id, object? result, bool failed, long now)
    {
        if (!_pending.Remove(id, out var step)) return;
        step.DurationMs = Math.Max(0, now - step.Started);
        step.Complete(result, failed);
        MeloongCore.Logger.Info($"LivingAgent 结束操作：{step.Title}，{step.State}，{step.DurationMs} ms");
    }

    public void Finish(long now)
    {
        message.ElapsedMs = now;
        foreach (var step in _pending.Values) {
            step.DurationMs = Math.Max(0, now - step.Started);
            if (step.Pending) step.State = AgentActionState.Interrupted;
        }
        _pending.Clear();
    }
}
