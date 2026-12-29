// SPDX-License-Identifier: MPL-2.0
using System.Formats.Tar;
using System.IO.Compression;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static async Task ExtractJavaArchive(string stage,string path,JavaRuntimePackage package,CancellationToken token) {
        // Keep archive paths in a separate namespace. Only the single verified
        // runtime is published, never a bootstrap script or a sibling payload.
        string extracted = Directory.CreateDirectory(Under(stage,".unpack")).FullName;
        var names = new HashSet<string>(CaseSensitive(stage) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        List<(string Path,string Target)> links = [];
        List<string> candidates = [];
        byte[] buffer = new byte[65536];
        long total = 0;
        await using var archive = File.OpenRead(path);
        await using var gzip = new GZipStream(new TransferMetrics.Reader(archive),CompressionMode.Decompress);
        await using var reader = new TarReader(gzip);
        while (await reader.GetNextEntryAsync(copyData:false,cancellationToken:token) is { } entry) {
            token.ThrowIfCancellationRequested();
            string name = entry.Name.TrimEnd('/');
            if (name.StartsWith("./",StringComparison.Ordinal)) name = name[2..];
            if (name == "." && entry.EntryType == TarEntryType.Directory) continue;
            if (name.Length is 0 or > 4096 || name.Count(c=>c=='/') > 80 || !names.Add(name.Normalize()) ||
                names.Count > 32768 || entry.Length is < 0 or > (512L<<20) || (total += entry.Length) > (2L<<30))
                throw new InvalidDataException("Java 安装包的路径重复或超出安全限制。");
            string destination = Under(extracted,name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            switch (entry.EntryType) {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(destination);
                    break;
                case TarEntryType.SymbolicLink:
                    if (entry.LinkName.Length is 0 or > 4096 || Path.IsPathRooted(entry.LinkName) ||
                        entry.LinkName.Contains('\\') || entry.LinkName.Contains(':') || entry.LinkName.Any(char.IsControl))
                        throw new InvalidDataException("Java 安装包内包含无效链接。");
                    links.Add((destination,entry.LinkName));
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    await using (var output = new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true)) {
                        if (entry.DataStream is { } data) {
                            while (true) {
                                int count = await data.ReadAsync(buffer,token);
                                if (count == 0) break;
                                if (output.Position+count > entry.Length) throw new InvalidDataException("Java 文件长度无效。");
                                await output.WriteAsync(buffer.AsMemory(0,count),token);
                                TransferMetrics.Write(count);
                            }
                        }
                        if (output.Position != entry.Length) throw new InvalidDataException("Java 安装包不完整。");
                    }
                    if (!OperatingSystem.IsWindows()) {
                        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                        if ((entry.Mode & UnixFileMode.UserExecute) != 0) mode |= UnixFileMode.UserExecute;
                        File.SetUnixFileMode(destination,mode);
                    }
                    if (name.EndsWith("/bin/java",StringComparison.Ordinal) || name == "bin/java") candidates.Add(destination);
                    break;
                default: throw new InvalidDataException("Java 安装包内包含不支持的文件类型。");
            }
        }
        // A JDK 8 can also contain an embedded JRE. Pick the top-level Home
        // whose own release metadata accompanies its bin/java.
        var homes = candidates.Select(candidate=>Path.GetDirectoryName(Path.GetDirectoryName(candidate)!)!)
            .Where(home=>File.Exists(Under(home,"release"))).ToArray();
        if (homes.Length != 1) throw new InvalidDataException("安装包缺少唯一、完整的 Java Home。");
        var home = new DirectoryInfo(homes[0]);
        bool bundled = home.Name == "Home" && home.Parent?.Name == "Contents" && home.Parent.Parent != null;
        string origin = bundled ? home.Parent!.Parent!.FullName : home.FullName;
        if (origin != extracted) Boundary(extracted,origin);
        // Defer all symlinks until after extraction. A link can only point to
        // a regular file in the same bundle, never another link or an ancestor.
        foreach (var (link,target) in links) {
            token.ThrowIfCancellationRequested();
            string final = Path.GetFullPath(target,Path.GetDirectoryName(link)!);
            Boundary(origin,link);
            Boundary(origin,final);
            if (!File.Exists(final) || Path.Exists(link) || target != Path.GetRelativePath(Path.GetDirectoryName(link)!,final))
                throw new InvalidDataException("Java 安装包链接没有指向同一运行环境中的文件。");
        }
        foreach (var (link,target) in links) File.CreateSymbolicLink(link,target);
        string install = Under(stage,bundled ? "jre.bundle":"jre.bundle/Contents/Home");
        Directory.CreateDirectory(Path.GetDirectoryName(install)!);
        Directory.Move(origin,install);
        if (Directory.Exists(extracted)) Directory.Delete(extracted,true);
        var runtime = ReadRuntime(Under(stage,RuntimeJava));
        if (runtime == null || runtime.architecture != package.Architecture || runtime.major != package.MajorVersion ||
            runtime.packageType != package.PackageType || !RuntimeVersionMatches(runtime,package))
            throw new InvalidDataException("下载的 Java 版本、架构或包类型与所选信息不符。");
    }

    private static bool RuntimeVersionMatches(MacJava installed,JavaRuntimePackage advertised) {
        static string Normalize(string version) {
            string value = version.StartsWith("1.",StringComparison.Ordinal) ? version[2..] : version;
            return value.Split('+','-')[0].Replace('_','.');
        }
        string actual = Normalize(installed.version);
        string expected = Normalize(advertised.Version);
        if (actual == expected) return true;
        // Semeru adds its own build counter to JAVA_VERSION. Foojay lists
        // 21.0.13 for a Semeru/OpenJ9 bundle reporting 21.0.13.0.3.
        string prefix = expected+".0.";
        return advertised.Distribution == "semeru" && installed.openJ9 &&
            installed.vendor?.StartsWith("IBM",StringComparison.Ordinal) == true &&
            actual.StartsWith(prefix,StringComparison.Ordinal) && actual.Length > prefix.Length &&
            actual[prefix.Length..].All(char.IsAsciiDigit);
    }
}
