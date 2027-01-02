// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;
using PackEngine = PCLCS.PackUpdateEngine<PCLCS.PackUpdateFileData, PCLLF.Desktop.Backend.DesktopPack,
    PCLCS.PackUpdateChangeData<PCLCS.PackUpdateFileData>, PCLLF.Desktop.Backend.DesktopPackPlan, PCLLF.Desktop.Backend.Fetch>;

namespace PCLLF.Desktop.Backend;

// The same reader, file IDs and author hashes drive installation and later comparison.
// A local ZIP has no publisher binding. Never infer it from a filename or an override.
internal sealed class PlatformPackInstall
{
    private readonly DesktopPack package;
    private readonly CurseForgePackFiles files;
    private readonly DirectoryBinding stage;
    internal bool CurseForge { get; }

    internal PlatformPackInstall(string copy, DirectoryBinding stage, CatalogFile? online, CurseForgePackFiles files,
        CancellationToken token)
    {
        this.stage = stage;
        this.files = files;
        stage.Validate();
        token.ThrowIfCancellationRequested();
        if (online != null)
        {
            if (!ProjectCompatibility.SupportsPack(online) ||
                !ResourceFavoriteIdentity.TryCreate(online.Platform, online.ProjectId, out _) ||
                !ResourceFavoriteIdentity.TryCreate(online.Platform, online.VersionId, out _))
                throw new InvalidDataException("无法核实整合包项目或文件编号。");
            DesktopPackPreview.VerifyArchive(online, copy, token);
        }
        package = DesktopPackPreview.Inspect(DesktopPackUpdate.Engine(files, token), copy,
            Child(stage.LogicalPath, "baseline"), token, out bool supported, out bool curse,
            expectedCurseForge: online == null ? true : online.Platform == ResourcePlatforms.CurseForge);
        CurseForge = curse;
        if (!supported || online != null && !online.GameVersions.Contains(package.Minecraft))
            throw new InvalidDataException("整合包中的游戏版本与所选文件不匹配或暂不支持。");
        package.Source = online == null ? null : new JObject
        {
            ["platform"] = curse ? "CurseForge" : "Modrinth", ["project"] = online.ProjectId, ["version"] = online.VersionId
        };
    }

    internal static async Task Install(string archive, string root, string name, int workers, IProgress<Transfer> progress,
        CancellationToken token, string temp, CatalogFile? online)
    {
        var owner = DirectoryBinding.Capture(Directory.CreateDirectory(root).FullName);
        var stage = DirectoryBinding.Capture(Directory.CreateDirectory(temp).FullName);
        try
        {
            progress.Report(Transfer.Phase("核对整合包来源和文件列表"));
            var copy = Child(temp, "archive.zip");
            await DesktopPackPreview.CopyArchive(archive, copy, token).ConfigureAwait(false);
            var content = await Task.Run(() => new PlatformPackInstall(copy, stage, online, new(), token), token)
                .ConfigureAwait(false);
            owner.Validate();
            stage.Validate();
            if (!content.CurseForge)
            {
                // Preserve the existing SHA-512 and size checks on every Modrinth download.
                await Modpacks.InstallContent(copy, root, name, workers, progress, token, Child(temp, "modrinth"), null, content)
                    .ConfigureAwait(false);
                return;
            }
            var loader = content.Loader();
            await Downloads.InstallCore(null, root, name, content.package.Minecraft!, null, workers, progress, token,
                pack: temp, component: loader, content: content).ConfigureAwait(false);
        }
        finally
        {
            owner.Validate();
            stage.Validate();
            Directory.Delete(temp, true);
        }
    }

    private LoaderComponent? Loader()
    {
        var dependencies = new JObject { ["minecraft"] = package.Minecraft };
        foreach (var (name, version) in package.Loaders)
        {
            var key = Modpacks.Key(name.ToString()) ?? throw new InvalidDataException("不支持此整合包的加载器。");
            dependencies.Add(key, version);
        }
        return Modpacks.ReadLoader(dependencies);
    }

    internal async Task ApplyCurseForge(string folder, string name, int workers, IProgress<Transfer> progress,
        CancellationToken token, Func<IEnumerable<Fetch>, int, IProgress<Transfer>, CancellationToken, Task>? fetch = null)
    {
        stage.Validate();
        var output = DirectoryBinding.Capture(folder);
        var pending = new List<Fetch>();
        long capacity = 8L << 30;
        foreach (var file in package.Files.Values)
        {
            token.ThrowIfCancellationRequested();
            if (file.OptionalFile) continue;
            string path = file.Relative!;
            if (path.StartsWith('.') || path.Contains(':') || PackEngine.IsPrivate(path) ||
                path.Equals(name + ".jar", StringComparison.OrdinalIgnoreCase) ||
                path.Equals(name + ".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("整合包不能覆盖启动器配置或游戏主文件。");
            string target = Child(folder, path);
            if (Path.Exists(target)) throw new IOException("整合包目标文件已存在。");
            if (file.Payload is { } payload)
            {
                if (!PackEngine.Matches(payload, file.Hash, token))
                    throw new InvalidDataException("整合包覆写文件已变化。");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(payload, target);
            }
            else
            {
                var job = files.Download(file.Urls, target, file.Hash!["sha1:".Length..]);
                if (job.Size is not > 0 || (capacity -= job.Size.Value) < 0)
                    throw new InvalidDataException("整合包超过下载大小限制。");
                pending.Add(job);
            }
        }
        if (pending.Count != 0)
            await (fetch ?? Downloads.Batch)(pending, workers, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        output.Validate();
        stage.Validate();
        Modpacks.EnforceIsolation(folder, token);
    }

    internal void RecordOrigin(string folder, CancellationToken token)
    {
        stage.Validate();
        foreach (var file in package.Files.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!file.OptionalFile && !PackEngine.Matches(Child(folder, file.Relative!), file.Hash, token))
                throw new InvalidDataException("整合包内容与原始清单不一致：" + file.Relative);
        }
        var manifest = PackEngine.Manifest(package, file => Child(folder, file.Relative!));
        var bytes = System.Text.Encoding.UTF8.GetBytes(manifest.ToString(Formatting.None));
        if (bytes.Length > 16 << 20) throw new InvalidDataException("整合包来源清单过大。");
        string path = Child(folder, PackEngine.ManifestName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            stream.Write(bytes);
        if (DesktopPackUpdate.Engine().ReadManifest(folder) == null)
            throw new IOException("无法复核整合包安装记录。");
    }
}
