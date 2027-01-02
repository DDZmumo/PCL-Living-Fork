// SPDX-License-Identifier: MPL-2.0
namespace PCLLF.WorldPreview.Core;

public readonly record struct SavedPoint(WorldDimension Dimension, int X, int Y, int Z) {
    internal void Validate(WorldHeight range) {
        if (!Enum.IsDefined(Dimension)) throw new ArgumentOutOfRangeException(nameof(Dimension));
        if (X is < -30_000_000 or > 30_000_000) throw new ArgumentOutOfRangeException(nameof(X));
        if (Z is < -30_000_000 or > 30_000_000) throw new ArgumentOutOfRangeException(nameof(Z));
        if (Y < range.Min || Y > range.Max) throw new ArgumentOutOfRangeException(nameof(Y));
    }
}
public sealed record SavedPointResult(ChunkStatus Status, WorldPointProbe? Probe);

public sealed partial class SaveWorldSource {
    public SavedPointResult Query(SavedPoint point, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!Enum.IsDefined(point.Dimension)) throw new ArgumentOutOfRangeException(nameof(point));
        point.Validate(Height(point.Dimension));
        var (status, column) = ReadChunk(new(point.Dimension, point.X >> 4, point.Z >> 4), token);
        token.ThrowIfCancellationRequested();
        return new(status, Probe(column, point.X, point.Y, point.Z));
    }

    private static WorldPointProbe? Probe(ChunkColumnData? column, int x, int y, int z) {
        if (column is null) return null;
        var top = column.Top(x, z, y);
        return new(top.Block.Air ? "minecraft:air" : top.Block.Name,
            column.BiomeAt(x, top.Block.Air ? y : top.Y, z), top.Block.Air ? null : top.Y);
    }
}
