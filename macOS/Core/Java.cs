// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed class MissingJava(string message) : IOException(message);
    private sealed record MacJava(string path, string version, int major, string? vendor = null, bool openJ9 = false,
        string architecture = "arm64", string packageType = "jre", string? stamp = null);

    // Never execute candidates to discover their version, even for a user-selected JDK.
    private static MacJava? ReadJava(string candidate) => ReadRuntime(candidate) is { architecture: "arm64" } value ? value : null;

    private static MacJava? ReadRuntime(string candidate) {
        if (!Path.IsPathFullyQualified(candidate) || OperatingSystem.IsWindows()) return null;
        try {
            string path = Path.GetFullPath(candidate);
            if (Directory.Exists(path)) {
                if (Directory.Exists(Path.Combine(path, "Contents", "Home")))
                    path = Path.Combine(path, "Contents", "Home");
                path = Path.Combine(path, "bin", "java");
            }
            var executable = new FileInfo(path);
            if (!executable.Exists || executable.Name != "java") return null;
            // Homebrew's opt path and macOS JDK bundles may link an ancestor rather
            // than bin/java itself. Check release and launch from the same physical JDK.
            for (var dir = executable.Directory; dir != null; dir = dir.Parent) {
                if (dir.ResolveLinkTarget(true) is not { } bundle) continue;
                executable = new FileInfo(Path.Combine(bundle.FullName, Path.GetRelativePath(dir.FullName, path)));
                break;
            }
            if (executable.ResolveLinkTarget(true) is FileInfo target) executable = target;
            if (executable.Name != "java" || executable.Directory?.Name != "bin" || executable.Directory.Parent is not { } home ||
                (executable.UnixFileMode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0 ||
                ExecutableArchitecture(executable) is not string architecture) return null;

            var release = new FileInfo(Path.Combine(home.FullName, "release"));
            if (!release.Exists || release.LinkTarget != null || release.Length is <= 0 or > 131072) return null;
            string? version = null, vendor = null;
            bool openJ9 = false;
            foreach (string line in File.ReadLines(release.FullName)) {
                int split = line.IndexOf('=');
                if (split < 1) continue;
                string value = line[(split + 1)..].Trim().Trim('"');
                switch (line[..split]) {
                    case "JAVA_VERSION": version = value; break;
                    case "JVM_VARIANT" or "JAVA_VM_NAME" or "IMPLEMENTOR_VERSION" when value.Contains("openj9",StringComparison.OrdinalIgnoreCase):
                        openJ9 = true; break;
                    case "IMPLEMENTOR" when value.Length is > 0 and <= 120 && !value.Any(char.IsControl):
                        vendor = value.Trim();
                        break;
                    case "OS_ARCH" when architecture == "arm64" && value is not ("aarch64" or "arm64"): return null;
                    case "OS_ARCH" when architecture == "x64" && value is not ("x86_64" or "amd64" or "x64"): return null;
                    case "OS_NAME" when value is not ("Darwin" or "Mac OS X" or "macOS"): return null;
                }
            }
            if (version is null || !Regex.IsMatch(version, @"\A[0-9][a-zA-Z0-9._+-]{0,63}\z")) return null;
            string number = version.StartsWith("1.", StringComparison.Ordinal) ? version[2..] : version;
            if (!int.TryParse(number.Split('.', '_', '-', '+')[0], out int major) || major < 1) return null;
            var compiler = new FileInfo(Path.Combine(home.FullName,"bin","javac"));
            string type = compiler.Exists && compiler.LinkTarget == null ? "jdk" : "jre";
            return new(executable.FullName,version,major,vendor,openJ9,architecture,type,ResourceStamp(executable));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) {
            return null;
        }
    }

    private static string? ExecutableArchitecture(FileInfo file) {
        const uint arm64 = 0x0100000c, x64 = 0x01000007;
        Span<byte> header = stackalloc byte[32];
        if (file.Length < header.Length) return null;
        using var stream = file.OpenRead();
        stream.ReadExactly(header);

        static uint Thin(ReadOnlySpan<byte> data) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data) == 0xfeedfacf &&
            BinaryPrimitives.ReadUInt32LittleEndian(data[12..]) == 2
            ? BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) : 0; // MH_EXECUTE
        if (Thin(header) == arm64) return "arm64";
        if (Thin(header) == x64) return "x64";

        // A fat binary uses big-endian tables even when its Mach-O slices are little-endian.
        int stride = BinaryPrimitives.ReadUInt32BigEndian(header) switch {
            0xcafebabe => 20, 0xcafebabf => 32, _ => 0
        };
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (stride == 0 || count > 32 || 8 + count * stride > stream.Length) return null;
        bool intel = false;
        for (int i = 0; i < count; i++) {
            stream.Position = 8 + i * stride;
            stream.ReadExactly(header[..stride]);
            var cpu = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (cpu is not (arm64 or x64)) continue;
            ulong offset = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(header[8..]) : BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
            ulong size = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(header[12..]) : BinaryPrimitives.ReadUInt64BigEndian(header[16..]);
            if (offset > (ulong)stream.Length || size < 32 || size > (ulong)stream.Length - offset) return null;
            stream.Position = (long)offset;
            stream.ReadExactly(header);
            if (Thin(header) != cpu) return null;
            if (cpu == arm64) return "arm64";
            intel = true;
        }
        return intel ? "x64" : null;
    }

    private static IEnumerable<string> JavaHomes() {
        static string[] Children(string parent, string pattern = "*") {
            try { return Directory.GetDirectories(parent, pattern); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }

        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } env) yield return env;
        foreach (string jdk in Children("/Library/Java/JavaVirtualMachines")) yield return jdk;
        foreach (string prefix in new[] { "/opt/homebrew/opt", "/usr/local/opt" })
            foreach (string jdk in Children(prefix, "openjdk*")) yield return jdk + "/libexec/openjdk.jdk";

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home)) yield break;
        foreach (string location in new[] { "Library/Java/JavaVirtualMachines", ".jdks", ".sdkman/candidates/java" })
            foreach (string jdk in Children(Path.Combine(home, location))) yield return jdk;

        // Only inspect well-known launcher installations. Never auto-select code from an imported game root.
        const string managed = "Library/Application Support/PCL Living Fork Mac/runtime";
        foreach (string bundle in Children(Path.Combine(home, managed), "java-*")) {
            string candidate;
            try {
                candidate = Under(home, managed, Path.GetFileName(bundle), "jre.bundle/Contents/Home/bin/java");
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            yield return candidate;
        }
        foreach (string bundle in Children(home + "/Library/Application Support/minecraft/runtime", "java-runtime-*"))
            yield return Path.Combine(bundle, "mac-os-arm64", Path.GetFileName(bundle), "jre.bundle");
    }

    private static string? SelectedJava(JObject input, string id) =>
        (input["javaByInstance"] as JObject)?.Value<string>(id) ?? input.Value<string>("java");

    private static IEnumerable<string> JavaPaths(JObject? input,string key) {
        if (input?[key] == null) return [];
        if (input[key] is not JArray { Count: <= 1024 } paths ||
            paths.Any(p => p.Type != JTokenType.String || p.ToString().Length is 0 or > 4096 ||
                           !Path.IsPathFullyQualified(p.ToString()) || p.ToString().Any(char.IsControl)))
            throw new IOException("Java 路径列表无效，请重置优先级后重试。");
        return paths.Select(x=>x.ToString()).Distinct(StringComparer.Ordinal);
    }

    private static MacJava[] OrderedJava(IEnumerable<MacJava> runtimes,JObject? input) {
        var hidden = JavaPaths(input,"javaHidden").ToHashSet(StringComparer.Ordinal);
        var priority = JavaPaths(input,"javaPriority").Select((path,index)=>(path,index))
            .ToDictionary(pair=>pair.path,pair=>pair.index,StringComparer.Ordinal);
        return runtimes.DistinctBy(j=>j.path).Where(j=>!hidden.Contains(j.path))
            .OrderBy(j=>priority.GetValueOrDefault(j.path,int.MaxValue))
            .ThenBy(j=>j.major).ThenByDescending(j=>j.version,Comparer<string>.Create(McUtils.CompareVersion))
            .ThenBy(j=>j.path,StringComparer.Ordinal).ToArray();
    }

    private static MacJava[] InstalledJava(JObject? input = null) => OrderedJava(
        JavaHomes().Concat(JavaPaths(input,"javaImports")).Distinct(StringComparer.Ordinal).Select(ReadRuntime).OfType<MacJava>(),input);

    private static string SelectJava(MacJava[] installed, string? selected, int minimum, string? fabric,
        Func<string, MacJava?>? resolve = null, bool forgeLike = false) {
        List<MmcJavaConstraint> limits = [new("Minecraft", MinimumMajor: minimum)];
        if (minimum == 8) limits.Add(new("旧版 Java 8 参数桥", MaximumMajor: 8));
        if (forgeLike) limits.Add(new("Forge / NeoForge", MaximumMajor: minimum));
        if (fabric != null && McUtils.CompareVersion(fabric, "0.17.0") < 0)
            limits.Add(new("Fabric Loader", MaximumMajor: 24));
        var policy = MmcJavaPolicyEvaluator.Create([], null, limits);
        IEnumerable<MacJava> choices = installed.Where(j=>j.architecture == "arm64");
        if (!string.IsNullOrEmpty(selected)) {
            MacJava explicitJava = (resolve ?? ReadJava)(selected) ??
                throw new MissingJava("指定的 Java 不是可用的 Apple 芯片版运行环境。请重新选择。");
            choices = [explicitJava];
        }
        var selection = MmcJavaPolicyEvaluator.FilterInstalled(policy,
            choices.Select(j => new MmcJavaCandidate(j.path, j.major, "arm64")));
        if (selection.State == MmcJavaSelectionState.Unsatisfiable)
            throw new IOException($"该 Fabric Loader 不支持 Java {minimum}，请更新加载器。");
        if (selection.Candidates.IsEmpty)
            throw new MissingJava($"该实例需要 Apple 芯片版 Java {minimum}。请安装或选择兼容的运行环境。");
        return selection.Candidates[0].Identity;
    }
}
