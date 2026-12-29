// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System;
using Instance = PCL.ModMinecraft.McInstance;
namespace PCL;

// Keep the selected instance and its isolated paths across the save → seed transition.
internal sealed record WorldPreviewInstance(string Name, string PathVersion, string PathIndie, Func<string?> ClientJar)
{
    internal static WorldPreviewInstance From(Instance instance) => new(instance.Name, instance.PathVersion,
        instance.PathIndie, () => LauncherSchematicApplication.FindClientJar(instance));
}

internal sealed record WorldSeedRequest(long Seed, string? Version, int? SpawnX, int? SpawnZ, WorldPreviewInstance? Instance,
    int? FocusX = null, int? FocusZ = null, int Dimension = 0, string? SaveFolder = null, string[]? EnabledDataPacks = null);

internal sealed class GlassWorldPreview(Instance instance, InstanceResourceEntry entry, Action close,
    Action<WorldSeedRequest> explore) : GlassWorldExplorerPage(instance, entry, close, explore: explore);
