// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// Reserved layout, independent of the directory chosen by the pack author.
// The archive can specify a display name, never a path, command or profile.
public sealed partial class DesktopBundle
{
    internal const string Folder = "PCLLF-Pack";
    internal const string Archive = "content.mrpack";
    internal const string Descriptor = "bundle.json";
    private readonly StandalonePayload launcher;
    private readonly string archive;
    private readonly string digest;
    private readonly string? policy;
    private readonly DirectoryBinding binding;
    public string Name { get; }
    public string Version { get; }
    public string Entry => StandalonePayload.Entry(launcher.Rid);
    public bool Restricted => policy != null;
    public ModpackPolicy? ReadRules() => policy == null ? null : ModpackPolicy.Parse(policy);
    internal string Identity { get; }
    internal string ProfileKey { get; }

    internal static DesktopBundle? Read(string directory, string? rid)
    {
        string? folder = rid == "osx-arm64" ? StandalonePayload.MacCompanion(directory) : Child(directory, Folder);
        if (folder == null) return null;
        if (rid != "osx-arm64" && !Directory.Exists(folder) && !File.Exists(folder)) return null;
        CloneService.NoLinks(folder);
        return new(folder, new StandalonePayload(directory, rid));
    }

    private DesktopBundle(string folder, StandalonePayload launcher)
    {
        this.launcher = launcher;
        binding = DirectoryBinding.Capture(folder);
        var document = StandalonePayload.ReadObject(Child(folder, Descriptor), 4096);
        if (document.Count != 6 || document["schema"]?.Type != JTokenType.Integer || (int?)document["schema"] != 1 ||
            document["rid"]?.Type != JTokenType.String || (string?)document["rid"] != launcher.Rid ||
            document["name"]?.Type != JTokenType.String || (string?)document["name"] is not { } name ||
            document["version"]?.Type != JTokenType.String || (string?)document["version"] is not { Length: > 0 and <= 64 } version ||
            string.IsNullOrWhiteSpace(version) || version.Any(char.IsControl) ||
            document["sha256"]?.Type != JTokenType.String || (string?)document["sha256"] is not { } hash ||
            !StandalonePayload.Digest(hash) || document["policy"]?.Type is not (JTokenType.Null or JTokenType.String))
            throw new InvalidDataException("随包启动器的包身份不完整或平台不匹配。");
        InstanceInstaller.ValidateName(Leaf(name));
        Name = name;
        Version = version;
        digest = hash.ToLowerInvariant();
        archive = Child(folder, Archive);
        string rules = Child(folder, ModpackPolicy.FileName);
        if ((string?)document["policy"] is { } expected)
        {
            var bytes = ExportCatalog.ReadBounded(rules, 65536);
            if (expected != Convert.ToHexStringLower(SHA256.HashData(bytes))) throw new InvalidDataException("随包权限文件校验不一致。");
            policy = ModpackPolicy.Parse(new UTF8Encoding(false, true).GetString(bytes)).Serialize();
        }
        else if (Path.Exists(rules)) throw new InvalidDataException("发现未声明的随包权限文件。");
        static string Key(string data) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
        Identity = Key($"{Name}\n{Version}\n{digest}\n{policy}");
        string path = OperatingSystem.IsWindows() ? binding.PhysicalPath.ToUpperInvariant() : binding.PhysicalPath;
        ProfileKey = Key(path + "\n" + Identity)[..32];
    }

    // Work on the bytes we verified. Reopening the file in the unpacked
    // distribution after verification would allow a different file to slip in.
    internal async Task CopyVerifiedAsync(Stream target, IProgress<Transfer> progress, CancellationToken ct)
    {
        binding.Validate();
        await launcher.VerifyAsync(null, progress, ct).ConfigureAwait(false);
        progress.Report(Transfer.Phase("校验整合包内容…"));
        binding.Validate();
        if (Child(binding.LogicalPath, Archive) != archive) throw new IOException("整合包路径已改变。");
        using var source = LauncherWorkspace.OpenRegularFile(archive);
        if (source.Length is <= 0 or > (5L << 30) ||
            await StandalonePayload.CopyAndHash(source, target, ct).ConfigureAwait(false) != digest)
            throw new InvalidDataException("随包整合包校验失败，请重新解压。");
        binding.Validate();
    }
}
