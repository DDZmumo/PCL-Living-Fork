// SPDX-License-Identifier: MPL-2.0
extern alias classicWpf;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using PCL;
using PCLLF.Wpf.Glass;

namespace PCLLF.Native.Facade.Tests;

// Inspect the actual uncompressed LF single-file image in place. Never execute the candidate
// or load its assemblies. The product's reader validates all manifest entries before use.
internal static class RenderingBundleChecks {
    private const string Runtime = "PCLLF.Native.pcllf_composition.dll";
    private const string Prefix = "PCLLF.Shaders.";
    internal static void Run(bool prototype) {
        string file = Environment.GetEnvironmentVariable("PCLLF_UI_BUNDLE") ?? "";
        if (!Path.IsPathFullyQualified(file) || !File.Exists(file))
            throw new ArgumentException("PCLLF_UI_BUNDLE must identify a local LF test executable.");
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var identity = ModernBundleIdentity.Read(file);
        Native.Check(identity.AssemblyName == "LivingPCL" && identity.Product == "PCL Living Fork", "Unexpected fixture product.");
        var assemblies = new[] { typeof(UiEffects).Assembly, typeof(classicWpf::PCLLF.Wpf.Glass.UiEffects).Assembly }
            .ToDictionary(a => a.GetName().Name + ".dll");
        var expected = new Dictionary<string, byte[]>();
        if (prototype) {
            var core = typeof(UiEffects).Assembly;
            foreach (var name in core.GetManifestResourceNames().Where(IsShader)) {
                using var resource = core.GetManifestResourceStream(name)!;
                using var copy = new MemoryStream();
                resource.CopyTo(copy);
                expected.Add(name, copy.ToArray());
            }
            Native.Check(expected.Count == 10 && expected.ContainsKey(Prefix + "ClassicWater.ps") && expected.ContainsKey(Prefix + "Tide.ps") && expected.ContainsKey(Prefix + "RailReveal.ps") &&
                expected.ContainsKey(Prefix + "MotionFade.ps") && expected.ContainsKey(Prefix + "BubbleDissolve.ps"), "Run the prototype check with the shader-enabled test fixture.");
            using var runtime = core.GetManifestResourceStream(Runtime) ?? throw new InvalidDataException("Missing Dev component.");
            using var image = new MemoryStream();
            runtime.CopyTo(image);
            expected.Add(Runtime, image.ToArray());
        }
        // Read the v6 entry spans from the already validated manifest, keeping the file locked for reading.
        input.Position = identity.HeaderOffset;
        using var reader = new BinaryReader(input);
        Native.Check(reader.ReadUInt32() == 6 && reader.ReadUInt32() == 0, "Unexpected bundle version.");
        int count = reader.ReadInt32();
        _ = reader.ReadString();
        input.Position += 5 * sizeof(long); // deps/config ranges and flags
        for (int i = 0; i < count; i++) {
            long offset = reader.ReadInt64(), size = reader.ReadInt64(), compressed = reader.ReadInt64();
            byte kind = reader.ReadByte();
            string entry = reader.ReadString();
            Native.Check(!Path.GetFileName(entry).Equals("ui_effects.dll", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(entry).Equals("pcllf_composition.dll", StringComparison.OrdinalIgnoreCase) &&
                !entry.EndsWith(".ps", StringComparison.OrdinalIgnoreCase), "Standalone test asset in launcher payload.");
            if (!assemblies.Remove(entry, out var reference)) continue;
            Native.Check(kind == 1 && compressed == 0 && size is > 0 and < 64 * 1024 * 1024, "Unexpected WPF assembly entry.");
            long position = input.Position;
            input.Position = offset;
            using var section = new PEReader(input, PEStreamOptions.LeaveOpen, (int)size);
            CheckResources(section, reference, expected);
            input.Position = position;
        }
        Native.Check(assemblies.Count == 0, "A WPF backend was omitted from the package.");
        Console.WriteLine($"PASS bundle product={identity.ProductVersion} both WPF assemblies, {expected.Count} Dev resources each, no loose bytecode or probe.");
    }

    private static bool IsShader(string value) => value.StartsWith(Prefix, StringComparison.Ordinal);

    private static void CheckResources(PEReader image, Assembly reference, Dictionary<string, byte[]> expected) {
        var metadata = image.GetMetadataReader();
        Native.Check(metadata.GetString(metadata.GetAssemblyDefinition().Name) == reference.GetName().Name, "Swapped WPF image.");
        var names = new HashSet<string>();
        foreach (var handle in metadata.ManifestResources) {
            var resource = metadata.GetManifestResource(handle);
            var name = metadata.GetString(resource.Name);
            Native.Check(!name.EndsWith("ui_effects.dll", StringComparison.OrdinalIgnoreCase), "Embedded test probe.");
            if (!IsShader(name) && name != Runtime) continue;
            Native.Check(names.Add(name) && resource.Implementation.IsNil, "Duplicate or external shader resource.");
            if (!expected.TryGetValue(name, out byte[]? bytes)) throw new InvalidDataException($"Unexpected {name}");
            var resources = image.PEHeaders.CorHeader!.ResourcesDirectory;
            var contents = image.GetSectionData(resources.RelativeVirtualAddress);
            int offset = checked((int)resource.Offset), length = checked(sizeof(int) + bytes.Length);
            Native.Check(offset >= 0 && offset <= resources.Size - length, "Invalid shader extent.");
            var data = contents.GetReader(offset, length);
            Native.Check(data.ReadInt32() == bytes.Length && data.ReadBytes(bytes.Length).AsSpan().SequenceEqual(bytes),
                "Shader bytes changed while packaging " + name);
        }
        Native.Check(names.SetEquals(expected.Keys), "Missing shader resources in " + reference.GetName().Name);
    }
}
