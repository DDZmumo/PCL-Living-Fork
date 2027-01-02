// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// This profile owns only directories it published. A Java discovered in
// /usr/lib/jvm, /Library/Java or an imported game never becomes an uninstall target.
internal sealed partial class UnixJavaStore(string root)
{
    private const string ReceiptName = "installed.json";
    private const int FileLimit = 32768;
    private const long SizeLimit = 2L << 30;
    private static string Bundle => OperatingSystem.IsMacOS() ? "jre.bundle" : "runtime";
    private static string Java => OperatingSystem.IsMacOS() ? "jre.bundle/Contents/Home/bin/java" : "runtime/bin/java";
    private sealed record Receipt(int Schema, JavaRuntimePackage Package, string Executable, string Tree);

    private string Destination(JavaRuntimePackage package)
    {
        if (package.Id is not { Length: > 0 and <= 32 } || !package.Id.All(char.IsAsciiHexDigit) ||
            package.MajorVersion is < 8 or > 99 || package.PackageType is not ("jdk" or "jre") ||
            !JavaRuntimeCatalog.SupportsInstaller(package.Distribution) ||
            !DesktopTarget.Current.MatchesArchitecture(package.Architecture) ||
            string.IsNullOrEmpty(package.Version) || package.FileName?.EndsWith(".tar.gz", StringComparison.Ordinal) != true)
            throw new InvalidDataException("Java 安装记录无效。");
        return Child(root, $"java-{package.MajorVersion}-{package.Id}");
    }

