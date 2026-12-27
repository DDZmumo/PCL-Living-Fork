// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Linq;

namespace PCLLF.NeuroAssets;

/// <summary>Read-only views of the embedded theme. No ZIP expansion or copies
/// of the complete wallpaper packages are needed at program startup.</summary>
public static class SceneAssets
{
    private static readonly Dictionary<string, string> Files = typeof(SceneAssets).Assembly
        .GetManifestResourceNames().ToDictionary(name =>
            (name.EndsWith(".br", StringComparison.Ordinal) ? name[..^3] : name).Replace('\\', '/'),
            StringComparer.OrdinalIgnoreCase);

    public static bool Contains(string name) => Files.ContainsKey(name.Replace('\\', '/'));

    public static Stream? Open(string name)
    {
        if (!Files.TryGetValue(name.Replace('\\', '/'), out var entry)) return null;
        var source = typeof(SceneAssets).Assembly.GetManifestResourceStream(entry)!;
        if (!entry.EndsWith(".br", StringComparison.Ordinal)) return source;
        // Only the scene and renderer are compressed; WebView2 needs a seekable stream.
        using (source) {
            Span<byte> header = stackalloc byte[4];
            source.ReadExactly(header);
            int size = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (size is <= 0 or > 12 * 1024 * 1024) throw new InvalidDataException("Invalid theme asset length.");
            using var decoder = new BrotliStream(source, CompressionMode.Decompress);
            var bytes = GC.AllocateUninitializedArray<byte>(size);
            decoder.ReadExactly(bytes);
            if (decoder.ReadByte() != -1) throw new InvalidDataException("Unexpected trailing theme data.");
            return new MemoryStream(bytes, 0, size, writable: true, publiclyVisible: true);
        }
    }
}
