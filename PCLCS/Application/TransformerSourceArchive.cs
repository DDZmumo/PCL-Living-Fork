// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text.Json;

namespace PCLCS.Applications;

/// <summary>Rebuilds the corresponding source archive from the files shipped with the launcher.</summary>
public static class TransformerSourceArchive
{
    public const string FileName = "HMCLTransformerDiscoveryService-1.0-source.zip";
    private const string Prefix = "HMCLTransformerDiscoveryService/";
    private const string Manifest = "source-manifest.json";

    public static void Write(Stream output, Func<string, Stream> openResource)
    {
        using var bytes = new MemoryStream();
        using (var input = openResource(Prefix + Manifest)) input.CopyTo(bytes);
        bytes.Position = 0;
        using var manifest = JsonDocument.Parse(bytes);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        using (var target = archive.CreateEntry(Manifest).Open()) bytes.WriteTo(target);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Manifest };
        foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            string? path = file.GetProperty("path").GetString();
            if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(['\\', ':']) >= 0 ||
                path.Split('/').Any(part => part is "" or "." or "..") || !names.Add(path))
                throw new InvalidDataException("Invalid or duplicate source archive path.");

            using var source = openResource(Prefix + path);
            using var destination = archive.CreateEntry(path).Open();
            source.CopyTo(destination);
        }
    }
}
