// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

// Verify the actual update executable without loading any launcher code. The
// old-client runtime acceptance on Windows still tests extraction and restart.
internal static class BridgePayload
{
    internal static void Verify(string bridge, string expected)
    {
        using var file = File.OpenRead(bridge);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        if (metadata.GetString(metadata.GetAssemblyDefinition().Name) != "LivingPCL" ||
            !metadata.AssemblyReferences.Select(metadata.GetAssemblyReference)
                .Any(item => metadata.GetString(item.Name) == "mscorlib" && item.Version.Major == 4))
            throw new InvalidDataException("The update bridge has the wrong assembly identity or runtime.");
        var resource = metadata.ManifestResources.Select(metadata.GetManifestResource)
            .Single(item => metadata.GetString(item.Name) == "PCLLivingFork.Payload.gz");
        var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
        if (!resource.Implementation.IsNil || resource.Offset < 0 || resource.Offset + sizeof(int) > directory.Size)
            throw new InvalidDataException("Invalid embedded bridge payload.");
        var data = pe.GetSectionData(directory.RelativeVirtualAddress);
        int offset = checked((int)resource.Offset);
        var reader = data.GetReader(offset, directory.Size - offset);
        int length = reader.ReadInt32();
        if (length <= 0 || length > reader.RemainingBytes || length > 512 * 1024 * 1024)
            throw new InvalidDataException("Invalid compressed bridge payload length.");
        using var bytes = new MemoryStream(reader.ReadBytes(length), writable: false);
        using var payload = new GZipStream(bytes, CompressionMode.Decompress);
        using var native = File.OpenRead(expected);
        var actual = new byte[65536];
        var original = new byte[actual.Length];
        int count;
        while ((count = native.Read(original)) > 0) {
            payload.ReadExactly(actual, 0, count);
            if (!actual.AsSpan(0, count).SequenceEqual(original.AsSpan(0, count)))
                throw new InvalidDataException("Update bridge and native installer differ.");
        }
        if (payload.ReadByte() != -1) throw new InvalidDataException("Extra data after embedded native payload.");
    }
}
