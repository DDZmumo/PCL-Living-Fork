// SPDX-License-Identifier: MPL-2.0
#nullable enable
using System.ComponentModel;
using Microsoft.Extensions.AI;
using PCLLF.Agent.Core.Bridges;

namespace PCLLF.Agent.Core.Tools;

/// <summary>Preview operations accept explicit seed data only. No world paths, launcher profiles, or file access.</summary>
public sealed class WorldPreviewTools(IWorldPreviewBridge bridge)
{
    public IReadOnlyList<AITool> CreateTools() => [
        AIFunctionFactory.Create(FindAsync,"world_find_structure","Predict the nearest Java structure locally for a seed explicitly supplied by the user. A candidate, not proof of a structure in an edited save."),
        AIFunctionFactory.Create(OpenAsync,"world_open_preview","Open the launcher's interactive Java seed map at the requested position. Use only if the user asks to open a preview.")
    ];
    static bool Valid(string seed, string version, int dimension, int x, int z) =>
        !string.IsNullOrWhiteSpace(seed) && seed.Length <= 256 && version is { Length: > 0 and <= 20 } &&
        Version.TryParse(version, out _) && dimension is >= -1 and <= 1 && Math.Abs((long)x) <= 29999984 && Math.Abs((long)z) <= 29999984;
    public async Task<string> FindAsync(string seed, string version,
        [Description("Structure ID, e.g. village, stronghold, trial_chambers, fortress or end_city.")] string structure,
        [Description("0 Overworld, -1 Nether, 1 End.")] int dimension = 0, int x = 0, int z = 0, CancellationToken cancellationToken = default)
    {
        if (!Valid(seed, version, dimension, x, z) || string.IsNullOrWhiteSpace(structure) || structure.Length > 64)
            return AgentJson.Serialize(new { ok = false, error = "Invalid coordinates, seed, version, dimension or structure." });
        cancellationToken.ThrowIfCancellationRequested();
        var candidate = await bridge.FindAsync(new(seed, version, dimension, x, z), structure, cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = candidate != null, prediction = true, candidate });
    }
    public async Task<string> OpenAsync(string seed, string version, int x, int z,
        [Description("0 Overworld, -1 Nether, 1 End.")] int dimension = 0, CancellationToken cancellationToken = default)
    {
        if (!Valid(seed, version, dimension, x, z)) return AgentJson.Serialize(new { ok = false, error = "Invalid preview parameters." });
        cancellationToken.ThrowIfCancellationRequested();
        bool opened = await bridge.OpenAsync(new(seed, version, dimension, x, z), cancellationToken).ConfigureAwait(false);
        return AgentJson.Serialize(new { ok = opened });
    }
}
