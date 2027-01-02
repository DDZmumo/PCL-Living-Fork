// SPDX-License-Identifier: MPL-2.0
// Inspect PE/PDB data without loading the inspected product or its dependencies.
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args is not ["references" or "metadata" or "shared"])
    throw new ArgumentException("Expected references, metadata or shared and a JSON path array on stdin.");
var paths = JsonSerializer.Deserialize<string[]>(Console.OpenStandardInput())!;
JsonSerializer.Serialize(Console.OpenStandardOutput(), paths.Select(path => Inspect(path, args[0])));

static object? Inspect(string path, string mode) {
    using var stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    if (!pe.HasMetadata) return null; // Native Windows libraries in desktop distributions.
    var reader = pe.GetMetadataReader();
    var assembly = reader.GetAssemblyDefinition();
    var result = new Dictionary<string, object?> {
        ["Name"] = reader.GetString(assembly.Name),
        ["Mvid"] = reader.GetGuid(reader.GetModuleDefinition().Mvid),
        ["References"] = reader.AssemblyReferences.Select(h => reader.GetString(reader.GetAssemblyReference(h).Name)).Order().ToArray()
    };
    if (mode == "references") return result;
    var types = new TypeNames(reader);
    result["Types"] = reader.TypeDefinitions.Select(h => types.Name(h)).ToArray();
    result["TypeReferences"] = reader.TypeReferences.Select(h => types.Name(h)).ToArray();
    result["ShellLiterals"] = ShellLiterals(reader).ToArray();
    result["Members"] = reader.MemberReferences.Select(h => reader.GetMemberReference(h))
        .Where(member => member.Parent.Kind == HandleKind.TypeReference)
        .Select(member => types.Name(member.Parent) + "::" + reader.GetString(member.Name))
        .Where(name => name.StartsWith("PCLCS.", StringComparison.Ordinal) ||
            name.StartsWith("System.Threading.", StringComparison.Ordinal) ||
            name.StartsWith("System.Reflection.Assembly::", StringComparison.Ordinal))
        .Distinct().Order().ToArray();
    if (mode == "metadata") {
        result["Resources"] = Resources(pe, reader);
        return result;
    }
    result["PublicApi"] = types.PublicApi().ToArray();
    result["Friends"] = new List<string>();
    foreach (var handle in assembly.GetCustomAttributes()) {
        var attribute = reader.GetCustomAttribute(handle);
        if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
        var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
        var type = types.Name(constructor.Parent);
        if (type is not ("System.Runtime.Versioning.TargetFrameworkAttribute" or "System.Runtime.Versioning.TargetPlatformAttribute"
            or "System.Runtime.CompilerServices.InternalsVisibleToAttribute" or "System.Reflection.AssemblyConfigurationAttribute")) continue;
        var blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1) throw new BadImageFormatException(type);
        string value = blob.ReadSerializedString()!;
        if (type.EndsWith("InternalsVisibleToAttribute", StringComparison.Ordinal)) ((List<string>)result["Friends"]!).Add(value);
        else result[type.Split('.').Last()] = value;
    }
    result["Sources"] = Sources(pe, Path.ChangeExtension(path, ".pdb"));
    return result;
}

static IEnumerable<string> ShellLiterals(MetadataReader reader) {
    // Only boundary markers, never dump unrelated literals from the product.
    var filter = new Regex(@"PCLLF\.(Classic|Modern|Presentation|WPF\.Core|Wpf\.Shared|Platform\.Windows)|src[/\\]Shared[/\\]Platform[/\\]Windows[/\\]|LivingPCL|pack://|;component/|Avalonia\.|System\.Windows\.|PresentationFramework|WindowsBase",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    for (var item = reader.GetNextHandle(default(UserStringHandle)); !item.IsNil; item = reader.GetNextHandle(item)) {
        var value = reader.GetUserString(item);
        if (filter.IsMatch(value)) yield return value;
    }
}

static Dictionary<string, string[]> Resources(PEReader pe, MetadataReader reader) {
    var resources = new Dictionary<string, string[]>();
    foreach (var handle in reader.ManifestResources) {
        var entry = reader.GetManifestResource(handle);
        string name = reader.GetString(entry.Name);
        resources[name] = [];
        if (!entry.Implementation.IsNil || !name.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase)) continue;
        var block = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress);
        int offset = checked((int)entry.Offset);
        var blob = block.GetReader(offset, block.Length - offset);
        using var values = new ResourceReader(new MemoryStream(blob.ReadBytes(blob.ReadInt32()), writable: false));
        var keys = values.GetEnumerator();
        var names = new List<string>();
        while (keys.MoveNext()) names.Add((string)keys.Key); // Never deserialize the values.
        resources[name] = names.Order(StringComparer.Ordinal).ToArray();
    }
    return resources;
}

static Dictionary<string, string> Sources(PEReader pe, string file) {
    using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(file));
    var pdb = provider.GetMetadataReader();
    var id = new BlobContentId(pdb.DebugMetadataHeader!.Id);
    var code = pe.ReadDebugDirectory().Single(e => e.Type == DebugDirectoryEntryType.CodeView);
    if (pe.ReadCodeViewDebugDirectoryData(code).Guid != id.Guid || code.Stamp != id.Stamp)
        throw new InvalidDataException("PDB does not belong to the inspected DLL: " + file);
    var sources = new Dictionary<string, string>();
    foreach (var handle in pdb.Documents) {
        var doc = pdb.GetDocument(handle);
        string name = pdb.GetString(doc.Name).Replace('\\', '/');
        if (!name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || name.Contains("/obj/")) continue;
        if (pdb.GetGuid(doc.HashAlgorithm) != new Guid("8829d00f-11b8-4213-878b-770e8597ac16"))
            throw new InvalidDataException("Expected SHA-256 source checksums: " + name);
        sources.Add(name, Convert.ToHexString(pdb.GetBlobBytes(doc.Hash)));
    }
    return sources;
}
