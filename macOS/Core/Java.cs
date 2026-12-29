// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.MMCC.Core;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed class MissingJava(string message) : IOException(message);
    private sealed record MacJava(string path, string version, int major, string? vendor = null);

    // Never execute candidates to discover their version, even for a user-selected JDK.
    private static MacJava? ReadJava(string candidate) {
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
                !HasArmExecutable(executable)) return null;

            var release = new FileInfo(Path.Combine(home.FullName, "release"));
            if (!release.Exists || release.Length is <= 0 or > 131072) return null;
            string? version = null, vendor = null;
            foreach (string line in File.ReadLines(release.FullName)) {
                int split = line.IndexOf('=');
                if (split < 1) continue;
                string value = line[(split + 1)..].Trim().Trim('"');
                switch (line[..split]) {
                    case "JAVA_VERSION": version = value; break;
                    case "IMPLEMENTOR" when value.Length is > 0 and <= 120 && !value.Any(char.IsControl):
                        vendor = value.Trim();
                        break;
                    case "OS_ARCH" when value is not ("aarch64" or "arm64"): return null;
                    case "OS_NAME" when value is not ("Darwin" or "Mac OS X" or "macOS"): return null;
                }
            }
            if (version is null || !Regex.IsMatch(version, @"\A[0-9][a-zA-Z0-9._+-]{0,63}\z")) return null;
            string number = version.StartsWith("1.", StringComparison.Ordinal) ? version[2..] : version;
            if (!int.TryParse(number.Split('.', '_', '-', '+')[0], out int major) || major < 1) return null;
            return new(executable.FullName, version, major, vendor);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) {
            return null;
        }
    }

    private static bool HasArmExecutable(FileInfo file) {
        const uint arm64 = 0x0100000c;
        Span<byte> header = stackalloc byte[32];
        if (file.Length < header.Length) return false;
        using var stream = file.OpenRead();
        stream.ReadExactly(header);

        static bool Thin(ReadOnlySpan<byte> data) =>
            BinaryPrimitives.ReadUInt32LittleEndian(data) == 0xfeedfacf &&
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) == arm64 &&
            BinaryPrimitives.ReadUInt32LittleEndian(data[12..]) == 2; // MH_EXECUTE
        if (Thin(header)) return true;

        // A fat binary uses big-endian tables even when its Mach-O slices are little-endian.
        int stride = BinaryPrimitives.ReadUInt32BigEndian(header) switch {
            0xcafebabe => 20, 0xcafebabf => 32, _ => 0
        };
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (stride == 0 || count > 32 || 8 + count * stride > stream.Length) return false;
        for (int i = 0; i < count; i++) {
            stream.Position = 8 + i * stride;
            stream.ReadExactly(header[..stride]);
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != arm64) continue;
            ulong offset = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(header[8..]) : BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
            ulong size = stride == 20 ? BinaryPrimitives.ReadUInt32BigEndian(header[12..]) : BinaryPrimitives.ReadUInt64BigEndian(header[16..]);
            if (offset > (ulong)stream.Length || size < 32 || size > (ulong)stream.Length - offset) return false;
            stream.Position = (long)offset;
            stream.ReadExactly(header);
            return Thin(header);
        }
        return false;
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

    private static MacJava[] InstalledJava() =>
        JavaHomes().Distinct()
            .Select(ReadJava).OfType<MacJava>().DistinctBy(j => j.path).OrderBy(j => j.major)
            .ThenByDescending(j => j.version, Comparer<string>.Create(McUtils.CompareVersion)).ToArray();

    private static string SelectJava(MacJava[] installed, string? selected, int minimum, string? fabric,
        Func<string, MacJava?>? resolve = null, bool forgeLike = false) {
        List<MmcJavaConstraint> limits = [new("Minecraft", MinimumMajor: minimum)];
        if (forgeLike) limits.Add(new("Forge / NeoForge", MaximumMajor: minimum));
        if (fabric != null && McUtils.CompareVersion(fabric, "0.17.0") < 0)
            limits.Add(new("Fabric Loader", MaximumMajor: 24));
        var policy = MmcJavaPolicyEvaluator.Create([], null, limits);
        IEnumerable<MacJava> choices = installed;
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
