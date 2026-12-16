// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;
using PCLLF.Agent.Core.Security;
using PCLLF.Agent.Core.Workspace;

namespace PCLLF.Agent.Core.Tools;

/// <summary>
/// Multi-root workspace file &amp; diff tools enforcing AgentWorkspaceGuard, instance lock checks,
/// and automatic EnvironmentHistory restore points prior to mutating game instance files.
/// </summary>
public sealed class WorkspaceFileTools
{
    private const int DefaultMaxReadLines = 250;
    private const int MaxReadChars = 32_768;
    private const int MaxGlobResults = 200;
    private const int MaxGrepMatches = 120;
    private const long MaxGrepFileBytes = 2 * 1024 * 1024;

    private readonly AgentWorkspaceGuard _guard;
    private readonly ILauncherWorkspaceBridge _workspaceBridge;
    private readonly IAgentApprovalGate _approvalGate;

    public WorkspaceFileTools(
        AgentWorkspaceGuard guard,
        ILauncherWorkspaceBridge workspaceBridge,
        IAgentApprovalGate approvalGate)
    {
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _workspaceBridge = workspaceBridge ?? throw new ArgumentNullException(nameof(workspaceBridge));
        _approvalGate = approvalGate ?? throw new ArgumentNullException(nameof(approvalGate));
    }

    public IReadOnlyList<AITool> CreateTools() =>
    [
        AIFunctionFactory.Create(GetWorkspaceRoots, "workspace_roots", "List all registered PCLLF workspace roots (PCL directory, registered game directories, active folder and active instance)."),
        AIFunctionFactory.Create(ListDirectory, "fs_list", "List files and subdirectories in a directory inside the PCLLF workspace."),
        AIFunctionFactory.Create(GlobFiles, "fs_glob", "Find files matching a wildcard pattern (e.g. '*.toml', '*.json', '*.log') inside a workspace directory, skipping assets/libraries/region binaries by default."),
        AIFunctionFactory.Create(ReadFile, "fs_read", "Read a UTF-8 text file with 1-based line numbers and bounded truncation. Ideal for reading Minecraft config/, options.txt, kubejs/, and logs/."),
        AIFunctionFactory.Create(GrepFiles, "fs_grep", "Search text or regex across files in a workspace directory (e.g. config/ or logs/)."),
        AIFunctionFactory.Create(EditFileAsync, "fs_edit", "Replace an exact unique text snippet in a workspace file, returning a unified diff preview. Automatically creates a restore point when modifying a game instance."),
        AIFunctionFactory.Create(WriteFileAsync, "fs_write", "Create or overwrite a text file inside the workspace. Automatically creates a restore point when modifying a game instance."),
        AIFunctionFactory.Create(DeleteFileAsync, "fs_delete", "Delete a file inside the workspace after approval. Automatically creates a restore point when deleting inside a game instance.")
    ];

    public string GetWorkspaceRoots()
    {
        AgentWorkspaceSnapshot snapshot = _guard.GetSnapshot();
        return AgentJson.Serialize(new
        {
            launcherBaseDirectory = snapshot.LauncherBaseDirectory,
            selectedGameDirectory = snapshot.SelectedGameDirectory,
            activeInstanceDirectory = snapshot.ActiveInstanceDirectory,
            activeInstanceName = snapshot.ActiveInstanceName,
            defaultWorkingDirectory = snapshot.DefaultWorkingDirectory,
            roots = snapshot.Roots.Select(r => new { r.Name, r.Path, kind = r.Kind.ToString() })
        });
    }

