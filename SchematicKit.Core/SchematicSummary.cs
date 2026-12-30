// SPDX-License-Identifier: MPL-2.0
// Pure aggregation shared by the original WPF viewer and headless inspection.
using System.Runtime.InteropServices;

namespace SchematicKit;

public sealed record SchematicMaterial(string Name, int Count, string? Properties);
public sealed record SchematicSummary(string Format, int Width, int Height, int Length, int Blocks,
    IReadOnlyList<SchematicMaterial> Palette);

public static partial class SchematicReader {
    public static SchematicSummary Summary(string path, CancellationToken token = default) {
        var (data, metadata) = Read(path, token);
        if (data.Error != null) throw new InvalidDataException(data.Error);
        return new(metadata.Format.ToString(), data.Width, data.Height, data.Length, data.Blocks.Count, Count(data, token));
    }
    public static IReadOnlyList<SchematicMaterial> Count(SchematicData data, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        var types = new Dictionary<string, (int Count, string? Properties)>(StringComparer.Ordinal);
        foreach (var block in data.Blocks) {
            token.ThrowIfCancellationRequested();
            ref var type = ref CollectionsMarshal.GetValueRefOrAddDefault(types, block.Name, out var exists);
            if (!exists) type.Properties = block.Properties;
            type.Count++;
        }
        return types.OrderByDescending(item => item.Value.Count)
            .Select(item => new SchematicMaterial(item.Key, item.Value.Count, item.Value.Properties)).ToList().AsReadOnly();
    }
}
