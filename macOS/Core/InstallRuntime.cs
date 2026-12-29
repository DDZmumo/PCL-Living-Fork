// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    // Same upstream index as LegacyJavaSelection. The legacy reader targets windows-x64.
    private const string RuntimeIndex = "https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
    private const string RuntimeJava = "jre.bundle/Contents/Home/bin/java";

    private sealed record RuntimePlan(List<InstallFile> Files, List<string> Directories,
        HashSet<string> Executables, Dictionary<string, string> Links);

    private static RuntimePlan ReadRuntimePlan(string stage, JObject entries) {
        if (entries.Count is 0 or > 4096) throw new InvalidDataException("Java 文件数量异常。");
        RuntimePlan plan = new([], [], [], []);
        List<MmcArchiveEntry> paths = [];
        foreach ((string relative, JToken? entry) in entries) {
            string path = Under(stage, relative);
            if (relative != "jre.bundle" && (!relative.StartsWith("jre.bundle/", StringComparison.Ordinal) ||
                entries[Path.GetDirectoryName(relative)!]?.Value<string>("type") != "directory"))
                throw new InvalidDataException("Java 清单中存在无效的目录。");

            switch (entry?.Value<string>("type")) {
                case "directory":
                    plan.Directories.Add(relative);
                    paths.Add(new(relative, IsDirectory: true));
                    break;
                case "file":
                    var file = InstallFile.From(relative, entry["downloads"]?["raw"]);
                    if (file.Size is null or <= 0 || !file.Url.StartsWith(
                        $"https://piston-data.mojang.com/v1/objects/{file.Sha1}/", StringComparison.Ordinal))
                        throw new InvalidDataException("Java 文件的来源或大小无效。");
                    plan.Files.Add(file);
                    if (entry.Value<bool>("executable")) plan.Executables.Add(relative);
                    paths.Add(new(relative, file.Size.Value));
                    break;
                case "link":
                    // A relative link may contain "..", but must resolve directly to
                    // a declared regular file, never another link or an external path.
                    string target = entry.Value<string>("target") ?? "";
                    if (target.Length == 0 || Path.IsPathRooted(target) || target.Contains('\\') ||
                        target.Contains(':') || target.Any(char.IsControl))
                        throw new InvalidDataException("Java 清单中存在无效的链接。");
                    string resolved = Path.GetFullPath(target, Path.GetDirectoryName(path)!);
                    string source = Path.GetRelativePath(stage, resolved);
                    if (target != Path.GetRelativePath(Path.GetDirectoryName(path)!, resolved) ||
                        entries[source]?.Value<string>("type") != "file" || Under(stage, source) != resolved)
                        throw new InvalidDataException("Java 链接没有指向包内文件。");
                    plan.Links.Add(relative, target);
                    paths.Add(new(relative));
                    break;
                default: throw new InvalidDataException("无法识别 Java 清单中的文件类型。");
            }
        }
        var diagnostics = MmcPackageReader.ValidateNamespace(paths, new MmcReadLimits {
            MaxArchiveBytes = 1024L * 1024 * 1024, MaxEntryBytes = 512L * 1024 * 1024
        });
        if (diagnostics.Any(d => d.Severity == MmcDiagnosticSeverity.Error) ||
            !plan.Executables.Contains(RuntimeJava) || entries["jre.bundle/Contents/Home/release"]?.Value<string>("type") != "file")
            throw new InvalidDataException("Java 文件清单无效。");
        return plan;
    }

    private static async Task<bool> RuntimeMatches(string folder, RuntimePlan plan, int major, CancellationToken token) {
        try {
            int count = 0;
            foreach (var directory in plan.Directories) {
                token.ThrowIfCancellationRequested();
                // Finder may create a .DS_Store in an otherwise intact runtime.
                foreach (var entry in new DirectoryInfo(Under(folder, directory)).EnumerateFileSystemInfos())
                    if (entry is not FileInfo { Name: ".DS_Store", LinkTarget: null }) count++;
            }
            if (count + 1 != plan.Files.Count + plan.Directories.Count + plan.Links.Count) return false;
            foreach (var (path, target) in plan.Links) {
                string parent = Under(folder, Path.GetDirectoryName(path)!);
                if (new FileInfo(Path.Combine(parent, Path.GetFileName(path))).LinkTarget != target) return false;
            }
            TransferMetrics.BeginBatch(plan.Files.Count);
            foreach (var file in plan.Files) {
                token.ThrowIfCancellationRequested();
                var existing = new FileInfo(Under(folder, file.Relative));
                if (!existing.Exists || existing.Length != file.Size ||
                    plan.Executables.Contains(file.Relative) && !existing.UnixFileMode.HasFlag(UnixFileMode.UserExecute))
                    return false;
                await using var stream = existing.OpenRead();
                if (Convert.ToHexStringLower(await SHA1.HashDataAsync(new TransferMetrics.Reader(stream), token)) != file.Sha1) return false;
                TransferMetrics.FileDone();
            }
            return ReadJava(Under(folder, RuntimeJava))?.major == major;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    static async Task<object> InstallRuntime(JObject input, CancellationToken token) {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        switch (input.Value<string>("action")) {
            case "inspect": return ReadRuntime(input.Value<string>("path") ?? "") ??
                throw new IOException("所选文件不是可用的 macOS ARM64 或 Intel 版 Java。");
            case "catalog": return await RuntimeCatalog(input,token);
            case "package": return await RuntimePackage(input,token);
            case "removal": return ManagedRuntimeLocation(input);
            case null: case "mojang": break;
            default: throw new IOException("不支持的 Java 管理操作。");
        }
        string root = Root(input);
        int major = input.Value<int>("major");
        string component = major switch {
            17 => "java-runtime-gamma", 21 => "java-runtime-delta", 25 => "java-runtime-epsilon",
            _ => throw new IOException("请选择 Java 17、21 或 25。")
        };
        Report($"读取 Java {major} 的官方清单", 0.01);
        var index = InstallJson(await InstallText(RuntimeIndex, token));
        var item = index["mac-os-arm64"]?[component]?.First;
        if (item?["version"]?.Value<string>("name")?.Split('.')[0] != major.ToString())
            throw new IOException("Mojang 暂未提供对应的 Apple 芯片版 Java。");
        var manifest = InstallFile.From("manifest.json", item["manifest"]);
        if (manifest.Url != $"https://piston-meta.mojang.com/v1/packages/{manifest.Sha1}/manifest.json" ||
            manifest.Size is null or <= 0 or > 4 * 1024 * 1024)
            throw new InvalidDataException("Java 官方清单地址或大小无效。");
        var text = await InstallText(manifest.Url, token, manifest.Sha1, (int)manifest.Size.Value);
        if (InstallJson(text)["files"] is not JObject entries) throw new InvalidDataException("缺少 Java 文件列表。");

        string prefix = $"java-{major}-{manifest.Sha1}";
        string stage = Under(root, $".pcl-java-{Guid.NewGuid():N}");
        var plan = ReadRuntimePlan(stage, entries);
        foreach (var existing in Directory.EnumerateDirectories(root, prefix + "*")) {
            if (await RuntimeMatches(existing, plan, major, token)) {
                Report($"已验证 Java {major}", 1);
                return new { path = Under(existing, RuntimeJava) };
            }
        }

        boundDirectory?.Verify();
        Directory.CreateDirectory(stage);
        try {
            foreach (string directory in plan.Directories) Directory.CreateDirectory(Under(stage, directory));
            await MaterializeFiles(stage, plan.Files, $"下载 Java {major}（Apple 芯片）", 0.04, 0.95, token);
            foreach (string file in plan.Executables) {
                string path = Under(stage, file);
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
            foreach (var (path, target) in plan.Links) File.CreateSymbolicLink(Under(stage, path), target);

            Report("验证 Java 运行环境", 0.96);
            if (!await RuntimeMatches(stage, plan, major, token)) throw new InvalidDataException("Java 运行环境不完整或架构不符。");
            // A damaged runtime might still be in use. Publish a fresh copy alongside it.
            string name = Path.Exists(Path.Combine(root, prefix)) ? $"{prefix}-{Guid.NewGuid():N}" : prefix;
            string destination = Under(root, name);
            token.ThrowIfCancellationRequested();
            PublishDirectory(stage, destination);
            Report($"Java {major} 安装完成", 1);
            return new { path = Under(destination, RuntimeJava) };
        } finally {
            boundDirectory?.Verify();
            if (Directory.Exists(stage) && new DirectoryInfo(stage).LinkTarget == null) Directory.Delete(stage, true);
        }
    }
}