    public string ListDirectory(
        [Description("Directory path (relative to default workspace cwd or absolute). Omit for default cwd.")] string? path = null,
        [Description("Maximum entries to return (1-200).")] int maxEntries = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string target = string.IsNullOrWhiteSpace(path) ? _guard.GetSnapshot().DefaultWorkingDirectory : path;
        WorkspacePathResolution resolved = _guard.Resolve(target);
        if (!resolved.IsInsideWorkspace)
        {
            return JsonError(resolved.DenialReason ?? "Path outside workspace.");
        }

        if (!Directory.Exists(resolved.ResolvedPhysicalPath))
        {
            return JsonError($"Directory not found: {resolved.ResolvedPhysicalPath}");
        }

        int cap = Math.Clamp(maxEntries, 1, 200);
        var entries = new List<object>();
        int total = 0;

        var first = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in Directory.EnumerateFileSystemEntries(resolved.ResolvedPhysicalPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SkipEntry(entry)) continue;
            total++;
            first.Add(entry);
            if (first.Count > cap) first.Remove(first.Max!);
        }
        foreach (string entry in first)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isDir = Directory.Exists(entry);
            long? size = isDir ? null : TryGetFileLength(entry);
            entries.Add(new
            {
                name = Path.GetFileName(entry),
                kind = isDir ? "dir" : "file",
                sizeBytes = size
            });
        }

        return AgentJson.Serialize(new
        {
            directory = resolved.ResolvedPhysicalPath,
            root = resolved.MatchedRoot?.Name,
            totalEntries = total,
            truncated = total > cap,
            entries
        });
    }

    public string GlobFiles(
        [Description("Wildcard file pattern, e.g. '*.toml', '*.json5', '*crash*.txt'.")] string pattern,
        [Description("Starting directory inside workspace. Defaults to current working directory.")] string? directory = null,
        [Description("Include normally ignored large directories like assets/libraries/region.")] bool includeIgnored = false,
        [Description("Maximum number of matches (1-200).")] int maxResults = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return JsonError("Pattern must be non-empty.");
        }

        string startDir = string.IsNullOrWhiteSpace(directory) ? _guard.GetSnapshot().DefaultWorkingDirectory : directory;
        WorkspacePathResolution resolved = _guard.Resolve(startDir);
        if (!resolved.IsInsideWorkspace)
        {
            return JsonError(resolved.DenialReason ?? "Directory outside workspace.");
        }

        if (!Directory.Exists(resolved.ResolvedPhysicalPath))
        {
            return JsonError($"Directory not found: {resolved.ResolvedPhysicalPath}");
        }

        int cap = Math.Clamp(maxResults, 1, MaxGlobResults);
        Regex matcher = WildcardToRegex(pattern.Trim());
        var matches = new List<string>();
        bool truncated = false;

        foreach (string file in EnumerateWorkspaceFiles(resolved.ResolvedPhysicalPath, includeIgnored, cancellationToken))
        {
            string rel = Path.GetRelativePath(resolved.ResolvedPhysicalPath, file);
            if (matcher.IsMatch(Path.GetFileName(file)) || matcher.IsMatch(rel.Replace('\\', '/')))
            {
                if (matches.Count >= cap)
                {
                    truncated = true;
                    break;
                }

                matches.Add(file);
            }
        }

        return AgentJson.Serialize(new
        {
            directory = resolved.ResolvedPhysicalPath,
            pattern,
            count = matches.Count,
            truncated,
            files = matches
        });
    }

    public string ReadFile(
        [Description("Path to the text file inside the PCLLF workspace.")] string path,
        [Description("1-based start line (default 1).")] int startLine = 1,
        [Description("Maximum lines to read (1-600, default 250).")] int maxLines = DefaultMaxReadLines,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WorkspacePathResolution resolved = _guard.Resolve(path);
        if (!resolved.IsInsideWorkspace)
        {
            return JsonError(resolved.DenialReason ?? "Path outside workspace.");
        }

        if (!File.Exists(resolved.ResolvedPhysicalPath))
        {
            return JsonError($"File not found: {resolved.ResolvedPhysicalPath}");
        }

        int safeStart = Math.Max(1, startLine);
        int safeCount = Math.Clamp(maxLines, 1, 600);

        var sb = new StringBuilder();
        int currentLine = 0;
        int emittedLines = 0;
        bool truncatedByChars = false;
        bool hasMoreLines = false;

        var sanitizer = new PCLCS.LogExportBackend.LineSanitizer();
        using var reader = new StreamReader(resolved.ResolvedPhysicalPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            currentLine++;
            line = sanitizer.Clean(line);
            if (currentLine < safeStart) continue;

            if (emittedLines >= safeCount)
            {
                hasMoreLines = true;
                break;
            }

            string formatted = $"{currentLine}: {line}\n";
            if (sb.Length + formatted.Length > MaxReadChars)
            {
                truncatedByChars = true;
                hasMoreLines = true;
                break;
            }

            sb.Append(formatted);
            emittedLines++;
        }

        return AgentJson.Serialize(new
        {
            path = resolved.ResolvedPhysicalPath,
            startLine = safeStart,
            endLine = emittedLines == 0 ? safeStart - 1 : safeStart + emittedLines - 1,
            emittedLines,
            hasMoreLines,
            truncatedByChars,
            content = sb.ToString()
        });
    }

    public string GrepFiles(
        [Description("Plain text or regular expression pattern to search for.")] string pattern,
        [Description("Directory or file inside workspace. Defaults to current working directory.")] string? path = null,
        [Description("Treat pattern as regex (default false = literal case-insensitive substring).")] bool isRegex = false,
        [Description("Optional file wildcard filter, e.g. '*.toml' or '*.log'.")] string? fileFilter = null,
        [Description("Maximum matches to return (1-120).")] int maxMatches = 60,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return JsonError("Search pattern must be non-empty.");
        }

        string target = string.IsNullOrWhiteSpace(path) ? _guard.GetSnapshot().DefaultWorkingDirectory : path;
        WorkspacePathResolution resolved = _guard.Resolve(target);
        if (!resolved.IsInsideWorkspace)
        {
            return JsonError(resolved.DenialReason ?? "Path outside workspace.");
        }

        Regex? regex = null;
        if (isRegex)
        {
            try
            {
                regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                return JsonError($"Invalid regex: {ex.Message}");
            }
        }

        Regex? fileMatcher = string.IsNullOrWhiteSpace(fileFilter) ? null : WildcardToRegex(fileFilter.Trim());
        int cap = Math.Clamp(maxMatches, 1, MaxGrepMatches);
        var matches = new List<object>();
        bool truncated = false;

        IEnumerable<string> files = File.Exists(resolved.ResolvedPhysicalPath)
            ? [resolved.ResolvedPhysicalPath]
            : Directory.Exists(resolved.ResolvedPhysicalPath)
                ? EnumerateWorkspaceFiles(resolved.ResolvedPhysicalPath, includeIgnored: false, cancellationToken)
                : Array.Empty<string>();

        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fileMatcher is not null && !fileMatcher.IsMatch(Path.GetFileName(file))) continue;
            if (IsLikelyBinaryExtension(file)) continue;
            long? len = TryGetFileLength(file);
            if (len is null || len > MaxGrepFileBytes) continue;

            try
            {
                int lineNo = 0;
                var sanitizer = new PCLCS.LogExportBackend.LineSanitizer();
                foreach (string raw in File.ReadLines(file))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string line = sanitizer.Clean(raw);
                    lineNo++;
                    bool hit = regex is not null
                        ? regex.IsMatch(line)
                        : line.Contains(pattern, StringComparison.OrdinalIgnoreCase);

                    if (!hit) continue;

                    if (matches.Count >= cap)
                    {
                        truncated = true;
                        break;
                    }

                    string preview = line.Length > 240 ? line[..240] + "..." : line;
                    matches.Add(new { file, line = lineNo, text = preview });
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return JsonError("Search timed out. Narrow the directory or simplify the pattern.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable or locked files during search.
            }

            if (truncated) break;
        }

        return AgentJson.Serialize(new
        {
            target = resolved.ResolvedPhysicalPath,
            pattern,
            count = matches.Count,
            truncated,
            matches
        });
    }

    public async Task<string> EditFileAsync(
        [Description("Path to the file to edit inside workspace.")] string path,
        [Description("Exact existing snippet to replace. Must match once unless replaceAll is true.")] string oldText,
        [Description("Replacement text.")] string newText,
        [Description("Short reason recorded in approval dialog and EnvironmentHistory restore point.")] string reason,
        [Description("Replace all occurrences instead of requiring a unique match.")] bool replaceAll = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(oldText))
        {
            return JsonError("oldText must be non-empty.");
        }

        WorkspacePathResolution resolved = _guard.Resolve(path);
        string? writeGuardError = CheckWritePreconditions(resolved);
        if (writeGuardError is not null)
        {
            return JsonError(writeGuardError);
        }

        (bool existed, string? expectedHash, string original, bool hasUtf8Bom) =
            await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
        if (!existed)
        {
            return JsonError($"File not found: {resolved.ResolvedPhysicalPath}");
        }

        int occurrences = CountOccurrences(original, oldText);
        if (occurrences == 0)
        {
            return JsonError("oldText was not found in the file. Read the file first and supply an exact match.");
        }

        if (!replaceAll && occurrences > 1)
        {
            return JsonError($"oldText matched {occurrences} times. Provide more surrounding context for a unique match or set replaceAll=true.");
        }

        string updated = replaceAll
            ? original.Replace(oldText, newText, StringComparison.Ordinal)
            : ReplaceFirst(original, oldText, newText);

        string diff = BuildSimpleUnifiedDiff(resolved.ResolvedPhysicalPath, oldText, newText);
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "fs_edit",
                AgentApprovalTier.L1ScopedWrite,
                $"Edit '{Path.GetFileName(resolved.ResolvedPhysicalPath)}': {reason}",
                diff,
                ScopeKey: $"fs_write:{resolved.MatchedRoot?.Path}"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Edit denied by user.");
        }

        LauncherRestorePointInfo? restorePoint = null;
        bool restorePointReady = false;
        int conflicts = 0;
        const int maxConflictReconfirms = 3;

        while (true)
        {
            string? recheckError = RecheckTargetAfterApproval(path, resolved.ResolvedPhysicalPath, checkLock: false);
            if (recheckError is not null)
            {
                return JsonError(recheckError);
            }

            if (!_workspaceBridge.TryAcquireInstanceWriteLock(resolved.ResolvedPhysicalPath, reason, out IDisposable? writeLock, out string? lockedName))
            {
                return JsonError($"Instance '{lockedName}' is currently locked (running or in an active file operation). Wait until it finishes before modifying files.");
            }

            bool needConflictPrompt = false;
            string latestText = string.Empty;
            string? latestHash = null;
            bool latestBom = false;
            int latestCount = 0;
            string latestUpdated = string.Empty;
            string latestDiff = string.Empty;

            try
            {
                (bool curExists, string? curHash, string curText, bool curBom) =
                    await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
                if (!curExists)
                {
                    return JsonError($"Target file was deleted while waiting for confirmation: {resolved.ResolvedPhysicalPath}");
                }

                if (!string.Equals(curHash, expectedHash, StringComparison.Ordinal))
                {
                    if (conflicts >= maxConflictReconfirms)
                    {
                        return JsonError("File continued changing on disk during confirmation; edit aborted and latest file preserved.");
                    }

                    latestCount = CountOccurrences(curText, oldText);
                    if (latestCount == 0)
                    {
                        return JsonError("File was modified on disk while waiting for confirmation and oldText no longer matches. Original disk contents were kept intact.");
                    }

                    if (!replaceAll && latestCount > 1)
                    {
                        return JsonError($"File was modified on disk while waiting for confirmation and oldText now matches {latestCount} times. Original disk contents were kept intact.");
                    }

                    latestUpdated = replaceAll
                        ? curText.Replace(oldText, newText, StringComparison.Ordinal)
                        : ReplaceFirst(curText, oldText, newText);
                    latestDiff = BuildContextualDiff(resolved.ResolvedPhysicalPath, curText, latestUpdated);
                    latestText = curText;
                    latestHash = curHash;
                    latestBom = curBom;
                    needConflictPrompt = true;
                }
                else
                {
                    if (!restorePointReady)
                    {
                        LauncherRestorePointOutcome rpOutcome = await _workspaceBridge.EnsureRestorePointDetailedAsync(
                            resolved.ResolvedPhysicalPath,
                            $"AI edit ({Path.GetFileName(resolved.ResolvedPhysicalPath)}): {reason}",
                            cancellationToken).ConfigureAwait(false);

                        if (rpOutcome.Status == LauncherRestorePointStatus.Failed)
                        {
                            // Release instance lock before waiting on interactive user confirmation.
                            writeLock?.Dispose();
                            writeLock = null;
                            (bool proceed, string? rpError) = await ConfirmRestorePointFailureAsync("fs_edit", resolved.ResolvedPhysicalPath, rpOutcome, cancellationToken).ConfigureAwait(false);
                            if (!proceed)
                            {
                                return JsonError(rpError ?? "Restore point creation failed; file left unchanged.");
                            }
                            restorePointReady = true;
                            restorePoint = null;
                            continue;
                        }

                        restorePoint = rpOutcome.RestorePoint;
                        restorePointReady = true;

                        // Re-check path boundary & disk hash after restore-point creation before touching disk.
                        string? postRpGuard = RecheckTargetAfterApproval(path, resolved.ResolvedPhysicalPath, checkLock: false);
                        if (postRpGuard is not null)
                        {
                            return JsonError(postRpGuard);
                        }

                        (bool postExists, string? postHash, _, _) =
                            await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
                        if (!postExists || !string.Equals(postHash, expectedHash, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    await WriteUtf8WithBomAtomicAsync(resolved.ResolvedPhysicalPath, updated, hasUtf8Bom, overwrite: true, cancellationToken).ConfigureAwait(false);

                    return AgentJson.Serialize(new
                    {
                        ok = true,
                        path = resolved.ResolvedPhysicalPath,
                        replacements = replaceAll ? occurrences : 1,
                        restorePointId = restorePoint?.Id,
                        diff
                    });
                }
            }
            finally
            {
                writeLock?.Dispose();
            }

            if (needConflictPrompt)
            {
                conflicts++;
                AgentApprovalDecision reconfirm = await _approvalGate.RequestApprovalAsync(
                    new AgentApprovalRequest(
                        "fs_edit",
                        AgentApprovalTier.L2HighRisk,
                        $"文件在等待确认期间已发生变化，请基于最新内容重新确认编辑 '{Path.GetFileName(resolved.ResolvedPhysicalPath)}': {reason}",
                        "检测到磁盘文件在审批期间已被外部修改，已基于最新磁盘内容重新生成变更预览：\n" + latestDiff,
                        ScopeKey: null,
                        ForcePrompt: true),
                    cancellationToken).ConfigureAwait(false);

                if (!reconfirm.IsApproved)
                {
                    return JsonError(reconfirm.Reason ?? "Edit canceled after concurrent modification on disk. Original file preserved.");
                }

                expectedHash = latestHash;
                original = latestText;
                hasUtf8Bom = latestBom;
                occurrences = latestCount;
                updated = latestUpdated;
                diff = latestDiff;
                restorePointReady = false;
            }
        }
    }

    public async Task<string> WriteFileAsync(
        [Description("Target file path inside workspace.")] string path,
        [Description("Full UTF-8 file content to write.")] string content,
        [Description("Short reason recorded in approval dialog and restore point.")] string reason,
        CancellationToken cancellationToken = default)
    {
        WorkspacePathResolution resolved = _guard.Resolve(path);
        string? writeGuardError = CheckWritePreconditions(resolved);
        if (writeGuardError is not null)
        {
            return JsonError(writeGuardError);
        }

        (bool existed, string? expectedHash, _, _) =
            await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "fs_write",
                AgentApprovalTier.L1ScopedWrite,
                $"{(existed ? "Overwrite" : "Create")} '{resolved.ResolvedPhysicalPath}': {reason}",
                $"Bytes: {Encoding.UTF8.GetByteCount(content)}",
                ScopeKey: $"fs_write:{resolved.MatchedRoot?.Path}"),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Write denied by user.");
        }

        LauncherRestorePointInfo? restorePoint = null;
        bool restorePointReady = false;
        int conflicts = 0;
        const int maxConflictReconfirms = 3;

        while (true)
        {
            string? recheckError = RecheckTargetAfterApproval(path, resolved.ResolvedPhysicalPath, checkLock: false);
            if (recheckError is not null)
            {
                return JsonError(recheckError);
            }

            if (!_workspaceBridge.TryAcquireInstanceWriteLock(resolved.ResolvedPhysicalPath, reason, out IDisposable? writeLock, out string? lockedName))
            {
                return JsonError($"Instance '{lockedName}' is currently locked (running or in an active file operation). Wait until it finishes before modifying files.");
            }

            bool needConflictPrompt = false;
            bool latestExists = false;
            string? latestHash = null;

            try
            {
                (bool curExists, string? curHash, _, _) =
                    await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);

                if (curExists != existed || !string.Equals(curHash, expectedHash, StringComparison.Ordinal))
                {
                    if (conflicts >= maxConflictReconfirms)
                    {
                        return JsonError("Target file continued changing on disk during confirmation; write aborted and existing file preserved.");
                    }

                    latestExists = curExists;
                    latestHash = curHash;
                    needConflictPrompt = true;
                }
                else
                {
                    if (!restorePointReady)
                    {
                        LauncherRestorePointOutcome rpOutcome = await _workspaceBridge.EnsureRestorePointDetailedAsync(
                            resolved.ResolvedPhysicalPath,
                            $"AI write ({Path.GetFileName(resolved.ResolvedPhysicalPath)}): {reason}",
                            cancellationToken).ConfigureAwait(false);

                        if (rpOutcome.Status == LauncherRestorePointStatus.Failed)
                        {
                            writeLock?.Dispose();
                            writeLock = null;
                            (bool proceed, string? rpError) = await ConfirmRestorePointFailureAsync("fs_write", resolved.ResolvedPhysicalPath, rpOutcome, cancellationToken).ConfigureAwait(false);
                            if (!proceed)
                            {
                                return JsonError(rpError ?? "Restore point creation failed; file left unchanged.");
                            }
                            restorePointReady = true;
                            restorePoint = null;
                            continue;
                        }

                        restorePoint = rpOutcome.RestorePoint;
                        restorePointReady = true;

                        string? postRpGuard = RecheckTargetAfterApproval(path, resolved.ResolvedPhysicalPath, checkLock: false);
                        if (postRpGuard is not null)
                        {
                            return JsonError(postRpGuard);
                        }

                        (bool postExists, string? postHash, _, _) =
                            await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
                        if (postExists != existed || !string.Equals(postHash, expectedHash, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    string? parentDir = Path.GetDirectoryName(resolved.ResolvedPhysicalPath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    try
                    {
                        await WriteUtf8WithBomAtomicAsync(resolved.ResolvedPhysicalPath, content, writeBom: false, overwrite: existed, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException) when (!existed && File.Exists(resolved.ResolvedPhysicalPath))
                    {
                        // Concurrent creation raced into the create target; re-enter conflict check without overwriting.
                        continue;
                    }

                    return AgentJson.Serialize(new
                    {
                        ok = true,
                        path = resolved.ResolvedPhysicalPath,
                        created = !existed,
                        bytesWritten = Encoding.UTF8.GetByteCount(content),
                        restorePointId = restorePoint?.Id
                    });
                }
            }
            finally
            {
                writeLock?.Dispose();
            }

            if (needConflictPrompt)
            {
                conflicts++;
                string stateDesc = (existed, latestExists) switch
                {
                    (false, true) => "文件原本不存在，等待确认期间已被外部创建。",
                    (true, false) => "文件原本存在，等待确认期间已被外部删除。",
                    _ => "文件内容在等待确认期间已被外部修改。"
                };
                AgentApprovalDecision reconfirm = await _approvalGate.RequestApprovalAsync(
                    new AgentApprovalRequest(
                        "fs_write",
                        AgentApprovalTier.L2HighRisk,
                        $"目标文件状态已变化，是否仍要{(latestExists ? "覆盖" : "创建")} '{Path.GetFileName(resolved.ResolvedPhysicalPath)}': {reason}",
                        $"{stateDesc}\n目标路径：{resolved.ResolvedPhysicalPath}\n写入字节数：{Encoding.UTF8.GetByteCount(content)}",
                        ScopeKey: null,
                        ForcePrompt: true),
                    cancellationToken).ConfigureAwait(false);

                if (!reconfirm.IsApproved)
                {
                    return JsonError(reconfirm.Reason ?? "Write canceled after concurrent change on disk. Existing file preserved.");
                }

                existed = latestExists;
                expectedHash = latestHash;
                restorePointReady = false;
            }
        }
    }

    public async Task<string> DeleteFileAsync(
        [Description("Target file path inside workspace to delete.")] string path,
        [Description("Short reason for deletion.")] string reason,
        CancellationToken cancellationToken = default)
    {
        WorkspacePathResolution resolved = _guard.Resolve(path);
        string? writeGuardError = CheckWritePreconditions(resolved);
        if (writeGuardError is not null)
        {
            return JsonError(writeGuardError);
        }

        (bool existed, string? expectedHash, _, _) =
            await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
        if (!existed)
        {
            return JsonError($"File not found: {resolved.ResolvedPhysicalPath}");
        }

        AgentApprovalDecision decision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                "fs_delete",
                AgentApprovalTier.L2HighRisk,
                $"Delete file '{resolved.ResolvedPhysicalPath}': {reason}",
                resolved.ResolvedPhysicalPath),
            cancellationToken).ConfigureAwait(false);

        if (!decision.IsApproved)
        {
            return JsonError(decision.Reason ?? "Delete denied by user.");
        }

        LauncherRestorePointInfo? restorePoint = null;
        bool restorePointReady = false;
        int conflicts = 0;
        const int maxConflictReconfirms = 3;

        while (true)
        {
            string? recheckError = RecheckTargetAfterApproval(path, resolved.ResolvedPhysicalPath, checkLock: false);
            if (recheckError is not null)
            {
                return JsonError(recheckError);
            }

            if (!_workspaceBridge.TryAcquireInstanceWriteLock(resolved.ResolvedPhysicalPath, reason, out IDisposable? writeLock, out string? lockedName))
            {
                return JsonError($"Instance '{lockedName}' is currently locked (running or in an active file operation). Wait until it finishes before modifying files.");
            }

            bool needConflictPrompt = false;
            string? latestHash = null;

            try
            {
                (bool curExists, string? curHash, _, _) =
                    await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
                if (!curExists)
                {
                    return JsonError($"File was already deleted before execution: {resolved.ResolvedPhysicalPath}");
                }

                if (!string.Equals(curHash, expectedHash, StringComparison.Ordinal))
                {
                    if (conflicts >= maxConflictReconfirms)
                    {
                        return JsonError("Target file continued changing on disk during confirmation; delete aborted and file preserved.");
                    }

                    latestHash = curHash;
                    needConflictPrompt = true;
                }
                else
                {
                    if (!restorePointReady)
                    {
                        LauncherRestorePointOutcome rpOutcome = await _workspaceBridge.EnsureRestorePointDetailedAsync(
                            resolved.ResolvedPhysicalPath,
                            $"AI delete ({Path.GetFileName(resolved.ResolvedPhysicalPath)}): {reason}",
                            cancellationToken).ConfigureAwait(false);

                        if (rpOutcome.Status == LauncherRestorePointStatus.Failed)
                        {
                            writeLock?.Dispose();
                            writeLock = null;
                            (bool proceed, string? rpError) = await ConfirmRestorePointFailureAsync("fs_delete", resolved.ResolvedPhysicalPath, rpOutcome, cancellationToken).ConfigureAwait(false);
                            if (!proceed)
                            {
                                return JsonError(rpError ?? "Restore point creation failed; file left unchanged.");
                            }
                            restorePointReady = true;
                            restorePoint = null;
                            continue;
                        }

                        restorePoint = rpOutcome.RestorePoint;
                        restorePointReady = true;

                        string? postRpGuard = RecheckTargetAfterApproval(path, resolved.ResolvedPhysicalPath, checkLock: false);
                        if (postRpGuard is not null)
                        {
                            return JsonError(postRpGuard);
                        }

                        (bool postExists, string? postHash, _, _) =
                            await ReadFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken).ConfigureAwait(false);
                        if (!postExists)
                        {
                            return JsonError($"File was already deleted before execution: {resolved.ResolvedPhysicalPath}");
                        }

                        if (!string.Equals(postHash, expectedHash, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    File.Delete(resolved.ResolvedPhysicalPath);

                    return AgentJson.Serialize(new
                    {
                        ok = true,
                        deletedPath = resolved.ResolvedPhysicalPath,
                        restorePointId = restorePoint?.Id
                    });
                }
            }
            finally
            {
                writeLock?.Dispose();
            }

            if (needConflictPrompt)
            {
                conflicts++;
                AgentApprovalDecision reconfirm = await _approvalGate.RequestApprovalAsync(
                    new AgentApprovalRequest(
                        "fs_delete",
                        AgentApprovalTier.L2HighRisk,
                        $"待删除文件在等待确认期间已被修改，是否仍要删除 '{Path.GetFileName(resolved.ResolvedPhysicalPath)}': {reason}",
                        $"目标路径：{resolved.ResolvedPhysicalPath}\n检测到文件内容发生变化，请重新确认是否删除。",
                        ScopeKey: null,
                        ForcePrompt: true),
                    cancellationToken).ConfigureAwait(false);

                if (!reconfirm.IsApproved)
                {
                    return JsonError(reconfirm.Reason ?? "Delete canceled after concurrent modification on disk. File preserved.");
                }

                expectedHash = latestHash;
                restorePointReady = false;
            }
        }
    }

    private string? RecheckTargetAfterApproval(string requestedPath, string expectedPhysicalPath, bool checkLock = true)
    {
        WorkspacePathResolution latest = _guard.Resolve(requestedPath);
        string? guardError = checkLock ? CheckWritePreconditions(latest) : CheckPathBoundaryOnly(latest);
        if (guardError is not null)
        {
            return guardError;
        }

        if (!string.Equals(latest.ResolvedPhysicalPath, expectedPhysicalPath, StringComparison.OrdinalIgnoreCase))
        {
            return $"Target path changed while waiting for confirmation (expected '{expectedPhysicalPath}', now resolves to '{latest.ResolvedPhysicalPath}'). Operation aborted.";
        }

        return null;
    }

    private static string? CheckPathBoundaryOnly(WorkspacePathResolution resolved)
    {
        if (!resolved.IsInsideWorkspace)
        {
            return resolved.DenialReason ?? "Target path is outside registered PCLLF workspace roots.";
        }

        if (resolved.IsProtectedSelfBinary)
        {
            return "Modifying or deleting the running PCL launcher executable is forbidden.";
        }

        return null;
    }

    private async Task<(bool CanProceed, string? Error)> ConfirmRestorePointFailureAsync(
        string toolName,
        string targetPath,
        LauncherRestorePointOutcome outcome,
        CancellationToken cancellationToken)
    {
        string instLabel = string.IsNullOrWhiteSpace(outcome.InstanceName) ? "当前实例" : outcome.InstanceName;
        string failDetail = string.IsNullOrWhiteSpace(outcome.FailureReason) ? "未知错误" : outcome.FailureReason;
        AgentApprovalDecision overrideDecision = await _approvalGate.RequestApprovalAsync(
            new AgentApprovalRequest(
                toolName,
                AgentApprovalTier.L2HighRisk,
                $"实例「{instLabel}」创建环境还原点失败，继续将无法撤销：{Path.GetFileName(targetPath)}",
                $"目标文件：{targetPath}\n还原点失败原因：{failDetail}\n\n如果拒绝或取消，原文件将保持不变；若确认继续，本次改动将没有实例还原点保护。",
                ScopeKey: null,
                ForcePrompt: true),
            cancellationToken).ConfigureAwait(false);

        if (!overrideDecision.IsApproved)
        {
            return (false, $"未能为实例「{instLabel}」创建环境还原点（{failDetail}），已保留原文件未做修改。");
        }

        return (true, null);
    }

    private static string BuildContextualDiff(string filePath, string beforeText, string afterText)
    {
        string[] beforeLines = beforeText.Replace("\r\n", "\n").Split('\n');
        string[] afterLines = afterText.Replace("\r\n", "\n").Split('\n');
        int prefix = 0;
        while (prefix < beforeLines.Length && prefix < afterLines.Length &&
               string.Equals(beforeLines[prefix], afterLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        int beforeEnd = beforeLines.Length - 1;
        int afterEnd = afterLines.Length - 1;
        while (beforeEnd >= prefix && afterEnd >= prefix &&
               string.Equals(beforeLines[beforeEnd], afterLines[afterEnd], StringComparison.Ordinal))
        {
            beforeEnd--;
            afterEnd--;
        }

        int ctxStart = Math.Max(0, prefix - 2);
        int ctxAfterEnd = Math.Min(afterLines.Length - 1, afterEnd + 2);
        var sb = new StringBuilder();
        sb.AppendLine($"--- a/{Path.GetFileName(filePath)}");
        sb.AppendLine($"+++ b/{Path.GetFileName(filePath)}");
        for (int i = ctxStart; i < prefix; i++) sb.AppendLine(" " + beforeLines[i]);
        for (int i = prefix; i <= beforeEnd; i++) sb.AppendLine("-" + beforeLines[i]);
        for (int i = prefix; i <= afterEnd; i++) sb.AppendLine("+" + afterLines[i]);
        for (int i = afterEnd + 1; i <= ctxAfterEnd; i++) sb.AppendLine(" " + afterLines[i]);
        return sb.ToString();
    }

    private static async Task<(bool Exists, string? Sha256Hex, string Text, bool HasUtf8Bom)> ReadFileSnapshotAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return (false, null, string.Empty, false);
        }

        byte[] raw = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
        string hash = Convert.ToHexString(SHA256.HashData(raw));
        bool hasBom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        string text = hasBom
            ? Encoding.UTF8.GetString(raw, 3, raw.Length - 3)
            : Encoding.UTF8.GetString(raw);
        return (true, hash, text, hasBom);
    }

    private static async Task WriteUtf8WithBomAtomicAsync(
        string filePath,
        string content,
        bool writeBom,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        string temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(writeBom), cancellationToken).ConfigureAwait(false);
            File.Move(temp, filePath, overwrite: overwrite);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private string? CheckWritePreconditions(WorkspacePathResolution resolved)
    {
        if (!resolved.IsInsideWorkspace)
        {
            return resolved.DenialReason ?? "Target path is outside registered PCLLF workspace roots.";
        }

        if (resolved.IsProtectedSelfBinary)
        {
            return "Modifying or deleting the running PCL launcher executable is forbidden.";
        }

        if (_workspaceBridge.IsPathInLockedInstance(resolved.ResolvedPhysicalPath, out string? lockedName))
        {
            return $"Instance '{lockedName}' is currently locked (running or in an active file operation). Wait until it finishes before modifying files.";
        }

        return null;
    }

    private static bool SkipEntry(string path)
    {
        if (AgentWorkspaceGuard.IsSensitivePath(path)) return true;
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private static IEnumerable<string> EnumerateWorkspaceFiles(string rootDir, bool includeIgnored, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string current = stack.Pop();
            IEnumerator<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(current).EnumerateFileSystemInfos().GetEnumerator();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            using var iterator = entries;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { if (!iterator.MoveNext()) break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; }
                var entry = iterator.Current;
                string path = entry.FullName;
                if (SkipEntry(path)) continue;
                if (entry is DirectoryInfo)
                {
                    if (includeIgnored || !AgentWorkspaceGuard.IsIgnoredSearchDirectory(path)) stack.Push(path);
                }
                else yield return path;
            }
        }
    }

    private static Regex WildcardToRegex(string pattern)
    {
        string escaped = Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".");
        return new Regex($"^{escaped}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    private static bool IsLikelyBinaryExtension(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".jar", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mca", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".dat", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".gz", StringComparison.OrdinalIgnoreCase);
    }

    private static long? TryGetFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return null; }
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        return index < 0 ? text : string.Concat(text.AsSpan(0, index), newValue, text.AsSpan(index + oldValue.Length));
    }

    private static string BuildSimpleUnifiedDiff(string filePath, string oldText, string newText)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"--- a/{Path.GetFileName(filePath)}");
        sb.AppendLine($"+++ b/{Path.GetFileName(filePath)}");
        foreach (string line in oldText.Replace("\r\n", "\n").Split('\n'))
        {
            sb.AppendLine("-" + line);
        }

        foreach (string line in newText.Replace("\r\n", "\n").Split('\n'))
        {
            sb.AppendLine("+" + line);
        }

        return sb.ToString();
    }

    private static string JsonError(string message) =>
        AgentJson.Serialize(new { ok = false, error = message });
}
