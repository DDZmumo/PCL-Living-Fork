// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public static partial class AutomaticJavaRuntime
{
    internal sealed record RuntimePlan(string Entry, List<Fetch> Files, List<(Fetch Source, string Path)> Copies,
        List<Fetch> Executables)
    {
        internal async Task PrepareFilesAsync(CancellationToken token)
        {
            // Mojang uses relative links for the Unix JRE's legal files, manual pages
            // and libjsig. Materialize only aliases of files from the same manifest.
            foreach (var (source, path) in Copies)
            {
                token.ThrowIfCancellationRequested();
                MmcInstancePaths.EnsureNoLinks(source.Target);
                MmcInstancePaths.EnsureNoLinks(path);
                if (await Downloads.Valid(source, path, token).ConfigureAwait(false)) continue;
                if (File.Exists(path)) throw new IOException("Java 运行时副本已变化，请先检查安装目录。");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(source.Target, temporary);
                    if (!await Downloads.Valid(source, temporary, token).ConfigureAwait(false))
                        throw new InvalidDataException("Java 运行时副本校验失败。");
                    token.ThrowIfCancellationRequested();
                    File.Move(temporary, path);
                }
                finally { File.Delete(temporary); }
            }
            if (OperatingSystem.IsWindows()) return;
            foreach (var file in Executables)
            {
                token.ThrowIfCancellationRequested();
                MmcInstancePaths.EnsureNoLinks(file.Target);
                if (!await Downloads.Valid(file, file.Target, token).ConfigureAwait(false))
                    throw new InvalidDataException("Java 可执行文件校验失败。");
                // Never change a system Java or a manually selected executable.
                File.SetUnixFileMode(file.Target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    private static bool InvalidPart(string part) =>
        part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
        part.IndexOfAny(['\\', ':', '<', '>', '"', '|', '?', '*']) >= 0 || part.Any(char.IsControl);

    private static string LinkTarget(string name, string? target)
    {
        if (string.IsNullOrEmpty(target) || target.Length > 512) throw new InvalidDataException("无效的 Java 文件链接。");
        var parts = name.Split('/').SkipLast(1).ToList();
        foreach (string part in target.Split('/'))
        {
            if (part == ".." && parts.Count != 0) parts.RemoveAt(parts.Count - 1);
            else if (InvalidPart(part)) throw new InvalidDataException("Java 文件链接超出运行时目录。");
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }

    internal static RuntimePlan Plan(JObject manifest, string folder, CancellationToken token, DesktopTarget target)
    {
        if (PlatformKey(target) == null) throw new PlatformNotSupportedException();
        if (manifest["files"] is not JObject files || files.Count is 0 or > 16_384)
            throw new InvalidDataException("Java 运行时文件清单不完整。");
        string entry = target.Family == DesktopFamily.MacOS ? "jre.bundle/Contents/Home/bin/java" : "bin/" + target.JavaFile;
        var plan = new RuntimePlan(entry, [], [], []);
        var relative = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "runtime-manifest.json" };
        var originals = new Dictionary<string, Fetch>(StringComparer.Ordinal);
        var links = new Dictionary<string, string>(StringComparer.Ordinal);
        var executables = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var file in files.Properties())
        {
            token.ThrowIfCancellationRequested();
            var name = file.Name;
            if (name.Length > 512 || !relative.Add(name) || name.Split('/').Any(InvalidPart) || file.Value is not JObject item)
                throw new InvalidDataException("Java 运行时文件路径无效。");
            if ((string?)item["type"] == "directory") continue;
            if (!target.Windows && (string?)item["type"] == "link")
            {
                links.Add(name, LinkTarget(name, (string?)item["target"]));
                continue;
            }
            if ((string?)item["type"] != "file" || item["downloads"]?["raw"] is not JObject raw)
                throw new InvalidDataException("Java 清单包含无法安全安装的文件。");
            var fetch = Item(raw, Child(folder, name), false);
            CheckSize(fetch);
            plan.Files.Add(fetch);
            originals.Add(name, fetch);
            if (!target.Windows && item["executable"] is { Type: JTokenType.Boolean } flag && (bool)flag)
            {
                executables.Add(name);
                plan.Executables.Add(fetch);
            }
        }
        if (!originals.ContainsKey(entry) || !target.Windows && !executables.Contains(entry))
            throw new InvalidDataException($"Java 清单缺少可执行的 {entry}。");
        foreach (var (alias, source) in links)
        {
            token.ThrowIfCancellationRequested();
            if (originals.TryGetValue(source, out var original))
                Copy(alias, source, original);
            else if (source == "man/ja_JP.UTF-8" && alias == "man/ja" && target.Linux && (string?)files[source]?["type"] == "directory")
            {
                // Java 8 has one directory alias for Japanese manual pages.
                foreach (var (name, fetch) in originals.Where(p => p.Key.StartsWith(source + "/", StringComparison.Ordinal)))
                {
                    string destination = alias + name[source.Length..];
                    if (!relative.Add(destination)) throw new InvalidDataException("Java 手册路径冲突。");
                    Copy(destination, name, fetch);
                }
            }
            else throw new InvalidDataException("Java 文件链接没有对应的已校验文件。");
        }
        return plan;

        void CheckSize(Fetch fetch)
        {
            bytes += fetch.Size!.Value;
            if (bytes > 1L << 30) throw new InvalidDataException("Java 运行时超出安装大小限制。");
        }

        void Copy(string alias, string name, Fetch original)
        {
            CheckSize(original);
            string path = Child(folder, alias);
            plan.Copies.Add((original, path));
            if (executables.Contains(name)) plan.Executables.Add(original with { Target = path });
        }
    }
}