    private Receipt? Read(string directory)
    {
        try
        {
            var dir = new DirectoryInfo(directory);
            if (dir.Parent?.FullName != root || dir.LinkTarget != null || dir.Parent.LinkTarget != null) return null;
            var file = new FileInfo(Child(directory, ReceiptName));
            if (!file.Exists || file.Length is 0 or > 4096 ||
                JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(file.FullName)) is not
                    { Schema: 1, Package: { } package, Executable.Length: 64, Tree.Length: 64 } current ||
                Destination(package) != directory) return null;
            var executable = new FileInfo(Child(directory, Java));
            if (!executable.Exists || executable.Length is 0 or > (64L << 20)) return null;
            using var input = executable.OpenRead();
            return Convert.ToHexString(SHA256.HashData(input)) == current.Executable ? current : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            or ArgumentException) { return null; }
    }

    internal JavaRuntimePackage? PackageFor(string path)
    {
        const StringComparison exact = StringComparison.Ordinal;
        string suffix = "/" + Java;
        return path.EndsWith(suffix, exact) ? Read(path[..^suffix.Length])?.Package : null;
    }

    internal IReadOnlyList<string> Executables(CancellationToken token)
    {
        var list = new List<string>();
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(root, "java-*").Take(256))
            {
                token.ThrowIfCancellationRequested();
                if (Read(directory) != null) list.Add(Child(directory, Java));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list;
    }

    internal async Task<JavaRuntime> InstallAsync(JavaRuntimePackage package, Func<string, Task> download,
        JavaRuntimeArchive archive, IJavaDiscoveryService discovery, IProgress<Transfer> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (Directory.CreateDirectory(root).LinkTarget != null) throw new IOException("Java 安装目录包含链接。");
        var parent = DirectoryBinding.Capture(root);
        string destination = Destination(package);
        if (Path.Exists(destination)) throw new IOException("此 Java 已安装或目录已存在。请刷新本机列表。");
        string stage = Child(root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var binding = DirectoryBinding.Capture(stage);
        bool published = false;
        try
        {
            string file = Child(stage, "archive.tar.gz");
            await download(file).ConfigureAwait(false);
            binding.Validate();
            progress.Report(Transfer.Phase("校验并解包 Java"));
            await ExtractAsync(stage, file, archive, token).ConfigureAwait(false);
            File.Delete(file);
            string executable = Child(stage, Java);
            progress.Report(Transfer.Phase("检查 Java 版本与架构"));
            var runtime = await discovery.ProbeAsync(executable, token).ConfigureAwait(false);
            bool jdk = File.Exists(Child(Path.GetDirectoryName(executable)!, "javac"));
            if (!runtime.Supports(package.MajorVersion) || jdk != (package.PackageType == "jdk") ||
                !MatchesVersion(runtime, package)) throw new InvalidDataException("下载的 Java 版本、架构或类型与所选条目不符。");
            using var input = File.OpenRead(executable);
            var receipt = new Receipt(1, package, Convert.ToHexString(await SHA256.HashDataAsync(input, token)),
                await TreeHashAsync(Child(stage, Bundle), token).ConfigureAwait(false));
            await File.WriteAllBytesAsync(Child(stage, ReceiptName), JsonSerializer.SerializeToUtf8Bytes(receipt), token)
                .ConfigureAwait(false);
            parent.Validate();
            binding.Validate();
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
            published = true;
            return runtime with { Path = Path.Combine(destination, Java), ManagedPackage = package };
        }
        finally
        {
            if (!published)
            {
                binding.Validate();
                Directory.Delete(stage, true);
            }
        }
    }

    private static bool MatchesVersion(JavaRuntime runtime, JavaRuntimePackage package)
    {
        var actual = JavaUpdates.ComparisonVersion(runtime.Version);
        var expected = JavaUpdates.ComparisonVersion(package.Version);
        if (actual == null || expected == null) return false;
        if (actual == expected)
        {
            // A few vendors omit the build in java.version. Compare it when both
            // sides provide one, ignoring vendor suffixes such as "+7-LTS".
            static int? Build(string value)
            {
                int plus = value.IndexOf('+');
                if (plus == -1) return null;
                var rest = value.AsSpan(plus + 1);
                int length = 0;
                while (length < rest.Length && char.IsAsciiDigit(rest[length])) length++;
                return int.TryParse(rest[..length], out var number) ? number : null;
            }
            return Build(runtime.Version) is not int found || Build(package.Version) is not int wanted || found == wanted;
        }
        // OpenJ9 also reports Semeru's build counter as a fourth component.
        return package.Distribution == "semeru" && runtime.Machine.Contains("OpenJ9", StringComparison.OrdinalIgnoreCase) &&
            runtime.Vendor.StartsWith("IBM", StringComparison.Ordinal) && actual.Major == expected.Major &&
            actual.Minor == expected.Minor && actual.Build == expected.Build && expected.Revision == 0;
    }

    internal async Task UninstallAsync(JavaRuntime runtime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (runtime.ManagedPackage is not { } package) throw new IOException("不是受管 Java。");
        string directory = Destination(package);
        var binding = DirectoryBinding.Capture(directory);
        if (runtime.Path != Child(directory, Java) || Read(directory) is not { } receipt || receipt.Package != package ||
            Directory.EnumerateFileSystemEntries(directory).Count() != 2 ||
            await TreeHashAsync(Child(directory, Bundle), token).ConfigureAwait(false) != receipt.Tree)
            throw new IOException("Java 文件有变动，已保留整个目录。请检查后手动处理。");
        binding.Validate();
        if (Read(directory) != receipt) throw new IOException("Java 安装信息已更改。");
        token.ThrowIfCancellationRequested();
        string removed = Child(root, ".removed-" + Guid.NewGuid().ToString("N"));
        Directory.Move(directory, removed);
        Directory.Delete(removed, true);
    }

    // Include every relative path. Refuse to recursively uninstall when a user
    // placed additional data inside the package or replaced a file with a link.
    private static async Task<string> TreeHashAsync(string path, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var pending = new Stack<string>();
        pending.Push(path);
        int count = 0;
        long bytes = 0;
        while (pending.TryPop(out var current))
        {
            if (new DirectoryInfo(current).LinkTarget != null) throw new IOException("Java 目录已被替换。");
            foreach (var item in new DirectoryInfo(current).EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (++count > FileLimit + 1024) throw new InvalidDataException("Java 安装文件过多。");
                hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(path, item.FullName) + "\0"));
                if (item.LinkTarget is { } target) hash.AppendData(Encoding.UTF8.GetBytes("L" + target + "\0"));
                else if (item is DirectoryInfo folder)
                {
                    hash.AppendData("D"u8);
                    pending.Push(folder.FullName);
                }
                else
                {
                    var file = (FileInfo)item;
                    if ((bytes += file.Length) > SizeLimit) throw new InvalidDataException("Java 安装文件过大。");
                    hash.AppendData("F"u8);
                    using var input = file.OpenRead();
                    hash.AppendData(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                }
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
