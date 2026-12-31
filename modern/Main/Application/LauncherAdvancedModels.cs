// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.Collections.Generic;

namespace PCL;

// These documents are intentionally independent. A launch preset is an environment override for one installed
// instance, while an instance template is a reusable recipe that creates a normal, unbound instance. Network
// experiments never participate in either ownership graph.

internal sealed class LaunchPresetDocument
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, List<LaunchPreset>> Instances { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> DefaultPresets { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> ActivePresets { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class LaunchPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新预设";
    public string GameVersion { get; set; } = "";
    public string Loader { get; set; } = "";
    public int? MemoryMb { get; set; }
    public string JvmArguments { get; set; } = "";
    /// <summary>Existing per-instance launch keys captured as strings. Unknown future keys survive round trips.</summary>
    public Dictionary<string, string> LaunchOptions { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Relative mod file names (without the .disabled suffix) mapped to their enabled state.</summary>
    public Dictionary<string, bool> ModStates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public LaunchPreset Clone(string? name = null) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Name = name ?? Name + " 副本", GameVersion = GameVersion, Loader = Loader,
        MemoryMb = MemoryMb, JvmArguments = JvmArguments,
        LaunchOptions = new Dictionary<string, string>(LaunchOptions, StringComparer.Ordinal),
        ModStates = new Dictionary<string, bool>(ModStates, StringComparer.OrdinalIgnoreCase),
        CreatedUtc = UpdatedUtc = DateTime.UtcNow
    };
}

