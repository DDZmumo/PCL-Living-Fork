// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

/// <summary>
/// Windows/system control toolchain: bounded shell execution (HeadTailTextBuffer + timeout + env sanitizer + Job Object hook),
/// process management, hardware/Java diagnostics, Explorer reveal, and clipboard access.
/// </summary>
public sealed class SystemControlTools
{
    private const int DefaultShellTimeoutSeconds = 30;
    private const int MaxShellTimeoutSeconds = 300;
    private const int DefaultMaxOutputChars = 16_384;

    private static readonly string[] SensitiveEnvTokens =
    [
        "API_KEY", "APIKEY", "TOKEN", "SECRET", "PASSWORD", "PASSWD", "CREDENTIAL",
        "AUTH", "PRIVATE_KEY", "COOKIE", "SESSION_KEY", "PCL_MS_CLIENT_ID", "PCL_CURSEFORGE_API_KEY",
        "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY"
    ];

    private readonly AgentWorkspaceGuard _guard;
    private readonly IAgentApprovalGate _approvalGate;
    private readonly ISystemPlatformBridge? _platform;
    private readonly int _currentProcessId;

    public SystemControlTools(
        AgentWorkspaceGuard guard,
        IAgentApprovalGate approvalGate,
        ISystemPlatformBridge? platform = null)
    {
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
        _platform = platform;
        _currentProcessId = Environment.ProcessId;
    }

    public IReadOnlyList<AITool> CreateTools()
    {
        var tools = new List<AITool>
        {
            AIFunctionFactory.Create(ExecuteShellAsync, "shell_exec", "Run a shell command (PowerShell or cmd) with L2 user approval, bounded head/tail output, timeout, and sanitized environment variables."),
            AIFunctionFactory.Create(ListProcesses, "process_list", "List running processes optionally filtered by name (e.g. 'java', 'javaw', 'minecraft')."),
            AIFunctionFactory.Create(KillProcessAsync, "process_kill", "Terminate a process by PID after explicit L2 user approval (cannot kill the host launcher itself)."),
            AIFunctionFactory.Create(GetSystemInfoAsync, "sys_info", "Inspect OS, CPU, memory, discovered Java runtimes, and proxy/network summary.")
        };

        if (_platform is not null)
        {
            tools.Add(AIFunctionFactory.Create(OpenPathInExplorerAsync, "sys_open_path", "Reveal a workspace file or directory in Windows File Explorer."));
            tools.Add(AIFunctionFactory.Create(ReadClipboardAsync, "clipboard_read", "Read current system clipboard text after L2 approval."));
            tools.Add(AIFunctionFactory.Create(WriteClipboardAsync, "clipboard_write", "Write text to the system clipboard after L1 approval."));
        }

        return tools;
    }

    public async Task<string> ExecuteShellAsync(
        [Description("Command string to run.")] string command,
        [Description("Optional working directory. Defaults to current PCLLF workspace directory.")] string? workingDirectory = null,
        [Description("Shell kind on Windows: 'powershell' (default) or 'cmd'.")] string shell = "powershell",
        [Description("Timeout in seconds (1-300, default 30).")] int timeoutSeconds = DefaultShellTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return JsonError("Command must be non-empty.");
        }

        string targetDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? _guard.GetSnapshot().DefaultWorkingDirectory
            : workingDirectory;

        WorkspacePathResolution resolved = _guard.Resolve(targetDir);
        string cwd = !string.IsNullOrEmpty(resolved.ResolvedPhysicalPath)
            ? resolved.ResolvedPhysicalPath
            : targetDir;

        if (!Directory.Exists(cwd))
        {
            return JsonError($"Working directory does not exist: {cwd}");
        }

