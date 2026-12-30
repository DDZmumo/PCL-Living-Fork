// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using PCL;

// Inspect the embedded modules without loading the WPF runtime or resolving
// assembly names against the build directory.
internal static class BundleFrontends
{
    internal sealed record BuildProfile(string Version, int VersionCode, int BuildType, bool Prerelease,
        string DisplayName, string RegistryFolder, string SourceBranch, bool Prompt, bool Notes);
    internal sealed record Proof(string Name, string Sha256, string[] WpfKeys, int PackAssets, BuildProfile Profile);

    private sealed record Frontend(string Name, string Presentation, string Controls, params string[] AdditionalPages)
    {
        internal string[] Modules => [Name, Presentation, Controls];
    }

    private static readonly Frontend Modern = new("PCLLF.Modern", "PCLLF.Presentation", "PCLLF.WPF.Core");
    private static readonly Frontend Classic = new("PCLLF.Classic", "PCLLF.Classic.Presentation", "PCLLF.Classic.WPF.Core",
        "applicationresources.baml", "glass/sharedpresentationresources.baml");
    private static readonly string[] Payloads = ["Custom", "ForgeInstaller", "Help", "libwebp64", "Transformer"];
    private static readonly string[] CommonPages = ["application.baml", "formmain.baml", "themes/generic.baml", "glass/glasslauncherview.baml",
        "glass/glasspresentationresources.baml", "images/branding/pcllf.logo.baml"];
    private static readonly string[] CommonAssets = ["resources/font.ttf", "images/branding/livingpcl.ico",
        "images/branding/defaultbackground.png", "images/branding/defaultbackgroundnight.png", "images/heads/ltcat.jpg",
        "images/links/prism.png", "images/agent/livingavatar.png", "images/blocks/grass.png", "images/crash/face.png",
        "licenses/thirdparty.txt"];

