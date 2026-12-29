// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.IO;

namespace SchematicKit;

public static partial class SchematicService
{
    /// <summary>Decode one local file without creating window or texture resources.</summary>
    public static (SchematicData Data, SchematicMetadata Metadata) Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        SchematicFormat format = SchematicFormats.GetFormat(path);
        if (format == SchematicFormat.Unknown) throw new InvalidDataException("不支持的投影文件格式。");
        var root = SchematicNbt.Read(path, format, token);
        var metadata = SchematicMetadata.Read(root, format);
        var data = SchematicParser.Read(root, format, token, metadata.TotalBlocks);
        return (data, metadata);
    }

    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024L * 1024) return (bytes / 1024d).ToString("0.#", CultureInfo.CurrentCulture) + " KB";
        return (bytes / (1024d * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
    }
}