        string scopeNotice = resolved.IsInsideWorkspace
            ? $"Inside workspace root '{resolved.MatchedRoot?.Name}'"
            : "OUTSIDE registered PCLLF workspace roots";

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "shell_exec",
                AgentApprovalTier.L2HighRisk,
                $"Run {shell} command ({scopeNotice})",
                $"CWD: {cwd}\nShell: {shell}\nCommand:\n{command}"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Shell command denied by user.");
        }

        int clampedTimeout = Math.Clamp(timeoutSeconds, 1, MaxShellTimeoutSeconds);
        (string fileName, string[] argList) = BuildShellCommand(shell, command);

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = utf8NoBom,
            StandardErrorEncoding = utf8NoBom
        };

        foreach (string arg in argList)
        {
            psi.ArgumentList.Add(arg);
        }

        ApplySanitizedEnvironment(psi);

        var stdout = new HeadTailTextBuffer(DefaultMaxOutputChars);
        var stderr = new HeadTailTextBuffer(DefaultMaxOutputChars / 2);

        using var proc = new Process { StartInfo = psi };
        var sw = Stopwatch.StartNew();
        bool timedOut = false;

        try
        {
            if (!proc.Start())
            {
                return JsonError($"Failed to start shell process '{fileName}'.");
            }

            _platform?.TrackChildProcess(proc);

            Task outTask = DrainReaderAsync(proc.StandardOutput, stdout, cancellationToken);
            Task errTask = DrainReaderAsync(proc.StandardError, stderr, cancellationToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(clampedTimeout));

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
                TryKillTree(proc);
            }
            catch (OperationCanceledException)
            {
                TryKillTree(proc);
                throw;
            }

            await Task.WhenAll(IgnoreCancelAsync(outTask), IgnoreCancelAsync(errTask)).ConfigureAwait(false);
            sw.Stop();

            return AgentJson.Serialize(new
            {
                ok = !timedOut && proc.ExitCode == 0,
                exitCode = timedOut ? -1 : proc.ExitCode,
                timedOut,
                elapsedMs = sw.ElapsedMilliseconds,
                workingDirectory = cwd,
                stdoutTruncated = stdout.IsTruncated,
                stderrTruncated = stderr.IsTruncated,
                stdout = new PCLCS.LogExportBackend.LineSanitizer().Clean(stdout.ToString()),
                stderr = new PCLCS.LogExportBackend.LineSanitizer().Clean(stderr.ToString())
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            TryKillTree(proc);
            return JsonError($"Shell execution failed: {ex.Message}");
        }
    }

    public string ListProcesses(
        [Description("Optional case-insensitive process name filter (e.g. 'java').")] string? nameFilter = null,
        [Description("Maximum processes to return (1-100).")] int maxResults = 50)
    {
        int cap = Math.Clamp(maxResults, 1, 100);
        Process[] all = Process.GetProcesses();
        var items = new List<object>();

        try
        {
            foreach (Process p in all.OrderByDescending(SafeWorkingSet))
            {
                if (!string.IsNullOrWhiteSpace(nameFilter)
                    && !p.ProcessName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (items.Count >= cap) break;

                items.Add(new
                {
                    pid = p.Id,
                    name = p.ProcessName,
                    memoryMb = Math.Round(SafeWorkingSet(p) / (1024.0 * 1024.0), 1),
                    isHostLauncher = p.Id == _currentProcessId
                });
            }
        }
        finally
        {
            foreach (Process p in all) p.Dispose();
        }

        return AgentJson.Serialize(new { ok = true, count = items.Count, processes = items });
    }

    public async Task<string> KillProcessAsync(
        [Description("Numeric Process ID (PID) to terminate.")] int pid,
        [Description("Reason for terminating this process.")] string reason,
        CancellationToken cancellationToken = default)
    {
        if (pid <= 0 || pid == _currentProcessId)
        {
            return JsonError("Cannot terminate invalid PID or the running PCLLF host launcher process.");
        }

        string procName;
        try
        {
            using Process probe = Process.GetProcessById(pid);
            procName = probe.ProcessName;
        }
        catch (Exception ex)
        {
            return JsonError($"Process {pid} not found or inaccessible: {ex.Message}");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "process_kill",
                AgentApprovalTier.L2HighRisk,
                $"Terminate process '{procName}' (PID {pid}): {reason}",
                $"PID: {pid}\nProcess: {procName}"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Process kill denied.");
        }

        try
        {
            using Process target = Process.GetProcessById(pid);
            target.Kill(entireProcessTree: true);
            return AgentJson.Serialize(new { ok = true, pid, processName = procName });
        }
        catch (Exception ex)
        {
            return JsonError($"Failed to terminate PID {pid}: {ex.Message}");
        }
    }

    public async Task<string> GetSystemInfoAsync(CancellationToken cancellationToken = default)
    {
        if (_platform is not null)
        {
            SystemHardwareSnapshot snap = await _platform.GetSystemInfoAsync(cancellationToken).ConfigureAwait(false);
            return AgentJson.Serialize(new { ok = true, system = snap });
        }

        GCMemoryInfo gcMem = GC.GetGCMemoryInfo();
        return AgentJson.Serialize(new
        {
            ok = true,
            system = new SystemHardwareSnapshot(
                RuntimeInformation.OSDescription,
                RuntimeInformation.OSArchitecture.ToString(),
                Environment.ProcessorCount,
                gcMem.TotalAvailableMemoryBytes / (1024 * 1024),
                null,
                Array.Empty<string>(),
                null)
        });
    }

    public async Task<string> OpenPathInExplorerAsync(
        [Description("File or directory inside workspace to reveal in Explorer.")] string path,
        CancellationToken cancellationToken = default)
    {
        if (_platform is null) return JsonError("Platform bridge is not attached.");
        WorkspacePathResolution resolved = _guard.Resolve(path);
        if (!resolved.IsInsideWorkspace)
        {
            return JsonError(resolved.DenialReason ?? "Path outside workspace.");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest("sys_open_path", AgentApprovalTier.L1ScopedWrite, $"Open in Explorer: {resolved.ResolvedPhysicalPath}", ScopeKey: "sys:explorer"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved) return JsonError(decision.Reason ?? "Denied.");

        bool opened = await _platform.OpenPathInExplorerAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = opened, path = resolved.ResolvedPhysicalPath });
    }

    public async Task<string> ReadClipboardAsync(CancellationToken cancellationToken = default)
    {
        if (_platform is null) return JsonError("Platform bridge is not attached.");
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest("clipboard_read", AgentApprovalTier.L2HighRisk, "Read current system clipboard text"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved) return JsonError(decision.Reason ?? "Denied.");

        string? text = await _platform.ReadClipboardTextAsync(cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, text = text ?? string.Empty });
    }

    public async Task<string> WriteClipboardAsync(
        [Description("Text to copy to system clipboard.")] string text,
        CancellationToken cancellationToken = default)
    {
        if (_platform is null) return JsonError("Platform bridge is not attached.");
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest("clipboard_write", AgentApprovalTier.L1ScopedWrite, "Write text to system clipboard", text.Length > 200 ? text[..200] + "..." : text, ScopeKey: "sys:clipboard"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved) return JsonError(decision.Reason ?? "Denied.");

        await _platform.WriteClipboardTextAsync(text ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = true, length = (text ?? string.Empty).Length });
    }

    /// <summary>
    /// Filters sensitive credential/API-key environment variables before spawning child shell processes.
    /// </summary>
    public static bool IsSensitiveEnvironmentVariable(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string upper = name.ToUpperInvariant();
        foreach (string token in SensitiveEnvTokens)
        {
            if (upper.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void ApplySanitizedEnvironment(ProcessStartInfo psi)
    {
        psi.Environment.Clear();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || entry.Value is not string value) continue;
            if (IsSensitiveEnvironmentVariable(key)) continue;
            psi.Environment[key] = value;
        }
    }

    private static (string FileName, string[] Args) BuildShellCommand(string shell, string command)
    {
        if (OperatingSystem.IsWindows())
        {
            if (shell.Equals("cmd", StringComparison.OrdinalIgnoreCase))
            {
                return ("cmd.exe", ["/d", "/c", command]);
            }

            string wrapped = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " + command;
            return ("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", wrapped]);
        }

        return ("/bin/sh", ["-c", command]);
    }

    private static async Task DrainReaderAsync(StreamReader reader, HeadTailTextBuffer buffer, CancellationToken ct)
    {
        char[] chunk = new char[2048];
        while (true)
        {
            int read = await reader.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;
            buffer.Append(chunk.AsSpan(0, read));
        }
    }

    private static async Task IgnoreCancelAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    private static void TryKillTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch { }
    }

    private static long SafeWorkingSet(Process p)
    {
        try { return p.WorkingSet64; }
        catch { return 0; }
    }

    private static string JsonError(string message) =>
        AgentJson.Serialize(new { ok = false, error = message });
}
