// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// The source of truth is the published standalone manifest. Never enumerate
// the launcher directory — it can contain arbitrary user data and other apps.
internal sealed partial class StandalonePayload
{
    internal static string? CurrentRid => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 when OperatingSystem.IsWindows() => "win-x64",
        Architecture.X64 when OperatingSystem.IsLinux() => "linux-x64",
        Architecture.Arm64 when OperatingSystem.IsMacOS() => "osx-arm64",
        _ => null
    };
    internal static string Entry(string rid) => rid switch
    {
        "win-x64" => "PCLLF.Desktop.Windows.exe", "linux-x64" => "PCLLF.Linux", "osx-arm64" => MacHost,
        _ => throw new InvalidDataException("需要 Windows、Linux x64 独立版或 Apple Silicon 本地测试版。")
    };
    internal const string Manifest = "preview.json";
    internal const string Folder = "PCLLF/";
    private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
    private readonly string directory;
    internal string Rid { get; }
    internal int Count => files.Count;
    internal string Description => $"{Rid} · 启动器、运行库和许可共 {Count} 个文件" +
        (Mac ? "，仅用于本地测试，请将应用和 PCLLF-Pack 文件夹留在一起" : "");

    private static bool Notice(string path) =>
        path is "LICENCE" or "NOTICE.md" or "LICENSE-MPL-2.0.txt" or "THIRD-PARTY-NOTICES.md" ||
        path.StartsWith("licenses/", StringComparison.Ordinal) && (path == "licenses/manifest.json" ||
            Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".md" || Path.GetFileName(path) is "LICENSE" or ".gitattributes");

    private static bool Shippable(string path, string entry, string assembly)
    {
        if (path.Length is 0 or > 220 || path.Any(c => char.IsControl(c) || c is '\\' or ':' or '*' or '?' or '|' or '<' or '>' or '"') ||
            path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.'))) return false;
        if (entry == MacHost) return AppFile(path);
        if (Notice(path)) return true;
        if (path.Contains('/')) return false;
        return path == entry || path == assembly + ".deps.json" || path == assembly + ".runtimeconfig.json" ||
            path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            (entry == "PCLLF.Linux" ? path.EndsWith(".so", StringComparison.Ordinal) || path is "createdump" or "PCLLF.png"
                : path == "createdump.exe");
    }

    internal static JObject ReadObject(string file, int limit) => ReadObject(ExportCatalog.ReadBounded(file, limit));

    private static JObject ReadObject(byte[] bytes)
    {
        var json = new UTF8Encoding(false, true).GetString(bytes);
        using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 8 };
        var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (reader.Read()) throw new InvalidDataException("清单包含多余内容。");
        return result;
    }

    internal static bool Digest(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    internal StandalonePayload(string directory, string? rid)
    {
        Rid = rid ?? throw new InvalidDataException("当前平台不支持随包分发。请选择仅整合包。");
        string entry = Entry(Rid);
        string assembly = Rid == "win-x64" ? Path.GetFileNameWithoutExtension(entry) : entry;
        this.directory = Mac ? AppRoot(directory) : Path.GetFullPath(directory);
        CloneService.NoLinks(directory);
        byte[] manifest = ExportCatalog.ReadBounded(Child(directory, Manifest), 1 << 20);
        var source = ReadObject(manifest);
        if (Mac)
        {
            // The app manifest is copied verbatim. Reject extension fields and
            // comments rather than exporting data outside the distribution schema.
            try
            {
                using var strict = System.Text.Json.JsonDocument.Parse(manifest, new() { MaxDepth = 8 });
                if (source.Count != 5) throw new InvalidDataException("应用清单包含额外字段。");
            }
            catch (System.Text.Json.JsonException e) { throw new InvalidDataException("应用清单无效。", e); }
            originalAppManifest = manifest;
        }
        if ((string?)source["product"] != "org.pcllf.ModernPreview" || (string?)source["channel"] != "preview" ||
            (string?)source["mode"] != (Mac ? "app" : "standalone") || (string?)source["rid"] != Rid ||
            source["files"] is not JObject { Count: > 0 and <= 2048 } list)
            throw new InvalidDataException("请使用与当前系统匹配的独立预览版分发包。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list.Properties())
        {
            var name = item.Name;
            if (!names.Add(name.Normalize())) throw new InvalidDataException("启动器清单包含重名路径。");
            // The preview installer manages a different profile and upgrade channel.
            if (name is "install.py" or "README.md" or "docs/INSTALL.md" or "docs/PHASE4-PROGRESS.md") continue;
            if (!Shippable(name, entry, assembly) || item.Value.Type != JTokenType.String || !Digest((string?)item.Value))
                throw new InvalidDataException("启动器分发清单包含非运行文件或无效校验值。");
            files.Add(name, ((string)item.Value!).ToLowerInvariant());
        }
        string[] required = [entry, assembly + ".dll", assembly + ".deps.json", assembly + ".runtimeconfig.json",
            "PCLLF.Desktop.Backend.dll", "PCLLF.Avalonia.Modern.dll", "PCLCS.dll", "Avalonia.Base.dll",
            "System.Private.CoreLib.dll", Rid == "win-x64" ? "coreclr.dll" : Mac ? "libcoreclr.dylib" : "libcoreclr.so"];
        string[] notices = ["LICENCE", "LICENSE-MPL-2.0.txt", "NOTICE.md", "THIRD-PARTY-NOTICES.md",
            "licenses/THIRD-PARTY-NOTICES.txt", "licenses/HarmonyOS-Sans.txt", "licenses/manifest.json"];
        if (required.Any(name => !files.ContainsKey(Mac ? MacRuntime + name : name)) ||
            notices.Any(name => !files.ContainsKey(Mac ? MacResources + name : name)) ||
            Mac && (!files.ContainsKey("Contents/Info.plist") || !files.ContainsKey(MacResources + "PCLLF.icns") ||
                !files.ContainsKey(MacRuntime + "libAvaloniaNative.dylib") || !files.ContainsKey(MacRuntime + "libhostfxr.dylib")))
            throw new InvalidDataException("启动器、运行时或许可文件不全。");
    }

    internal static async Task<string> CopyAndHash(Stream source, Stream target, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        int n;
        while ((n = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, n);
            await target.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal async Task VerifyAsync(ZipArchive? archive, IProgress<Transfer> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (archive != null) CheckExportable();
        var prefix = Mac ? Folder + PackApp + "/" : Folder;
        int index = 0;
        long left = 1L << 30;
        foreach (var (name, expected) in files)
        {
            ct.ThrowIfCancellationRequested();
            string path = Child(directory, name);
            if (archive != null && Mac) CheckQuarantine(path);
            using var file = LauncherWorkspace.OpenRegularFile(path);
            if (file.Length > 384L << 20 || (left -= file.Length) < 0) throw new InvalidDataException("启动器文件过大。");
            var entry = archive?.CreateEntry(prefix + name, CompressionLevel.Fastest);
            if (entry != null && (Rid == "linux-x64" && name is "PCLLF.Linux" or "createdump" ||
                Mac && name is MacRuntime + MacHost or MacRuntime + "createdump"))
                entry.ExternalAttributes = unchecked((int)0x81ed0000); // regular file, 0755
            using var output = entry?.Open();
            if (await CopyAndHash(file, output ?? Stream.Null, ct).ConfigureAwait(false) != expected)
                throw new InvalidDataException("启动器分发文件校验失败，请重新解压原始独立版。");
            if (++index % 5 == 0 || index == files.Count)
                progress.Report(new(index, Count, "校验随包启动器") { Stage = "校验随包启动器", CountsFiles = true, RemainingFiles = Count - index });
        }
        if (archive == null) return;
        if (Mac)
        {
            CheckExportable();
            using var appWriter = archive.CreateEntry(prefix + MacRuntime + Manifest).Open();
            await appWriter.WriteAsync(originalAppManifest!, ct).ConfigureAwait(false);
            return;
        }
        var manifest = new { product = "org.pcllf.ModernPreview", rid = Rid, channel = "preview", mode = "standalone", files };
        using var writer = archive.CreateEntry(Folder + Manifest).Open();
        await writer.WriteAsync(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(manifest)), ct).ConfigureAwait(false);
    }
}
