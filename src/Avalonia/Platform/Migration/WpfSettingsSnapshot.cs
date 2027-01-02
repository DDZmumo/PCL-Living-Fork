// SPDX-License-Identifier: MPL-2.0

namespace PCLLF.Desktop.Platform;

public sealed record WpfGameFolder(string Path, string? Name, string? Version);

/// <summary>Only whitelisted preferences. Java paths are suggestions, never permission to run a process.</summary>
public sealed record WpfSettingsSnapshot(string? SetupPath, string? GameRoot, IReadOnlyList<WpfGameFolder> Folders,
    IReadOnlyList<string> JavaSuggestions, IReadOnlyDictionary<string, string> Values);
