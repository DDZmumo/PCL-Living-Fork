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
    private const long MaxEditFileBytes = 16 * 1024 * 1024;

    private readonly AgentWorkspaceGuard _guard;
    private readonly ILauncherWorkspaceBridge _workspaceBridge;
    private readonly IAgentApprovalGate _approvalGate;

    internal Action<string>? BeforeDiskCommitForTesting { get; set; }
    internal Action<string>? AfterUnixRenameForTesting { get; set; }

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
        => Scan(() => ListEntries(path, maxEntries, cancellationToken), cancellationToken);

    private string ListEntries(string? path, int maxEntries, CancellationToken cancellationToken)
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

        var comparer = UnixWorkspace.Supported ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var first = new SortedSet<UnixWorkspace.Entry>(Comparer<UnixWorkspace.Entry>.Create((a,b) => comparer.Compare(a.Path, b.Path)));
        var children = UnixWorkspace.Supported
            ? UnixWorkspace.Entries(resolved.ResolvedPhysicalPath, cancellationToken)
            : Directory.EnumerateFileSystemEntries(resolved.ResolvedPhysicalPath)
                .Select(entry => new UnixWorkspace.Entry(entry, false, 0));
        foreach (var entry in children)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!UnixWorkspace.Supported && SkipEntry(entry.Path)) continue;
            total++;
            first.Add(entry);
            if (first.Count > cap) first.Remove(first.Max!);
        }
        foreach (var entry in first)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isDir = UnixWorkspace.Supported ? entry.Directory : Directory.Exists(entry.Path);
            long? size = isDir ? null : UnixWorkspace.Supported ? entry.Size : TryGetFileLength(entry.Path);
            entries.Add(new
            {
                name = Path.GetFileName(entry.Path),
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
        => Scan(() => Glob(pattern, directory, includeIgnored, maxResults, cancellationToken), cancellationToken);

    private string Glob(string pattern, string? directory, bool includeIgnored, int maxResults, CancellationToken cancellationToken)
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

        return Scan(() => ReadVerifiedText(resolved, startLine, maxLines, cancellationToken), cancellationToken);
    }

    private string ReadVerifiedText(WorkspacePathResolution resolved, int startLine, int maxLines, CancellationToken cancellationToken)
    {
        int safeStart = Math.Max(1, startLine);
        int safeCount = Math.Clamp(maxLines, 1, 600);

        var sb = new StringBuilder();
        int currentLine = 0;
        int emittedLines = 0;
        bool truncatedByChars = false;
        bool hasMoreLines = false;

        var sanitizer = new PCLCS.LogExportBackend.LineSanitizer();
        using var source = OpenForReading(resolved.ResolvedPhysicalPath);
        if (!SafeWorkspaceHandleOps.IsHandleInsideWorkspace(source.SafeFileHandle, _guard, resolved.ResolvedPhysicalPath))
            return JsonError("文件实际位置与授权路径不符，已取消读取。");
        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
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

        if (UnixWorkspace.Supported && !UnixWorkspace.IsAuthorized(source.SafeFileHandle, _guard, resolved.ResolvedPhysicalPath))
            return JsonError("File moved during read.");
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
        => Scan(() => Grep(pattern, path, isRegex, fileFilter, maxMatches, cancellationToken), cancellationToken);

    private static string Scan(Func<string> operation, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var result = operation();
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception ex) when (UnixWorkspace.Supported && ex is IOException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return JsonError("The file or directory changed, is in use or could not be verified.");
        }
    }

    private string Grep(string pattern, string? path, bool isRegex, string? fileFilter, int maxMatches, CancellationToken cancellationToken)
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
            if (!UnixWorkspace.Supported && TryGetFileLength(file) is (null or > MaxGrepFileBytes)) continue;

            try
            {
                int lineNo = 0;
                var sanitizer = new PCLCS.LogExportBackend.LineSanitizer();
                using var stream = OpenForReading(file);
                if (!SafeWorkspaceHandleOps.IsHandleInsideWorkspace(stream.SafeFileHandle, _guard, file) ||
                    stream.Length > MaxGrepFileBytes) continue;
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                while (reader.ReadLine() is { } raw)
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
                if (UnixWorkspace.Supported && !UnixWorkspace.IsAuthorized(stream.SafeFileHandle, _guard, file))
                    return JsonError("File moved during search.");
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

        return await MutateAsync(path, cancellationToken, (resolved, target) =>
            EditResolvedAsync(path, oldText, newText, reason, replaceAll, resolved, target, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<string> EditResolvedAsync(
        string path, string oldText, string newText, string reason, bool replaceAll,
        WorkspacePathResolution resolved, UnixWorkspace.Target? target, CancellationToken cancellationToken)
    {
        TextFileSnapshot initialSnap = await ReadTextFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
        if (!initialSnap.Exists)
        {
            return JsonError($"File not found: {resolved.ResolvedPhysicalPath}");
        }

        if (initialSnap.TooLarge)
        {
            return JsonError($"Target file is too large for fs_edit ({initialSnap.Length:N0} bytes; limit is {MaxEditFileBytes:N0} bytes).");
        }

        string? expectedHash = initialSnap.Sha256Hex;
        string original = initialSnap.Text;
        Encoding textEncoding = initialSnap.DetectedEncoding;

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
        int loopIterations = 0;
        const int maxLoopIterations = 12;

        while (true)
        {
            if (++loopIterations > maxLoopIterations)
            {
                return JsonError("File continued changing on disk during confirmation; edit aborted and latest file preserved.");
            }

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
            string conflictReason = "检测到磁盘文件在审批期间已被外部修改，已基于最新磁盘内容重新生成变更预览：\n";
            string latestText = string.Empty;
            string? latestHash = null;
            Encoding latestEncoding = Utf8NoBom;
            int latestCount = 0;
            string latestUpdated = string.Empty;
            string latestDiff = string.Empty;

            try
            {
                TextFileSnapshot curSnap = await ReadTextFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                if (!curSnap.Exists)
                {
                    return JsonError($"Target file was deleted while waiting for confirmation: {resolved.ResolvedPhysicalPath}");
                }

                if (curSnap.TooLarge)
                {
                    return JsonError($"Target file grew too large for fs_edit ({curSnap.Length:N0} bytes; limit is {MaxEditFileBytes:N0} bytes). Original disk contents were kept intact.");
                }

                if (!string.Equals(curSnap.Sha256Hex, expectedHash, StringComparison.Ordinal))
                {
                    if (conflicts >= maxConflictReconfirms)
                    {
                        return JsonError("File continued changing on disk during confirmation; edit aborted and latest file preserved.");
                    }

                    latestCount = CountOccurrences(curSnap.Text, oldText);
                    if (latestCount == 0)
                    {
                        return JsonError("File was modified on disk while waiting for confirmation and oldText no longer matches. Original disk contents were kept intact.");
                    }

                    if (!replaceAll && latestCount > 1)
                    {
                        return JsonError($"File was modified on disk while waiting for confirmation and oldText now matches {latestCount} times. Original disk contents were kept intact.");
                    }

                    latestUpdated = replaceAll
                        ? curSnap.Text.Replace(oldText, newText, StringComparison.Ordinal)
                        : ReplaceFirst(curSnap.Text, oldText, newText);
                    latestDiff = BuildContextualDiff(resolved.ResolvedPhysicalPath, curSnap.Text, latestUpdated);
                    latestText = curSnap.Text;
                    latestHash = curSnap.Sha256Hex;
                    latestEncoding = curSnap.DetectedEncoding;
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

                        FileMetadataSnapshot postSnap = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                        if (!postSnap.Exists || !string.Equals(postSnap.Sha256Hex, expectedHash, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    CheckedDiskCommitResult commit = await CommitCheckedAsync(
                        target, resolved.ResolvedPhysicalPath, expectedHash!, updated, textEncoding, cancellationToken).ConfigureAwait(false);

                    switch (commit.Status)
                    {
                        case CheckedDiskCommitStatus.Succeeded:
                            return AgentJson.Serialize(new
                            {
                                ok = true,
                                warning = commit.ErrorMessage,
                                path = resolved.ResolvedPhysicalPath,
                                replacements = replaceAll ? occurrences : 1,
                                restorePointId = restorePoint?.Id,
                                diff
                            });
                        case CheckedDiskCommitStatus.TargetNotFound:
                            return JsonError($"Target file was deleted before edit could be committed: {resolved.ResolvedPhysicalPath}");
                        case CheckedDiskCommitStatus.AbortedPreservingData:
                            return JsonError(commit.ErrorMessage ?? "Concurrent external writes prevented safe edit commit; external contents were preserved.");
                        case CheckedDiskCommitStatus.ConcurrentChange:
                            continue;
                        case CheckedDiskCommitStatus.SharingConflict:
                            if (conflicts >= maxConflictReconfirms)
                            {
                                return JsonError($"Target file is currently locked by another process; edit aborted and existing file preserved: {resolved.ResolvedPhysicalPath}");
                            }

                            TextFileSnapshot retrySnap = await ReadTextFileSnapshotAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                            if (!retrySnap.Exists)
                            {
                                return JsonError($"Target file was deleted while waiting for confirmation: {resolved.ResolvedPhysicalPath}");
                            }

                            if (retrySnap.TooLarge)
                            {
                                return JsonError($"Target file grew too large for fs_edit ({retrySnap.Length:N0} bytes; limit is {MaxEditFileBytes:N0} bytes). Original disk contents were kept intact.");
                            }

                            latestCount = CountOccurrences(retrySnap.Text, oldText);
                            if (latestCount == 0 || (!replaceAll && latestCount > 1))
                            {
                                return JsonError("File was modified or locked by another process and oldText no longer uniquely matches. Original disk contents were kept intact.");
                            }

                            latestUpdated = replaceAll
                                ? retrySnap.Text.Replace(oldText, newText, StringComparison.Ordinal)
                                : ReplaceFirst(retrySnap.Text, oldText, newText);
                            latestDiff = BuildContextualDiff(resolved.ResolvedPhysicalPath, retrySnap.Text, latestUpdated);
                            latestText = retrySnap.Text;
                            latestHash = retrySnap.Sha256Hex;
                            latestEncoding = retrySnap.DetectedEncoding;
                            conflictReason = "检测到目标文件正被其他进程占用或并发写入，请在确认其他程序已停止写入后重新确认编辑：\n";
                            needConflictPrompt = true;
                            break;
                    }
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
                        conflictReason + latestDiff,
                        ScopeKey: null,
                        ForcePrompt: true),
                    cancellationToken).ConfigureAwait(false);

                if (!reconfirm.IsApproved)
                {
                    return JsonError(reconfirm.Reason ?? "Edit canceled after concurrent modification on disk. Original file preserved.");
                }

                expectedHash = latestHash;
                original = latestText;
                textEncoding = latestEncoding;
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
        return await MutateAsync(path, cancellationToken, (resolved, target) =>
            WriteResolvedAsync(path, content, reason, resolved, target, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<string> WriteResolvedAsync(
        string path, string content, string reason,
        WorkspacePathResolution resolved, UnixWorkspace.Target? target, CancellationToken cancellationToken)
    {
        FileMetadataSnapshot initialMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
        bool existed = initialMeta.Exists;
        string? expectedHash = initialMeta.Sha256Hex;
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
        int loopIterations = 0;
        const int maxLoopIterations = 12;

        while (true)
        {
            if (++loopIterations > maxLoopIterations)
            {
                return JsonError("Target file continued changing on disk during confirmation; write aborted and existing file preserved.");
            }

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
            string? customConflictStateDesc = null;

            try
            {
                FileMetadataSnapshot curMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);

                if (curMeta.Exists != existed || !string.Equals(curMeta.Sha256Hex, expectedHash, StringComparison.Ordinal))
                {
                    if (conflicts >= maxConflictReconfirms)
                    {
                        return JsonError("Target file continued changing on disk during confirmation; write aborted and existing file preserved.");
                    }

                    latestExists = curMeta.Exists;
                    latestHash = curMeta.Sha256Hex;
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

                        FileMetadataSnapshot postMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                        if (postMeta.Exists != existed || !string.Equals(postMeta.Sha256Hex, expectedHash, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    CheckedDiskCommitResult commit = await CommitCheckedAsync(
                        target, resolved.ResolvedPhysicalPath, existed ? expectedHash : null, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);

                    switch (commit.Status)
                    {
                        case CheckedDiskCommitStatus.Succeeded:
                            return AgentJson.Serialize(new
                            {
                                ok = true,
                                warning = commit.ErrorMessage,
                                path = resolved.ResolvedPhysicalPath,
                                created = !existed,
                                bytesWritten = Encoding.UTF8.GetByteCount(content),
                                restorePointId = restorePoint?.Id
                            });
                        case CheckedDiskCommitStatus.AbortedPreservingData:
                            return JsonError(commit.ErrorMessage ?? "Concurrent external writes prevented safe write commit; external contents were preserved.");
                        case CheckedDiskCommitStatus.TargetNotFound:
                        case CheckedDiskCommitStatus.ConcurrentChange:
                            continue;
                        case CheckedDiskCommitStatus.SharingConflict:
                            if (conflicts >= maxConflictReconfirms)
                            {
                                return JsonError($"Target file is currently locked by another process; write aborted and existing file preserved: {resolved.ResolvedPhysicalPath}");
                            }

                            FileMetadataSnapshot retryMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                            latestExists = retryMeta.Exists;
                            latestHash = retryMeta.Sha256Hex;
                            customConflictStateDesc = "目标文件正被其他进程占用或并发写入，请确认其他程序已停止写入后再决定是否继续。";
                            needConflictPrompt = true;
                            break;
                    }
                }
            }
            finally
            {
                writeLock?.Dispose();
            }

            if (needConflictPrompt)
            {
                conflicts++;
                string stateDesc = customConflictStateDesc ?? (existed, latestExists) switch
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
                        $"{stateDesc}\n目标路径：{resolved.ResolvedPhysicalPath}\n当前磁盘摘要：{(latestHash is { Length: >= 12 } ? latestHash[..12] : "不存在")}\n写入字节数：{Encoding.UTF8.GetByteCount(content)}",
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
        return await MutateAsync(path, cancellationToken, (resolved, target) =>
            DeleteResolvedAsync(path, reason, resolved, target, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<string> DeleteResolvedAsync(
        string path, string reason,
        WorkspacePathResolution resolved, UnixWorkspace.Target? target, CancellationToken cancellationToken)
    {
        FileMetadataSnapshot initialMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
        if (!initialMeta.Exists)
        {
            return JsonError($"File not found: {resolved.ResolvedPhysicalPath}");
        }

        string? expectedHash = initialMeta.Sha256Hex;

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
        int loopIterations = 0;
        const int maxLoopIterations = 12;

        while (true)
        {
            if (++loopIterations > maxLoopIterations)
            {
                return JsonError("Target file continued changing on disk during confirmation; delete aborted and file preserved.");
            }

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
            string deleteConflictDetail = $"目标路径：{resolved.ResolvedPhysicalPath}\n检测到文件内容被外部修改，请重新确认是否删除。";

            try
            {
                FileMetadataSnapshot curMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                if (!curMeta.Exists)
                {
                    return JsonError($"File was already deleted before execution: {resolved.ResolvedPhysicalPath}");
                }

                if (!string.Equals(curMeta.Sha256Hex, expectedHash, StringComparison.Ordinal))
                {
                    if (conflicts >= maxConflictReconfirms)
                    {
                        return JsonError("Target file continued changing on disk during confirmation; delete aborted and file preserved.");
                    }

                    latestHash = curMeta.Sha256Hex;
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

                        FileMetadataSnapshot postMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                        if (!postMeta.Exists)
                        {
                            return JsonError($"File was already deleted before execution: {resolved.ResolvedPhysicalPath}");
                        }

                        if (!string.Equals(postMeta.Sha256Hex, expectedHash, StringComparison.Ordinal))
                        {
                            continue;
                        }
                    }

                    CheckedDiskCommitResult commit = await CommitCheckedAsync(
                        target, resolved.ResolvedPhysicalPath, expectedHash!, null, Utf8NoBom, cancellationToken).ConfigureAwait(false);

                    switch (commit.Status)
                    {
                        case CheckedDiskCommitStatus.Succeeded:
                            return AgentJson.Serialize(new
                            {
                                ok = true,
                                deletedPath = resolved.ResolvedPhysicalPath,
                                restorePointId = restorePoint?.Id
                            });
                        case CheckedDiskCommitStatus.TargetNotFound:
                            return JsonError($"File was already deleted before execution: {resolved.ResolvedPhysicalPath}");
                        case CheckedDiskCommitStatus.ConcurrentChange:
                            continue;
                        case CheckedDiskCommitStatus.AbortedPreservingData:
                            return JsonError(commit.ErrorMessage ?? "Concurrent external writes prevented safe delete; file preserved.");
                        case CheckedDiskCommitStatus.SharingConflict:
                            if (conflicts >= maxConflictReconfirms)
                            {
                                return JsonError($"Target file is currently locked by another process; delete aborted and file preserved: {resolved.ResolvedPhysicalPath}");
                            }

                            FileMetadataSnapshot retryMeta = await TrySnapshotFileMetadataAsync(resolved.ResolvedPhysicalPath, cancellationToken, target).ConfigureAwait(false);
                            if (!retryMeta.Exists)
                            {
                                return JsonError($"File was already deleted before execution: {resolved.ResolvedPhysicalPath}");
                            }

                            latestHash = retryMeta.Sha256Hex;
                            deleteConflictDetail = $"目标路径：{resolved.ResolvedPhysicalPath}\n检测到该文件正被其他进程占用或并发写入，请确认其他程序已停止写入后再决定是否删除。";
                            needConflictPrompt = true;
                            break;
                    }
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
                        $"{deleteConflictDetail}\n当前磁盘摘要：{(latestHash is { Length: >= 12 } ? latestHash[..12] : "未知")}",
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

    private async Task<string> MutateAsync(string path, CancellationToken token,
        Func<WorkspacePathResolution, UnixWorkspace.Target?, Task<string>> action)
    {
        token.ThrowIfCancellationRequested();
        var resolved = _guard.Resolve(path);
        if (CheckWritePreconditions(resolved) is { } problem) return JsonError(problem);
        try
        {
            // Keep the original directory identity across approvals, conflict
            // prompts and restore points, including when the file is new.
            using var target = UnixWorkspace.Supported ? new UnixWorkspace.Target(_guard, resolved) : null;
            return await action(resolved, target).ConfigureAwait(false);
        }
        catch (UnixWorkspace.RecoveryException ex) { return JsonError(ex.Message); }
        catch (Exception ex) when (UnixWorkspace.Supported && ex is IOException or UnauthorizedAccessException)
        {
            return JsonError("Workspace file or directory changed, is in use or could not be verified. Operation aborted.");
        }
    }

    private async Task<CheckedDiskCommitResult> CommitCheckedAsync(UnixWorkspace.Target? target,
        string path, string? hash, string? content, Encoding encoding, CancellationToken token)
    {
        if (target == null)
        {
            if (content == null) return await DeleteFileCheckedAsync(path, hash!, token).ConfigureAwait(false);
            return hash == null
                ? await CreateNewFileCheckedAsync(path, content, encoding, token).ConfigureAwait(false)
                : await ReplaceExistingFileCheckedAsync(path, hash, content, encoding, token).ConfigureAwait(false);
        }
        var status = await target.CommitAsync(hash, content, encoding, BeforeDiskCommitForTesting,
            AfterUnixRenameForTesting, token).ConfigureAwait(false);
        return new CheckedDiskCommitResult(status switch
        {
            UnixWorkspace.CommitState.Committed => CheckedDiskCommitStatus.Succeeded,
            UnixWorkspace.CommitState.Missing => CheckedDiskCommitStatus.TargetNotFound,
            UnixWorkspace.CommitState.Changed => CheckedDiskCommitStatus.ConcurrentChange,
            UnixWorkspace.CommitState.Busy => CheckedDiskCommitStatus.SharingConflict,
            _ => CheckedDiskCommitStatus.AbortedPreservingData
        });
    }

    private string? RecheckTargetAfterApproval(string requestedPath, string expectedPhysicalPath, bool checkLock = true)
    {
        WorkspacePathResolution latest = _guard.Resolve(requestedPath);
        string? guardError = checkLock ? CheckWritePreconditions(latest) : CheckPathBoundaryOnly(latest);
        if (guardError is not null)
        {
            return guardError;
        }

        if (!string.Equals(latest.ResolvedPhysicalPath, expectedPhysicalPath,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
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

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static readonly Encoding Utf16LeWithBom = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
    private static readonly Encoding Utf16BeWithBom = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
    private static readonly Encoding Utf32LeWithBom = new UTF32Encoding(bigEndian: false, byteOrderMark: true);
    private static readonly Encoding Utf32BeWithBom = new UTF32Encoding(bigEndian: true, byteOrderMark: true);

    private readonly record struct TextFileSnapshot(
        bool Exists,
        string? Sha256Hex,
        string Text,
        Encoding DetectedEncoding,
        bool TooLarge,
        long Length);

    private readonly record struct FileMetadataSnapshot(
        bool Exists,
        string? Sha256Hex,
        long Length);

    private enum CheckedDiskCommitStatus
    {
        Succeeded,
        TargetNotFound,
        ConcurrentChange,
        SharingConflict,
        AbortedPreservingData
    }

    private readonly record struct CheckedDiskCommitResult(
        CheckedDiskCommitStatus Status,
        string? ErrorMessage = null);

    private static async Task<string> ComputeSha256HexAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private FileStream OpenForReading(string path, bool snapshot = false)
    {
        if (UnixWorkspace.Supported) return UnixWorkspace.OpenRead(path, _guard);
        return snapshot
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, useAsync: true)
            : File.OpenRead(path);
    }

    private async Task<FileMetadataSnapshot> TrySnapshotFileMetadataAsync(
        string filePath,
        CancellationToken cancellationToken,
        UnixWorkspace.Target? target = null)
    {
        target?.Verify();
        FileStream stream;
        try
        {
            stream = OpenForReading(filePath, snapshot: true);
        }
        catch (FileNotFoundException)
        {
            return new FileMetadataSnapshot(false, null, 0);
        }
        catch (DirectoryNotFoundException)
        {
            return new FileMetadataSnapshot(false, null, 0);
        }

        await using (stream)
        {
            if (!SafeWorkspaceHandleOps.IsHandleInsideWorkspace(stream.SafeFileHandle, _guard, filePath))
                throw new IOException("目标文件已变化，拒绝读取工作区外的数据。");
            var finish = target?.Observe(stream.SafeFileHandle);
            long length = stream.Length;
            string hash = await ComputeSha256HexAsync(stream, cancellationToken).ConfigureAwait(false);
            finish?.Invoke(hash);
            return new FileMetadataSnapshot(true, hash, length);
        }
    }

    private async Task<TextFileSnapshot> ReadTextFileSnapshotAsync(
        string filePath,
        CancellationToken cancellationToken,
        UnixWorkspace.Target? target = null)
    {
        target?.Verify();
        FileStream stream;
        try
        {
            stream = OpenForReading(filePath, snapshot: true);
        }
        catch (FileNotFoundException)
        {
            return new TextFileSnapshot(false, null, string.Empty, Utf8NoBom, false, 0);
        }
        catch (DirectoryNotFoundException)
        {
            return new TextFileSnapshot(false, null, string.Empty, Utf8NoBom, false, 0);
        }

        await using (stream)
        {
            if (!SafeWorkspaceHandleOps.IsHandleInsideWorkspace(stream.SafeFileHandle, _guard, filePath))
            {
                throw new IOException("Opened file handle resolved outside workspace boundaries.");
            }

            var finish = target?.Observe(stream.SafeFileHandle);
            long initialLength = stream.Length;
            if (initialLength > MaxEditFileBytes)
            {
                return new TextFileSnapshot(true, null, string.Empty, Utf8NoBom, true, initialLength);
            }

            using var buffer = new MemoryStream((int)Math.Min(initialLength, MaxEditFileBytes));
            byte[] chunk = new byte[65536];
            long totalRead = 0;
            while (true)
            {
                int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                totalRead += read;
                if (totalRead > MaxEditFileBytes)
                {
                    return new TextFileSnapshot(true, null, string.Empty, Utf8NoBom, true, totalRead);
                }

                buffer.Write(chunk, 0, read);
            }

            byte[] raw = buffer.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(raw));
            finish?.Invoke(hash);
            Encoding detected = DetectTextEncoding(raw, out int bomLength);
            string text = detected.GetString(raw, bomLength, raw.Length - bomLength);
            return new TextFileSnapshot(true, hash, text, detected, false, raw.Length);
        }
    }

    private static Encoding DetectTextEncoding(byte[] raw, out int bomLength)
    {
        if (raw.Length >= 4 && raw[0] == 0xFF && raw[1] == 0xFE && raw[2] == 0x00 && raw[3] == 0x00)
        {
            bomLength = 4;
            return Utf32LeWithBom;
        }
        if (raw.Length >= 4 && raw[0] == 0x00 && raw[1] == 0x00 && raw[2] == 0xFE && raw[3] == 0xFF)
        {
            bomLength = 4;
            return Utf32BeWithBom;
        }
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
        {
            bomLength = 3;
            return Utf8WithBom;
        }
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
        {
            bomLength = 2;
            return Utf16LeWithBom;
        }
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
        {
            bomLength = 2;
            return Utf16BeWithBom;
        }
        bomLength = 0;
        return Utf8NoBom;
    }

    private static async Task<string> WriteTempTextAndHashAsync(
        string tempPath,
        string content,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        byte[] preamble = encoding.GetPreamble();
        byte[] body = encoding.GetBytes(content);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var handle = SafeWorkspaceHandleOps.CreateTemporary(tempPath);
        try
        {
            // RandomAccess never owns or closes the handle on failure.
            if (preamble.Length > 0)
            {
                await RandomAccess.WriteAsync(handle, preamble, 0, cancellationToken).ConfigureAwait(false);
                hasher.AppendData(preamble);
            }
            await RandomAccess.WriteAsync(handle, body, preamble.Length, cancellationToken).ConfigureAwait(false);
            hasher.AppendData(body);
            cancellationToken.ThrowIfCancellationRequested();
            return Convert.ToHexString(hasher.GetHashAndReset());
        }
        catch
        {
            SafeWorkspaceHandleOps.DiscardTemporary(handle);
            throw;
        }
    }

    private async Task<CheckedDiskCommitResult> ReplaceExistingFileCheckedAsync(
        string filePath,
        string expectedHash,
        string content,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        using var parents = SafeWorkspaceHandleOps.ParentLease.Acquire(filePath);
        string tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string swappedPath = filePath + "." + Guid.NewGuid().ToString("N") + ".swap";
        bool tempConsumed = false;
        string? writtenHash = null;

        try
        {
            writtenHash = await WriteTempTextAndHashAsync(tempPath, content, encoding, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            BeforeDiskCommitForTesting?.Invoke(filePath);

            try
            {
                // On Windows NTFS, File.Replace atomically swaps contents while preserving target DACLs,
                // creation time, and alternate data streams.
                File.Replace(tempPath, filePath, swappedPath, ignoreMetadataErrors: true);
                tempConsumed = true;
            }
            catch (FileNotFoundException)
            {
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.TargetNotFound);
            }
            catch (DirectoryNotFoundException)
            {
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.TargetNotFound);
            }
            catch (IOException)
            {
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.SharingConflict);
            }

            // Verify displaced snapshot by handle (FILE_SHARE_READ only) and mark that exact handle for deletion.
            var (swapDeleteStatus, swapDeleteError) = await SafeWorkspaceHandleOps.TryVerifyAndDeleteByHandleAsync(
                swappedPath, expectedHash, boundaryGuard: null, CancellationToken.None).ConfigureAwait(false);
            if (swapDeleteStatus == WorkspaceHandleDeleteStatus.Deleted)
            {
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.Succeeded);
            }

            if (swapDeleteStatus != WorkspaceHandleDeleteStatus.ConcurrentChange)
            {
                // The atomic replacement already committed. Never overwrite another save
                // merely because the old file was locked during cleanup.
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.Succeeded,
                    $"文件已写入，旧内容无法校验或清理，请检查 {swappedPath}（{swapDeleteError ?? swapDeleteStatus.ToString()}）。");
            }

            var current = await TrySnapshotFileMetadataAsync(filePath, CancellationToken.None).ConfigureAwait(false);
            if (current.Sha256Hex != writtenHash)
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.AbortedPreservingData,
                    $"目标文件再次发生变化，已保留当前文件及之前的保存版本：{swappedPath}");

            // Concurrent external save B arrived between hash check and File.Replace; safely restore B to filePath.
            string restoreDisplacedPath = filePath + "." + Guid.NewGuid().ToString("N") + ".restore";
            try
            {
                File.Replace(swappedPath, filePath, restoreDisplacedPath, ignoreMetadataErrors: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new CheckedDiskCommitResult(
                    CheckedDiskCommitStatus.AbortedPreservingData,
                    $"Detected concurrent external modification on '{filePath}', and safe automatic rollback failed ({ex.Message}). Preserved concurrent save at '{swappedPath}'.");
            }

            // Verify restoreDisplacedPath still contains only the bytes we wrote before deleting it by handle.
            var (restoreStatus, restoreError) = await SafeWorkspaceHandleOps.TryVerifyAndDeleteByHandleAsync(
                restoreDisplacedPath, writtenHash, boundaryGuard: null, CancellationToken.None).ConfigureAwait(false);
            if (restoreStatus == WorkspaceHandleDeleteStatus.Deleted)
            {
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.ConcurrentChange);
            }

            // A second rollback by name could overwrite a still newer save. Keep both
            // external versions and stop until the user has reconciled them.
            if (restoreStatus == WorkspaceHandleDeleteStatus.ConcurrentChange)
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.AbortedPreservingData,
                    $"检测到多次并发保存，请核对当前文件 {filePath} 和回滚期间保留的版本 {restoreDisplacedPath}。");

            return new CheckedDiskCommitResult(
                CheckedDiskCommitStatus.AbortedPreservingData,
                $"Detected concurrent external modification on '{filePath}' and restored earlier save, but could not verify displaced snapshot ({restoreError}). Preserved snapshot at '{restoreDisplacedPath}'.");
        }
        finally
        {
            if (!tempConsumed && writtenHash is not null)
                await SafeWorkspaceHandleOps.TryVerifyAndDeleteByHandleAsync(
                    tempPath, writtenHash, _guard, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<CheckedDiskCommitResult> CreateNewFileCheckedAsync(
        string filePath,
        string content,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        using var parents = SafeWorkspaceHandleOps.ParentLease.Acquire(filePath, createParents: true);
        string tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool tempConsumed = false;
        string? writtenHash = null;
        try
        {
            writtenHash = await WriteTempTextAndHashAsync(tempPath, content, encoding, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            BeforeDiskCommitForTesting?.Invoke(filePath);
            try
            {
                File.Move(tempPath, filePath, overwrite: false);
                tempConsumed = true;
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.Succeeded);
            }
            catch (IOException) when (File.Exists(filePath))
            {
                return new CheckedDiskCommitResult(CheckedDiskCommitStatus.ConcurrentChange);
            }
        }
        finally
        {
            if (!tempConsumed && writtenHash is not null)
                await SafeWorkspaceHandleOps.TryVerifyAndDeleteByHandleAsync(
                    tempPath, writtenHash, _guard, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<CheckedDiskCommitResult> DeleteFileCheckedAsync(
        string filePath,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeforeDiskCommitForTesting?.Invoke(filePath);

        using var parents = SafeWorkspaceHandleOps.ParentLease.Acquire(filePath);
        var (status, error) = await SafeWorkspaceHandleOps.TryVerifyAndDeleteByHandleAsync(
            filePath, expectedHash, _guard, cancellationToken).ConfigureAwait(false);

        return status switch
        {
            WorkspaceHandleDeleteStatus.Deleted => new CheckedDiskCommitResult(CheckedDiskCommitStatus.Succeeded),
            WorkspaceHandleDeleteStatus.NotFound => new CheckedDiskCommitResult(CheckedDiskCommitStatus.TargetNotFound),
            WorkspaceHandleDeleteStatus.ConcurrentChange => new CheckedDiskCommitResult(CheckedDiskCommitStatus.ConcurrentChange),
            WorkspaceHandleDeleteStatus.BoundaryViolation => new CheckedDiskCommitResult(CheckedDiskCommitStatus.AbortedPreservingData, error),
            _ => new CheckedDiskCommitResult(CheckedDiskCommitStatus.SharingConflict, error)
        };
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
            if (UnixWorkspace.Supported)
            {
                foreach (var child in UnixWorkspace.Entries(current, cancellationToken))
                {
                    if (!child.Directory) yield return child.Path;
                    else if (includeIgnored || !AgentWorkspaceGuard.IsIgnoredSearchDirectory(child.Path)) stack.Push(child.Path);
                }
                continue;
            }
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
        var options = OperatingSystem.IsLinux() ? RegexOptions.None : RegexOptions.IgnoreCase;
        return new Regex($"^{escaped}$", options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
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
