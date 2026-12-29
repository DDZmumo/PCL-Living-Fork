// SPDX-License-Identifier: MPL-2.0
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

internal static class NeuroSlimChecks
{
    // ModernBundleIdentity.Read already checked this locked file's v6 manifest,
    // entry ranges, unique paths and exact .NET 10 Desktop framework set for slim apps.
    internal static void Verify(FileStream file, long headerOffset)
    {
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        file.Position = headerOffset + 8; // major, minor
        int count = reader.ReadInt32();
        _ = reader.ReadString(); // bundle ID
        file.Position += 16; // deps.json offset and length
        long configOffset = reader.ReadInt64(), configSize = reader.ReadInt64();
        file.Position += 8; // flags
        bool assets = false, loader = false;
        for (int i = 0; i < count; i++)
        {
            long offset = reader.ReadInt64(), size = reader.ReadInt64();
            _ = reader.ReadInt64(); // compressed size
            byte type = reader.ReadByte();
            string name = reader.ReadString();
            if (Path.GetFileName(name).ToLowerInvariant() is "coreclr.dll" or "hostfxr.dll" or "hostpolicy.dll" or "system.private.corelib.dll")
                throw new InvalidDataException($"The special edition must not bundle a .NET runtime ({name}).");
            if (name is not ("PCLLF.NeuroAssets.dll" or "WebView2Loader.dll")) continue;
            long next = file.Position;
            file.Position = offset;
            using (var pe = new PEReader(file, PEStreamOptions.LeaveOpen, checked((int)size)))
            {
                if (name == "WebView2Loader.dll")
                    loader = type == 2 && !pe.HasMetadata && pe.PEHeaders.CoffHeader.Machine == Machine.Amd64;
                else if (type == 1 && pe.HasMetadata)
                    assets = HasEmbeddedScenes(pe.GetMetadataReader());
            }
            file.Position = next;
        }
        if (!assets) throw new InvalidDataException("Missing NeuroAssets assembly, embedded presets or WebWallGL.");
        if (!loader) throw new InvalidDataException("Missing native x64 WebView2Loader.dll at the bundle root.");
        file.Position = configOffset;
        using var config = JsonDocument.Parse(reader.ReadBytes(checked((int)configSize)));
        if (!config.RootElement.GetProperty("runtimeOptions").TryGetProperty("frameworks", out _))
            throw new InvalidDataException("The special edition must use the installed .NET 10 Desktop runtime.");
    }

    private static bool HasEmbeddedScenes(MetadataReader metadata)
    {
        if (!metadata.IsAssembly || metadata.GetString(metadata.GetAssemblyDefinition().Name) != "PCLLF.NeuroAssets")
            return false;
        var names = metadata.ManifestResources.Select(metadata.GetManifestResource)
            .Where(resource => resource.Implementation.IsNil)
            .Select(resource => metadata.GetString(resource.Name).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);
        return names.Contains("Presets/3853784226/scene.pkg.br") && names.Contains("Presets/3523482736/scene.pkg") &&
            names.Contains("webwallgl.global.min.js.br");
    }
}
