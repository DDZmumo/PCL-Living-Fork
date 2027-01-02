// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public sealed record ExportOptions(string Name, string Version, byte[]? IconPng = null,
    bool Hosted = false, bool Fast = false, ExportDelivery Delivery = ExportDelivery.Content, string? Policy = null);

public sealed partial class ExportCatalog
{
    private static void ValidateIdentity(ExportOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Name) || string.IsNullOrWhiteSpace(options.Version) ||
            options.Name.Length > 128 || options.Version.Length > 64 ||
            options.Name.Any(char.IsControl) || options.Version.Any(char.IsControl) ||
            options.Name.Contains(SectionBreak) || options.Version.Contains(SectionBreak) ||
            !SafeText(Encoding.UTF8.GetBytes(options.Name + "\n" + options.Version), default))
            throw new IOException("请填写有效的整合包名称和版本。");
    }

    public Task WriteAsync(string destination, ExportOptions options, IEnumerable<string> selected,
        IProgress<Transfer> progress, CancellationToken ct) =>
        options.Delivery == ExportDelivery.Content ? WriteAsync(destination, options, selected, progress, ct, Lookup) :
        WriteBundleAsync(destination, options, selected, progress, ct,
            new StandalonePayload(AppContext.BaseDirectory, StandalonePayload.CurrentRid));

    // Separate lookup for offline contract tests. Only explicitly selected resource
    // archives can produce remote references. All game data stays local.
    internal Task WriteAsync(string destination, ExportOptions options, IEnumerable<string> selected,
        IProgress<Transfer> progress, CancellationToken ct, Func<string[], CancellationToken, Task<JObject>> lookup) =>
        WriteContentAsync(destination, options, selected, progress, ct, lookup, staging: false);

    private async Task WriteContentAsync(string destination, ExportOptions options, IEnumerable<string> selected,
        IProgress<Transfer> progress, CancellationToken ct, Func<string[], CancellationToken, Task<JObject>> lookup, bool staging)
    {
        PackGuard.ThrowIfLocked(PackFeature.Export);
        if (options.Delivery != ExportDelivery.Content) throw new InvalidDataException("请选择随包导出。");
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(destination) ||
            (staging ? Path.GetExtension(destination) != ".partial" : Path.GetExtension(destination).ToLowerInvariant() is not (".mrpack" or ".zip")))
            throw new IOException("请选择本地 ZIP 或 MRPACK 文件。");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("目标文件已存在，请另选文件名。");
        ValidateIdentity(options);
        var icon = options.IconPng?.ToArray();
        if (icon != null && (icon.Length < 8 || icon.Length > 2 << 20 || icon[0] != 137 ||
            !icon.AsSpan(1).StartsWith("PNG\r\n\x1a\n"u8)))
            throw new IOException("请选择有效的 PNG 图标。");

        var keys = selected.ToHashSet(StringComparer.Ordinal);
        if (keys.Any(key => !sources.ContainsKey(key))) throw new IOException("选择的文件不在列表内，请刷新后重试。");
        var files = Items.Where(item => keys.Contains(item.Key))
            .SelectMany(item => sources[item.Key].Select(file => (file, item.Group))).ToArray();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = SourceRoot();
        foreach (var (file, _) in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!unique.Add(file.Relative.Normalize())) throw new IOException("存在跨平台重名文件：" + file.Relative);
            ValidateFile(root, file);
        }
        var manifestFiles = options.Hosted
            ? await ResolveHosted(root, files.Where(pair => Hostable(pair.Group, pair.file.Relative))
                .Select(pair => pair.file).ToArray(), progress, ct, lookup)
            : new Dictionary<string, JObject>();
        var deps = new JObject { ["minecraft"] = game.Version };
        if (game.HasLoader) deps[Modpacks.Key(game.LoaderName)!] = game.LoaderVersion;
        var manifest = new JObject
        {
            ["formatVersion"] = 1, ["game"] = "minecraft", ["name"] = options.Name.Trim(),
            ["versionId"] = options.Version.Trim(), ["dependencies"] = deps, ["files"] = new JArray(manifestFiles.Values)
        };
        if (icon != null) manifest["icon"] = "icon.png";

        // The desktop installer always imports to an isolated, new instance. Only
        // write public LF hints, never copy preferences from the source instance.
        var setup = InstanceCloneExportIsolationRules.MarkerKey + ":True\r\nLivingExportVersionFolders:PCL\r\n" +
            "VersionArgumentIndie:1\r\nVersionArgumentIndieV2:True\r\nIsStar:False\r\n";
        if (icon != null) setup += "Logo:PCL\\Logo.png\r\nLogoCustom:True\r\n";
        var metadata = new Dictionary<string, byte[]>
        {
            ["modrinth.index.json"] = Encoding.UTF8.GetBytes(manifest.ToString(Formatting.Indented)),
            ["overrides/PCL/Setup.ini"] = Encoding.UTF8.GetBytes(setup)
        };
        if (icon != null) metadata["icon.png"] = metadata["overrides/PCL/Logo.png"] = icon;
        if (metadata["modrinth.index.json"].Length > 16 << 20) throw new IOException("整合包清单过大。");
        var embedded = files.Select(row => row.file).Where(f => !manifestFiles.ContainsKey(f.Relative)).ToArray();
        int count = metadata.Count + embedded.Length;
        long remaining = 4L << 30;
        foreach (long length in metadata.Values.Select(bytes => bytes.LongLength).Concat(embedded.Select(f => f.Length)))
            remaining = ReserveEntry(count, remaining, length);

        var partial = Child(Path.GetDirectoryName(destination)!, $".pack-{Guid.NewGuid():N}.partial");
        var compression = options.Fast ? CompressionLevel.Fastest : CompressionLevel.Optimal;
        var buffer = new byte[81920];
        progress.Report(new(0, count, "生成压缩包") { RemainingFiles = count, CountsFiles = true, Stage = "生成压缩包" });
        bool ownsPartial = false;
        try
        {
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsPartial = true;
                long offset = 0;
                void Measure()
                {
                    DesktopTransfer.Written(output.Position - offset);
                    offset = output.Position;
                }
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var (key, bytes) in metadata)
                    {
                        ct.ThrowIfCancellationRequested();
                        using var target = zip.CreateEntry(key, compression).Open();
                        await target.WriteAsync(bytes, ct);
                    }
                    int done = metadata.Count;
                    foreach (var file in embedded)
                    {
                        ct.ThrowIfCancellationRequested();
                        string path = ValidateFile(root, file);
                        using var input = OpenSource(path);
                        if (input.Length != file.Length) throw Changed(file);
                        using var target = zip.CreateEntry("overrides/" + file.Relative, compression).Open();
                        if (CheckText(file.Relative))
                        {
                            var bytes = new byte[(int)file.Length];
                            await input.ReadExactlyAsync(bytes, ct);
                            DesktopTransfer.Read(bytes.Length);
                            if (!SafeText(bytes, ct)) throw Changed(file);
                            await target.WriteAsync(bytes, ct);
                        }
                        else
                        {
                            long left = file.Length;
                            while (left > 0)
                            {
                                int n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), ct);
                                if (n == 0) throw Changed(file);
                                DesktopTransfer.Read(n);
                                await target.WriteAsync(buffer.AsMemory(0, n), ct);
                                left -= n;
                                Measure();
                            }
                        }
                        if (input.Length != file.Length) throw Changed(file);
                        ValidateFile(root, file);
                        if (++done % Math.Max(1, count / 200) == 0 && done < count)
                            progress.Report(new(done, count, "打包 " + Path.GetFileName(file.Relative))
                                { RemainingFiles = count - done, CountsFiles = true, Stage = "生成压缩包" });
                    }
                }
                Measure();
            }
            progress.Report(new(count, count, "完成压缩") { RemainingFiles = 0, CountsFiles = true, Stage = "生成压缩包" });
            ct.ThrowIfCancellationRequested();
            PackGuard.ThrowIfLocked(PackFeature.Export);
            File.Move(partial, destination);
            ownsPartial = false;
        }
        finally { if (ownsPartial) File.Delete(partial); }
    }

    private static IOException Changed(Source file) => new("文件已变化，请刷新后重试：" + file.Relative);

    private static string ValidateFile(string root, Source file)
    {
        var path = Child(root, file.Relative);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.Length || info.LastWriteTimeUtc != file.Modified ||
            info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Changed(file);
        return path;
    }
}
