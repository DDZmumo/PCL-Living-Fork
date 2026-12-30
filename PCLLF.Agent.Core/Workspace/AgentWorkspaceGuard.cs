// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using PCLLF.Agent.Core.Tools;

namespace PCLLF.Agent.Core.Workspace;

public enum AgentWorkspaceRootKind
{
    LauncherBase = 0,
    RegisteredGameFolder = 1,
    SelectedGameFolder = 2
}

public sealed record AgentWorkspaceRoot(
    string Name,
    string Path,
    AgentWorkspaceRootKind Kind);

public sealed record AgentWorkspaceSnapshot(
    string LauncherBaseDirectory,
    string? SelectedGameDirectory,
    string? ActiveInstanceDirectory,
    string? ActiveInstanceName,
    IReadOnlyList<AgentWorkspaceRoot> Roots)
{
    public string DefaultWorkingDirectory =>
        !string.IsNullOrWhiteSpace(ActiveInstanceDirectory) ? ActiveInstanceDirectory! :
        !string.IsNullOrWhiteSpace(SelectedGameDirectory) ? SelectedGameDirectory! :
        LauncherBaseDirectory;
}

public sealed record WorkspacePathResolution(
    bool IsInsideWorkspace,
    bool IsProtectedSelfBinary,
    string RequestedPath,
    string NormalizedPath,
    string ResolvedPhysicalPath,
    AgentWorkspaceRoot? MatchedRoot,
    string? DenialReason);

