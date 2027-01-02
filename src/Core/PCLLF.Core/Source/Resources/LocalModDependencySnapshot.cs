// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PCLCS;

/// <summary>Detect changes while the user is reviewing the impact of a local mod operation.</summary>
public sealed class LocalModDependencySnapshot {
    private readonly string? overrides;
    private readonly string? legacy;
    private readonly List<LocalResourceFileIdentity> files = [];

    public LocalModDependencySnapshot(string game, McVersion? version, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        overrides = FabricDependencyOverrideFile.Read(FabricDependencyOverrideFile.PathIn(game));
        legacy = ModFileDiscovery.LegacyForgeVersion(version);
        // Compare the same ordered files the loader can see. Do not descend into backup directories.
        foreach (var folder in ModFileDiscovery.Enumerate(Path.Combine(game, "mods"), legacy, token.ThrowIfCancellationRequested)) {
            if (folder.IsLink) throw new IOException(LauncherText.Get("Mod 文件夹是链接，无法确认依赖范围。"));
            foreach (var file in folder.Files) {
                token.ThrowIfCancellationRequested();
                files.Add(LocalResourceFileIdentity.Read(file));
            }
        }
    }

    public bool Matches(string game, McVersion? version, CancellationToken token) {
        var current = new LocalModDependencySnapshot(game, version, token);
        return overrides == current.overrides && legacy == current.legacy && files.SequenceEqual(current.files);
    }
}
