// SPDX-License-Identifier: MPL-2.0
// Adapted from the SwiftUI branch's macOS/Core/JavaArchive.cs (58ee3737).
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

internal sealed partial class UnixJavaStore
{
    private static async Task ExtractAsync(string stage, string file, JavaRuntimeArchive source, CancellationToken token)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string extracted = Directory.CreateDirectory(Child(stage, ".unpack")).FullName;
        var names = new HashSet<string>(OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var links = new List<(string Path, string Target)>();
        var homes = new List<string>();
        long total = 0;
        using var archive = File.OpenRead(file);
        if (archive.Length is 0 or > (768L << 20)) throw new InvalidDataException("Java 压缩包大小无效。");
        byte[] digest = source.Sha512 != null ? await SHA512.HashDataAsync(archive, token).ConfigureAwait(false) :
            await SHA256.HashDataAsync(archive, token).ConfigureAwait(false);
        if (!Convert.ToHexString(digest).Equals(source.Sha512 ?? source.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Java 压缩包已被替换。");
        archive.Position = 0;
        using var gzip = new GZipStream(archive, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (await reader.GetNextEntryAsync(cancellationToken: token).ConfigureAwait(false) is { } entry)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.Name.TrimEnd('/');
            if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            if (name == "." && entry.EntryType == TarEntryType.Directory) continue;
            if (name.Length is 0 or > 4096 || name.Count(c => c == '/') > 80 || name.Any(char.IsControl) ||
                !names.Add(name.Normalize()) || names.Count > FileLimit || entry.Length is < 0 or > (512L << 20) ||
                (total += entry.Length) > SizeLimit)
                throw new InvalidDataException("Java 文件路径重复或解包超出限制。");
            string destination = Child(extracted, name);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(destination);
                    break;
                case TarEntryType.SymbolicLink:
                    if (entry.LinkName.Length is 0 or > 4096 || Path.IsPathRooted(entry.LinkName) ||
                        entry.LinkName.Contains('\\') || entry.LinkName.Contains(':') || entry.LinkName.Any(char.IsControl))
                        throw new InvalidDataException("Java 安装包内包含无效链接。");
                    links.Add((destination, entry.LinkName));
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 65536, true))
                    {
                        if (entry.DataStream is { } data)
                            await data.CopyToAsync(output, token).ConfigureAwait(false);
                        if (output.Position != entry.Length) throw new InvalidDataException("Java 安装包不完整。");
                        DesktopTransfer.Written(output.Position);
                    }
                    var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    if (entry.Mode.HasFlag(UnixFileMode.UserExecute) &&
                        (Path.GetFileName(Path.GetDirectoryName(destination)) == "bin" ||
                            Path.GetFileName(destination) is "jspawnhelper" or "jexec"))
                        mode |= UnixFileMode.UserExecute;
                    File.SetUnixFileMode(destination, mode);
                    if (name.EndsWith("/bin/java", StringComparison.Ordinal) || name == "bin/java")
                        homes.Add(Path.GetDirectoryName(Path.GetDirectoryName(destination)!)!);
                    break;
                default: throw new InvalidDataException("Java 安装包包含不支持的文件类型。");
            }
        }
        // Java 8 JDKs can also have their own nested jre/bin/java.
        var candidates = homes.Where(h => File.Exists(Child(h, "release")) &&
            !homes.Any(parent => parent != h && h == Path.Combine(parent, "jre") && File.Exists(Child(parent, "release"))))
            .ToArray();
        if (candidates.Length != 1) throw new InvalidDataException("安装包缺少唯一、完整的 Java Home。");
        var home = new DirectoryInfo(candidates[0]);
        bool bundled = OperatingSystem.IsMacOS() && home.Name == "Home" && home.Parent?.Name == "Contents";
        string origin = bundled ? home.Parent!.Parent!.FullName : home.FullName;
        if (origin != extracted && !origin.StartsWith(extracted + "/", StringComparison.Ordinal))
            throw new InvalidDataException("Java Home 超出安装范围。");
        // Check every target before creating any link, excluding chains, directories
        // and aliases to an ancestor. Preserve relative references when relocating.
        foreach (var (link, target) in links)
        {
            token.ThrowIfCancellationRequested();
            string parent = Path.GetDirectoryName(link)!;
            string final = Path.GetFullPath(target, parent);
            if (!link.StartsWith(origin + "/", StringComparison.Ordinal) ||
                !final.StartsWith(origin + "/", StringComparison.Ordinal) || !File.Exists(final) ||
                Path.Exists(link) || target != Path.GetRelativePath(parent, final))
                throw new InvalidDataException("Java 链接没有指向同一运行环境内的文件。");
        }
        foreach (var (link, target) in links) File.CreateSymbolicLink(link, target);
        string install = Child(stage, !OperatingSystem.IsMacOS() || bundled ? Bundle : Bundle + "/Contents/Home");
        Directory.CreateDirectory(Path.GetDirectoryName(install)!);
        Directory.Move(origin, install);
        if (Directory.Exists(extracted)) Directory.Delete(extracted, true);
        string executable = Child(stage, Java);
        if (!File.GetUnixFileMode(executable).HasFlag(UnixFileMode.UserExecute))
            throw new InvalidDataException("Java 包内的 bin/java 不可执行。");
    }
}