/// <summary>
/// Enforces PCLLF's multi-root workspace: PCL base directory plus all Minecraft game folders
/// registered in the registry (LaunchFolders / LaunchFolderSelect / active folder list).
/// </summary>
public sealed class AgentWorkspaceGuard
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly HashSet<string> DefaultIgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets",
        "libraries",
        "region",
        "entities",
        "poi",
        "DIM1",
        "DIM-1",
        ".git",
        "node_modules",
        "bin",
        "obj"
    };

    private readonly Func<AgentWorkspaceSnapshot> _snapshotProvider;
    private readonly string? _protectedSelfBinaryPath;

    public AgentWorkspaceGuard(
        Func<AgentWorkspaceSnapshot> snapshotProvider,
        string? protectedSelfBinaryPath = null)
    {
        _snapshotProvider = snapshotProvider ?? throw new ArgumentNullException(nameof(snapshotProvider));
        string? rawSelf = protectedSelfBinaryPath ?? Environment.ProcessPath;
        _protectedSelfBinaryPath = string.IsNullOrWhiteSpace(rawSelf) ? null : TryNormalizePath(rawSelf);
    }

    public AgentWorkspaceSnapshot GetSnapshot() => _snapshotProvider();

    /// <summary>
    /// Builds a normalized multi-root snapshot from PCLLF's native storage format:
    /// Paths.Base, LaunchFolders ("Name>Path|Name2>Path2"), LaunchFolderSelect (expanding "$"), and live folder list.
    /// </summary>
    public static AgentWorkspaceSnapshot BuildSnapshot(
        string launcherBaseDirectory,
        string? rawLaunchFoldersRegistry,
        string? rawSelectedFolder,
        IEnumerable<(string Name, string Path)>? liveFolders = null,
        string? activeInstanceDirectory = null,
        string? activeInstanceName = null)
    {
        if (string.IsNullOrWhiteSpace(launcherBaseDirectory))
        {
            throw new ArgumentException("Launcher base directory must be non-empty.", nameof(launcherBaseDirectory));
        }

        string normalizedBase = NormalizeDirectoryPath(launcherBaseDirectory);
        var roots = new List<AgentWorkspaceRoot>();
        var seen = new HashSet<string>(PathComparer);

        void TryAddRoot(string name, string? rawPath, AgentWorkspaceRootKind kind)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return;
            string expanded = ExpandBaseToken(rawPath, normalizedBase);
            string? normalized = TryNormalizeDirectoryPath(expanded);
            if (normalized is null) return;
            if (seen.Add(normalized))
            {
                roots.Add(new AgentWorkspaceRoot(
                    string.IsNullOrWhiteSpace(name) ? Path.GetFileName(normalized) : name.Trim(),
                    normalized,
                    kind));
            }
        }

        TryAddRoot("PCL", normalizedBase, AgentWorkspaceRootKind.LauncherBase);

        string? selectedNormalized = null;
        if (!string.IsNullOrWhiteSpace(rawSelectedFolder))
        {
            selectedNormalized = TryNormalizeDirectoryPath(ExpandBaseToken(rawSelectedFolder, normalizedBase));
            if (selectedNormalized is not null)
            {
                TryAddRoot("SelectedGameFolder", selectedNormalized, AgentWorkspaceRootKind.SelectedGameFolder);
            }
        }

        if (liveFolders is not null)
        {
            foreach ((string name, string path) in liveFolders)
            {
                TryAddRoot(name, path, AgentWorkspaceRootKind.RegisteredGameFolder);
            }
        }

        foreach ((string name, string path) in ParseLaunchFoldersRegistry(rawLaunchFoldersRegistry, normalizedBase))
        {
            TryAddRoot(name, path, AgentWorkspaceRootKind.RegisteredGameFolder);
        }

        string? normalizedActiveInstance = string.IsNullOrWhiteSpace(activeInstanceDirectory)
            ? null
            : TryNormalizeDirectoryPath(ExpandBaseToken(activeInstanceDirectory, normalizedBase));

        return new AgentWorkspaceSnapshot(
            normalizedBase,
            selectedNormalized,
            normalizedActiveInstance,
            activeInstanceName,
            roots);
    }

    /// <summary>
    /// Parses PCLLF's LaunchFolders registry value ("DisplayName>C:\Game\.minecraft|Other>D:\MC").
    /// </summary>
    public static IReadOnlyList<(string Name, string Path)> ParseLaunchFoldersRegistry(
        string? rawLaunchFolders,
        string launcherBaseDirectory)
    {
        if (string.IsNullOrWhiteSpace(rawLaunchFolders))
        {
            return Array.Empty<(string, string)>();
        }

        var results = new List<(string Name, string Path)>();
        string normalizedBase = NormalizeDirectoryPath(launcherBaseDirectory);
        foreach (string rawEntry in rawLaunchFolders.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            string entry = rawEntry.Trim();
            if (entry.Length == 0) continue;

            int separator = entry.IndexOf('>');
            if (separator >= 0 && separator < entry.Length - 1)
            {
                string name = entry[..separator].Trim();
                string path = ExpandBaseToken(entry[(separator + 1)..].Trim(), normalizedBase);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    results.Add((name, path));
                }
            }
            else if (Path.IsPathRooted(entry) || entry.StartsWith('$'))
            {
                results.Add((string.Empty, ExpandBaseToken(entry, normalizedBase)));
            }
        }

        return results;
    }

    // Apply to both names of a link, and to every descendant discovered by recursive tools.
    public static bool IsSensitivePath(string path)
    {
        if (OperatingSystem.IsLinux() &&
            (path is "/proc" or "/sys" or "/dev" || path.StartsWith("/proc/", StringComparison.Ordinal) ||
             path.StartsWith("/sys/", StringComparison.Ordinal) || path.StartsWith("/dev/", StringComparison.Ordinal)))
            return true;
        string previous = string.Empty;
        foreach (var component in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            var name = component.TrimEnd(' ', '.').ToLowerInvariant();
            if (name.Length == 0 || (name.Length == 2 && name[1] == ':')) continue;
            if (UnixWorkspace.Supported &&
                (name is ".workbench" or "keychain" or "keychains" or "keychain-access"
                 || name.Contains(".keychain", StringComparison.Ordinal)
                 || name.EndsWith(".mobileprovision", StringComparison.Ordinal)
                 || name.StartsWith(".pcllf-agent-", StringComparison.Ordinal)
                 || name.StartsWith("org.pcllf.workbench.", StringComparison.Ordinal)
                 || name.StartsWith("workbench-v1.json", StringComparison.Ordinal)
                 || name.StartsWith("last-run-v1.json", StringComparison.Ordinal)
                 || name.StartsWith("agenthistory.json", StringComparison.Ordinal)
                 || name.StartsWith("pcllf-settings.json", StringComparison.Ordinal)
                 || name.StartsWith("before-import-", StringComparison.Ordinal)
                 || previous == "library" && name is "preferences" or "accounts" or "cookies"
                 || previous == "pcl living fork mac" && name is "runtime" or "skinlibrary" or "settingsbackups"))
                return true;
            if (OperatingSystem.IsLinux() && name is "keyrings" or ".pki" or ".password-store") return true;
            previous = name;
            if (name.Contains(':') || name is ".git" or ".ssh" or ".aws" or ".azure" or ".gnupg" or ".kube" or ".docker"
                or ".netrc" or "_netrc" or ".npmrc" or ".pypirc" or ".git-credentials" or "user_secrets"
                or "id_rsa" or "id_ecdsa" or "id_ed25519" or "id_dsa" or "keychains" or "login data"
                || name == ".env" || name.StartsWith(".env.") || name.EndsWith(".env")
                || name.Contains("credential") || name.Contains("password") || name.Contains("secret")
                || name.Contains("token") || name.Contains("api_key") || name.Contains("apikey") || name.Contains("api-key")
                || name.StartsWith("agent-config.json") || name.StartsWith("chat-history.json")
                || name.StartsWith("launcher_accounts") || name.StartsWith("launcher_profiles")
                || name.StartsWith("accounts.") || name.StartsWith("cookies.") || name.StartsWith("setup.ini")
                || name.StartsWith("pcl.ini") || name.StartsWith("authlib-injector.json")
                || Path.GetExtension(name) is ".pem" or ".key" or ".pfx" or ".p12" or ".jks" or ".kdbx")
                return true;
        }
        return false;
    }

    /// <summary>Check the requested and resolved paths against the workspace and protected files.</summary>
    public WorkspacePathResolution Resolve(string inputPath, string? baseDirectoryOverride = null)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            return new WorkspacePathResolution(false, false, inputPath, string.Empty, string.Empty, null, "Path is empty.");
        }

        AgentWorkspaceSnapshot snapshot = GetSnapshot();
        string baseDir = !string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? NormalizeDirectoryPath(baseDirectoryOverride)
            : snapshot.DefaultWorkingDirectory;

        string expanded = ExpandBaseToken(inputPath.Trim(), snapshot.LauncherBaseDirectory);
        string candidate = Path.IsPathRooted(expanded)
            ? expanded
            : Path.Combine(baseDir, expanded);

        string? normalized = TryNormalizePath(candidate);
        if (normalized is null)
        {
            return new WorkspacePathResolution(false, false, inputPath, string.Empty, string.Empty, null, $"Invalid path: {inputPath}");
        }

        if (UnixWorkspace.Supported)
        {
            // Resolve lexical membership before looking at anything on disk.
            // A link, even one pointing to another registered root, is not a
            // workspace path. This also avoids probing its external target.
            AgentWorkspaceRoot? root = snapshot.Roots
                .Select(r => r with { Path = TryNormalizePath(r.Path) ?? string.Empty })
                .Where(r => r.Path.Length > 0 && IsPathWithinRoot(normalized, r.Path))
                .MaxBy(r => r.Path.Length);
            bool isSelf = _protectedSelfBinaryPath != null &&
                string.Equals(normalized, _protectedSelfBinaryPath,
                    OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            if (root == null || IsSensitivePath(normalized) || !UnixWorkspace.IsSafePath(normalized, root.Path))
                return new(false, isSelf, inputPath, normalized, normalized, null,
                    "Path is outside the workspace, sensitive or not a verified local file or directory.");
            return new(true, isSelf, inputPath, normalized, normalized, root,
                isSelf ? "Modifying or deleting the running launcher executable is forbidden." : null);
        }

        string physical = ResolvePhysicalPath(normalized);
        if (IsSensitivePath(normalized) || IsSensitivePath(physical))
            return new WorkspacePathResolution(false, false, inputPath, normalized, physical, null, "Sensitive path denied.");

        bool isSelfBinary = _protectedSelfBinaryPath is not null
            && (string.Equals(normalized, _protectedSelfBinaryPath, PathComparison)
                || string.Equals(physical, _protectedSelfBinaryPath, PathComparison));

        // Match against both logical and physical paths of each registered root to prevent junction escapes.
        AgentWorkspaceRoot? matchedRoot = null;
        foreach (AgentWorkspaceRoot root in snapshot.Roots)
        {
            string rootPhysical = ResolvePhysicalPath(root.Path);
            if (IsPathWithinRoot(physical, rootPhysical))
            {
                // Prefer the most specific (longest) root match.
                if (matchedRoot is null || root.Path.Length > matchedRoot.Path.Length)
                {
                    matchedRoot = root;
                }
            }
        }

        if (matchedRoot is null)
        {
            return new WorkspacePathResolution(
                false,
                isSelfBinary,
                inputPath,
                normalized,
                physical,
                null,
                $"Path '{physical}' is outside registered PCLLF workspace roots.");
        }

        return new WorkspacePathResolution(
            true,
            isSelfBinary,
            inputPath,
            normalized,
            physical,
            matchedRoot,
            isSelfBinary ? "Modifying or deleting the running launcher executable is forbidden." : null);
    }

    public static bool IsIgnoredSearchDirectory(string directoryPath)
    {
        string name = Path.GetFileName(directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return DefaultIgnoredDirectoryNames.Contains(name);
    }

    public static bool IsPathWithinRoot(string candidatePath, string rootPath)
    {
        // The bridge can retain the user's /var or /tmp spelling while the
        // kernel handle reports /private/.... Compare both in the same form
        // for instance ownership, locking and restore-point creation.
        string? normCandidate = OperatingSystem.IsMacOS() ? TryNormalizePath(candidatePath) : StripTrailingSeparators(candidatePath);
        string? normRoot = OperatingSystem.IsMacOS() ? TryNormalizePath(rootPath) : StripTrailingSeparators(rootPath);
        if (normCandidate == null || normRoot == null) return false;

        if (string.Equals(normCandidate, normRoot, PathComparison))
        {
            return true;
        }

        if (normCandidate.Length <= normRoot.Length)
        {
            return false;
        }

        if (!normCandidate.StartsWith(normRoot, PathComparison))
        {
            return false;
        }

        // Handle drive root like "C:\" where normRoot already ends with '\'
        if (normRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            return true;
        }

        char boundary = normCandidate[normRoot.Length];
        return boundary == Path.DirectorySeparatorChar || boundary == Path.AltDirectorySeparatorChar;
    }

    public static string NormalizeDirectoryPath(string path) =>
        TryNormalizeDirectoryPath(path) ?? throw new ArgumentException($"Invalid directory path: {path}", nameof(path));

    public static string? TryNormalizeDirectoryPath(string? path) =>
        TryNormalizePath(path);

    public static string? TryNormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            string cleaned = value.Trim();
            if (cleaned.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = @"\\" + cleaned[8..];
            }
            else if (cleaned.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                cleaned = cleaned[4..];
            }

            if (OperatingSystem.IsWindows())
            {
                cleaned = cleaned.Replace('/', '\\');
            }

            string full = Path.GetFullPath(cleaned);
            // Canonical system aliases only. Never expand arbitrary links
            // supplied by a game folder, modpack or model.
            if (OperatingSystem.IsMacOS() &&
                (full is "/var" or "/tmp" || full.StartsWith("/var/", StringComparison.Ordinal) ||
                 full.StartsWith("/tmp/", StringComparison.Ordinal)))
                full = "/private" + full;
            return StripTrailingSeparators(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves symlinks and Windows directory junctions along existing path segments so that
    /// even non-existent target files inside a junction resolve to the real physical parent.
    /// </summary>
    public static string ResolvePhysicalPath(string normalizedPath)
    {
        try
        {
            string current = normalizedPath;
            var trailingSegments = new Stack<string>();

            while (!File.Exists(current) && !Directory.Exists(current))
            {
                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, PathComparison))
                {
                    return normalizedPath;
                }

                trailingSegments.Push(Path.GetFileName(current));
                current = parent;
            }

            FileSystemInfo? info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);

            FileSystemInfo? finalTarget = info.ResolveLinkTarget(returnFinalTarget: true);
            string resolvedExisting = TryNormalizePath(finalTarget?.FullName ?? current) ?? current;

            // Walk ancestors as well in case an intermediate directory is a junction/symlink.
            resolvedExisting = ResolveAncestorLinks(resolvedExisting);

            while (trailingSegments.Count > 0)
            {
                resolvedExisting = Path.Combine(resolvedExisting, trailingSegments.Pop());
            }

            return TryNormalizePath(resolvedExisting) ?? resolvedExisting;
        }
        catch
        {
            return normalizedPath;
        }
    }

    private static string ResolveAncestorLinks(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return path;

        string remainder = path[root.Length..];
        if (string.IsNullOrEmpty(remainder)) return path;

        string current = root;
        foreach (string segment in remainder.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            try
            {
                if (Directory.Exists(current))
                {
                    var dir = new DirectoryInfo(current);
                    if (dir.LinkTarget is not null)
                    {
                        FileSystemInfo? target = dir.ResolveLinkTarget(returnFinalTarget: true);
                        if (target is not null)
                        {
                            current = target.FullName;
                        }
                    }
                }
                else if (File.Exists(current))
                {
                    var file = new FileInfo(current);
                    if (file.LinkTarget is not null)
                    {
                        FileSystemInfo? target = file.ResolveLinkTarget(returnFinalTarget: true);
                        if (target is not null)
                        {
                            current = target.FullName;
                        }
                    }
                }
            }
            catch
            {
                // Ignore inaccessible link metadata and continue with normalized path.
            }
        }

        return TryNormalizePath(current) ?? current;
    }

    private static string ExpandBaseToken(string value, string normalizedBase)
    {
        if (!value.Contains('$')) return value;
        string baseWithSep = normalizedBase.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedBase
            : normalizedBase + Path.DirectorySeparatorChar;
        return value.Replace("$\\", baseWithSep).Replace("$/", baseWithSep).Replace("$", normalizedBase);
    }

    private static string StripTrailingSeparators(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        string? root = Path.GetPathRoot(path);
        if (root is not null && string.Equals(path, root, PathComparison))
        {
            return path;
        }

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