    internal static Proof[] Verify(string path, string mode, ModernBundleIdentity.Identity identity,
        IReadOnlySet<string> files, MetadataReader host)
    {
        var hostTypes = host.TypeDefinitions.Select(host.GetTypeDefinition)
            .Where(type => type.GetDeclaringType().IsNil && host.GetString(type.Namespace) == "PCL")
            .Select(type => host.GetString(type.Name)).ToHashSet(StringComparer.Ordinal);
        if (!hostTypes.IsSupersetOf(["LauncherEntryPoint", "BuildCredentials", "ModernBundleIdentity"]) ||
            hostTypes.Contains("FormMain"))
            throw new InvalidDataException("The host does not own the expected launcher entry and release helpers.");
        var hostReferences = References(host);
        if (!hostReferences.IsSupersetOf(["PCLLF.Wpf.Shared", "PCLCS", "PCLLF.Platform.Windows"]))
            throw new InvalidDataException("Missing shared host dependencies.");
        var selected = Layout(mode, files, hostReferences);
        var proofs = new List<Proof>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var frontend in selected)
        {
            var opposite = frontend == Modern ? Classic : Modern;
            foreach (string module in frontend.Modules)
            {
                byte[] bytes = ModernBundleIdentity.ReadBundledAssembly(path, module + ".dll");
                if (module != frontend.Name && bytes.Length > 16 * 1024 * 1024)
                    throw new InvalidDataException("Oversized bundled UI dependency: " + module);
                using var image = new MemoryStream(bytes, writable: false);
                using var pe = new PEReader(image);
                var metadata = pe.GetMetadataReader();
                if (pe.PEHeaders.CorHeader?.EntryPointTokenOrRelativeVirtualAddress != 0 ||
                    !metadata.IsAssembly || metadata.GetString(metadata.GetAssemblyDefinition().Name) != module ||
                    metadata.GetString(metadata.GetModuleDefinition().Name) != module + ".dll")
                    throw new InvalidDataException("Invalid frontend library identity: " + module);
                var references = References(metadata);
                if (references.Contains("LivingPCL") || references.Overlaps(opposite.Modules))
                    throw new InvalidDataException("Frontend references the host or the opposite frontend: " + module);
                if (module != frontend.Name) continue;
                if (!references.IsSupersetOf([frontend.Controls, frontend.Presentation, "PCLCS", "PCLLF.Wpf.Shared"]))
                    throw new InvalidDataException("Missing frontend dependencies: " + module);

                var profile = ReadProfile(metadata);
                if (profile.Version != identity.ProductVersion || profile.DisplayName != identity.Product ||
                    profile.RegistryFolder != "PCLDebug" || profile.SourceBranch != "OpenSource" ||
                    (proofs.Count != 0 && proofs[0].Profile != profile))
                    throw new InvalidDataException("Inconsistent bundled frontend release metadata: " + module);

                string[] required = [.. CommonPages, .. frontend.AdditionalPages, .. CommonAssets];
                int assets = CheckResources(pe, metadata, module + ".g.resources", required, hashes, pack: true);
                CheckResources(pe, metadata, "PCL.Resources.resources", Payloads, hashes, pack: false);
                proofs.Add(new Proof(module, Convert.ToHexStringLower(SHA256.HashData(bytes)), required, assets, profile));
            }
        }
        return proofs.ToArray();
    }

    private static HashSet<string> References(MetadataReader reader) => reader.AssemblyReferences
        .Select(handle => reader.GetString(reader.GetAssemblyReference(handle).Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Frontend[] Layout(string mode, IReadOnlySet<string> files, HashSet<string> hostReferences)
    {
        Frontend[] selected = mode switch
        {
            "ModernOnly" => [Modern],
            "ClassicOnly" => [Classic],
            "Both" => [Modern, Classic],
            _ => throw new InvalidDataException("Unknown frontend selection: " + mode)
        };
        foreach (var frontend in new[] { Modern, Classic })
        {
            bool included = selected.Contains(frontend);
            if (hostReferences.Contains(frontend.Name) != included ||
                hostReferences.Contains(frontend.Controls) || hostReferences.Contains(frontend.Presentation))
                throw new InvalidDataException("Host references disagree with " + mode + ": " + frontend.Name);
            foreach (string module in frontend.Modules)
            {
                string file = module + ".dll";
                bool present = files.Contains(file);
                if (present != included || files.Any(path => path != file &&
                    string.Equals(Path.GetFileName(path), file, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Unexpected or missing bundled module for " + mode + ": " + file);
            }
        }
        return selected;
    }

    private static BuildProfile ReadProfile(MetadataReader metadata)
    {
        var types = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
            .Where(type => type.GetDeclaringType().IsNil && metadata.GetString(type.Namespace) == "PCL")
            .ToDictionary(type => metadata.GetString(type.Name), StringComparer.Ordinal);
        object Constant(string type, string field)
        {
            if (!types.TryGetValue(type, out var definition)) throw new InvalidDataException("Missing type: " + type);
            foreach (var handle in definition.GetFields())
            {
                var item = metadata.GetFieldDefinition(handle);
                if (metadata.GetString(item.Name) != field) continue;
                if (item.GetDefaultValue().IsNil) break;
                var value = metadata.GetConstant(item.GetDefaultValue());
                byte[] raw = metadata.GetBlobBytes(value.Value);
                return value.TypeCode switch
                {
                    ConstantTypeCode.String => Encoding.Unicode.GetString(raw),
                    ConstantTypeCode.Int32 when raw.Length == 4 => BinaryPrimitives.ReadInt32LittleEndian(raw),
                    ConstantTypeCode.Boolean when raw.Length == 1 => raw[0] != 0,
                    _ => throw new InvalidDataException("Unexpected constant type: " + type + "." + field)
                };
            }
            throw new InvalidDataException("Missing frontend constant: " + type + "." + field);
        }
        return new BuildProfile((string)Constant("ModBase", "VersionBaseName"), (int)Constant("ModBase", "VersionCode"),
            (int)Constant("ModBase", "BuildType"), (bool)Constant("ModBase", "ReleaseBaselineIsPrerelease"),
            (string)Constant("ModBase", "LauncherDisplayName"), (string)Constant("ModSecret", "RegFolder"),
            (string)Constant("ModSecret", "VersionBranchMain"), types.ContainsKey("ReleaseNotesPromptView"), types.ContainsKey("ReleaseNotesView"));
    }

    private static int CheckResources(PEReader pe, MetadataReader metadata, string resourceName, string[] required,
        Dictionary<string, string> hashes, bool pack)
    {
        var resource = metadata.ManifestResources.Select(metadata.GetManifestResource)
            .Single(row => row.Implementation.IsNil && metadata.GetString(row.Name) == resourceName);
        var directory = pe.PEHeaders.CorHeader!.ResourcesDirectory;
        var data = pe.GetSectionData(directory.RelativeVirtualAddress).GetReader(0, directory.Size);
        data.Offset = checked((int)resource.Offset);
        int length = data.ReadInt32();
        if (length <= 0 || length > data.RemainingBytes) throw new InvalidDataException("Invalid resource size: " + resourceName);
        using var raw = new MemoryStream(data.ReadBytes(length), writable: false);
        using var reader = new ResourceReader(raw);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var cursor = reader.GetEnumerator();
        while (cursor.MoveNext())
            if (!keys.Add((string)cursor.Key)) throw new InvalidDataException("Duplicate key in " + resourceName);
        if (!keys.IsSupersetOf(required) || (!pack && keys.Count != required.Length))
            throw new InvalidDataException("Unexpected keys in " + resourceName + ". Missing: " + string.Join(", ", required.Except(keys)));

        int assets = 0;
        foreach (string key in keys)
        {
            // Read only the raw length-prefixed payload. No deserialization of
            // XAML, Stream subclasses or external user-defined resource types.
            reader.GetResourceData(key, out string kind, out byte[] bytes);
            if (kind != (pack ? "ResourceTypeCode.Stream" : "ResourceTypeCode.ByteArray") ||
                bytes.Length <= 4 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != bytes.Length - 4)
                throw new InvalidDataException("Invalid embedded payload: " + key);
            if (key.EndsWith(".baml", StringComparison.Ordinal)) continue;
            assets++;
            string digest = Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(4)));
            if (!hashes.TryAdd(key, digest) && hashes[key] != digest)
                throw new InvalidDataException("Shared payload differs between frontends: " + key);
        }
        return assets;
    }

    internal static void VerifyLayoutPolicy()
    {
        int passed = 0;
        foreach (string mode in new[] { "ModernOnly", "ClassicOnly", "Both" })
        {
            var selected = new[] { Modern, Classic }.Where(ui => mode != (ui == Modern ? "ClassicOnly" : "ModernOnly")).ToArray();
            var files = selected.SelectMany(ui => ui.Modules).Select(name => name + ".dll").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var references = selected.Select(ui => ui.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!Layout(mode, files, references).SequenceEqual(selected)) throw new InvalidOperationException("Wrong frontend selection.");
            passed++;
            void Reject(HashSet<string> candidates, HashSet<string> imports)
            {
                try { _ = Layout(mode, candidates, imports); }
                catch (InvalidDataException) { passed++; return; }
                throw new InvalidOperationException("Invalid frontend inventory was accepted: " + mode);
            }
            Reject([.. files.Skip(1)], references);
            Reject(files, [.. references.Skip(1)]);
            Reject(files, [.. references, selected[0].Presentation]);
            Reject([.. files, "extra/" + files.First()], references);
            if (selected.Length == 1)
            {
                var other = selected[0] == Modern ? Classic : Modern;
                foreach (string name in other.Modules) Reject([.. files, name + ".dll"], references);
            }
        }
        Console.WriteLine($"PASS {passed} frontend bundle layout checks on synthetic inventories.");
    }
}
