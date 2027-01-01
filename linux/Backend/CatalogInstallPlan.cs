// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// Capture the target before looking up hashes or asking the user to confirm.
internal sealed class CatalogTarget
{
    private readonly Instance instance;
    private readonly DirectoryBinding version;
    private readonly JObject profile;
    private readonly DirectoryBinding parent;
    private readonly DirectoryBinding? original;
    private readonly ModDownloadTarget? modTarget;
    private readonly string? level;
    private readonly bool scanMods;
    private readonly PackFeature feature;
    private readonly (string Path, long Size, DateTime Written)[] snapshot;
    internal string Folder { get; }
    internal string Parent => parent.PhysicalPath;
    internal IEnumerable<string> Mods => snapshot.Select(file => file.Path);

    internal CatalogTarget(Instance game, string kind, string? world)
    {
        instance = game;
        string directory = game.Data;
        if (kind == "datapack")
        {
            directory = Child(directory, "saves/" + Leaf(world ?? ""));
            level = Child(directory, "level.dat");
            if (!File.Exists(level)) throw new IOException("请选择有效存档。");
        }
        version = DirectoryBinding.Capture(Child(game.Root, "versions/" + Leaf(game.Id)));
        profile = ReadProfile();
        parent = DirectoryBinding.Capture(directory);
        Folder = Child(directory, Catalog.Folder(kind));
        if (File.Exists(Folder)) throw new IOException("目标目录与已有文件同名。");
        if (Directory.Exists(Folder)) original = DirectoryBinding.Capture(Folder);
        scanMods = kind == "mod";
        feature = kind switch
        {
            "mod" => PackFeature.Mods, "resourcepack" => PackFeature.ResourcePacks,
            "shader" => PackFeature.Shaders, "datapack" => PackFeature.Maps, _ => PackFeature.Import
        };
        if (scanMods)
            modTarget = new ModDownloadTarget(Folder, game.Folder, game.Data);
        snapshot = Scan();
    }

    private (string Path, long Size, DateTime Written)[] Scan()
    {
        if (!scanMods || !Directory.Exists(Folder)) return [];
        var entries = new List<(string Path, long Size, DateTime Written)>();
        foreach (var path in Directory.EnumerateFiles(Folder))
        {
            if (!path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).StartsWith('.')) continue;
            var file = new FileInfo(path);
            if (file.LinkTarget != null) throw new IOException("无法自动检查指向链接的模组。");
            if (entries.Count >= 8192) throw new IOException("模组数量超过自动检查上限。");
            entries.Add((path, file.Length, file.LastWriteTimeUtc));
        }
        return entries.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    // Even with shared game data, the selected version directory and profile
    // must remain the ones used to resolve this batch's dependencies.
    private JObject ReadProfile()
    {
        version.Validate();
        _ = Child(instance.Root, $"versions/{Leaf(instance.Id)}/{instance.Id}.json");
        var metadata = LaunchPlan.ValidateIsolation(instance);
        // InstanceService only accepts a complete version profile for this
        // operation. The folder's display name is not a Minecraft version.
        if (metadata["inheritsFrom"] != null || (string?)metadata["id"] != instance.Version ||
            (string?)metadata["pcllfFabric"] != instance.Fabric)
            throw new IOException("实例版本或加载器已更改，请刷新并重新选择实例。");
        return metadata;
    }

    internal void ValidateDirectory()
    {
        if (!JToken.DeepEquals(profile, ReadProfile()))
            throw new IOException("实例的版本文件已更改，请刷新并重新选择实例。");
        parent.Validate();
        _ = Child(parent.LogicalPath, Path.GetFileName(Folder));
        if (level != null && (!File.Exists(level) || new FileInfo(level).LinkTarget != null))
            throw new IOException("存档已变化，请重新选择。");
    }

    internal void Validate()
    {
        ValidateDirectory();
        modTarget?.Validate();
        original?.Validate();
        if ((original == null && (Directory.Exists(Folder) || File.Exists(Folder))) || !Scan().SequenceEqual(snapshot))
            throw new IOException("目标目录或模组列表已更改，请重新检查。");
    }

    private bool CheckLockPaths()
    {
        if (feature is not (PackFeature.Mods or PackFeature.ResourcePacks or PackFeature.Shaders)) return false;
        _ = Child(parent.LogicalPath, "PCL/ResourceUpdateLocks.json");
        _ = Child(parent.LogicalPath, "PCL/ResourceUpdateLocks.json.lock");
        return Directory.Exists(Child(parent.LogicalPath, "PCL"));
    }

    // A new file must not silently shadow an explicitly disabled mod. Keep disabled
    // files out of the online lookup, but respect both forms of their local name.
    internal void ValidateWrite(string name)
    {
        PackGuard.ThrowIfLocked(feature);
        if (CheckLockPaths()) ResourceUpdateLocks.Check(Child(Folder, name));
        if (!scanMods || !Directory.Exists(Folder)) return;
        foreach (var path in Directory.EnumerateFileSystemEntries(Folder))
        {
            string leaf = Path.GetFileName(path);
            string enabled = ModFileNames.EnabledPath(leaf);
            if (enabled != leaf && name.Equals(enabled, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"已有同名的禁用模组 {leaf}，请先在模组管理中确认是否启用。");
        }
    }

    // No store exists in a new game directory. Avoid creating a permanent sidecar on an
    // otherwise empty installation. Existing stores are always refreshed under the lease.
    internal IDisposable? ReserveWrites(IEnumerable<CatalogFile> files) => CheckLockPaths()
        ? ResourceUpdateLocks.BeginReplace(files.Select(file => Child(Folder, file.Name))) : null;

    internal CatalogInstallPlan Plan(IEnumerable<CatalogFile> files, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate();
        var unique = new Dictionary<string, CatalogFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var name = InstanceResourceNameRules.SafeName(Leaf(file.Name));
            if (!LauncherContentDownload.IsFileName(name) || file.Size is <= 0 or > (1L << 30) ||
                file.Hash is not { Length: 128 } || !file.Hash.All(char.IsAsciiHexDigit) ||
                Downloads.Trusted(file.Url).Host != "cdn.modrinth.com")
                throw new InvalidDataException("资源下载信息无效：" + name);
            if (!unique.TryAdd(name, file) && (file.Size != unique[name].Size ||
                !string.Equals(file.Hash, unique[name].Hash, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("下载清单中存在同名但内容不同的文件：" + name);
        }
        var pending = new List<CatalogFile>();
        var retained = new List<CatalogFile>();
        foreach (var file in unique.Values)
        {
            token.ThrowIfCancellationRequested();
            var path = Child(Folder, file.Name);
            if (File.Exists(path) && Matches(path, file, token)) retained.Add(file);
            else if (File.Exists(path) || Directory.Exists(path))
                throw new IOException($"已存在不同内容的同名资源，已保留原文件：{file.Name}");
            else
            {
                ValidateWrite(file.Name);
                pending.Add(file);
            }
        }
        return new(this, pending.AsReadOnly(), retained);
    }

    internal static bool Matches(string path, CatalogFile file, CancellationToken token)
    {
        var info = new FileInfo(path);
        return info.Exists && info.LinkTarget == null && info.Length == file.Size &&
            InstalledModHashes.Matches(path, file.Hash, token);
    }
}

public sealed class CatalogInstallPlan
{
    private readonly CatalogTarget target;
    private readonly IReadOnlyList<CatalogFile> retained;
    public IReadOnlyList<CatalogFile> Files { get; }

    internal CatalogInstallPlan(CatalogTarget target, IReadOnlyList<CatalogFile> files, IReadOnlyList<CatalogFile> retained)
    {
        this.target = target;
        this.retained = retained;
        Files = files;
    }

    internal async Task Publish(IProgress<Transfer> progress, CancellationToken token, Action? validateTarget,
        Func<IEnumerable<Fetch>, int, IProgress<Transfer>, CancellationToken, Task> batch)
    {
        void Validate()
        {
            token.ThrowIfCancellationRequested();
            validateTarget?.Invoke();
            token.ThrowIfCancellationRequested();
            target.Validate();
            foreach (var file in retained)
                if (!CatalogTarget.Matches(Child(target.Folder, file.Name), file, token))
                    throw new IOException("已有资源已更改，请重新检查：" + file.Name);
        }

        Validate();
        if (Files.Count == 0) return;
        foreach (var file in Files) target.ValidateWrite(file.Name);
        // Stage beside the resource directory. The game cannot see partial files in mods/.
        using var stage = new ModDownloadStage(target.Parent);
        var downloads = Files.Select((file, index) =>
            new Fetch(file.Url, stage.Payload(index, file.Name), file.Hash, file.Size)).ToArray();
        await batch(downloads, 3, new FileProgress(progress, Files), token).ConfigureAwait(false);
        Validate();
        using var lease = target.ReserveWrites(Files);
        foreach (var file in Files)
        {
            target.ValidateWrite(file.Name);
            string path = Child(target.Folder, file.Name);
            if (File.Exists(path) || Directory.Exists(path))
                throw new IOException("目标文件已存在，已保留原文件：" + file.Name);
        }

        bool created = !Directory.Exists(target.Folder);
        DirectoryBinding? destination = null;
        var published = new List<CatalogFile>();
        try
        {
            token.ThrowIfCancellationRequested();
            if (created) Directory.CreateDirectory(target.Folder);
            destination = DirectoryBinding.Capture(target.Folder);
            for (int index = 0; index < Files.Count; index++)
            {
                var file = Files[index];
                var payload = stage.Payload(index, file.Name);
                if (!CatalogTarget.Matches(payload, file, token))
                    throw new IOException("资源暂存文件校验失败：" + file.Name);
                validateTarget?.Invoke();
                target.ValidateDirectory();
                destination.Validate();
                target.ValidateWrite(file.Name);
                token.ThrowIfCancellationRequested();
                File.Move(payload, Child(target.Folder, file.Name), overwrite: false);
                published.Add(file);
            }
            target.ValidateDirectory();
            destination.Validate();
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            var failures = new List<Exception>();
            foreach (var file in published.AsEnumerable().Reverse())
            {
                try
                {
                    ModDownloadStage.RollbackPublishedFile(destination!, file.Name, input =>
                        input.Length == file.Size && Convert.ToHexString(SHA512.HashData(input))
                            .Equals(file.Hash, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            if (created && destination != null)
            {
                try
                {
                    destination.Validate();
                    if (!Directory.EnumerateFileSystemEntries(target.Folder).Any()) Directory.Delete(target.Folder);
                }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            if (failures.Count > 0)
                throw new IOException("资源安装失败，部分文件未能回滚，请检查目标目录。" + Environment.NewLine +
                    string.Join(Environment.NewLine, failures.Select(item => item.Message)), new AggregateException([error, .. failures]));
            throw;
        }
    }

    private sealed class FileProgress(IProgress<Transfer> progress, IReadOnlyList<CatalogFile> files) : IProgress<Transfer>
    {
        public void Report(Transfer value)
        {
            if (int.TryParse(Path.GetFileNameWithoutExtension(value.Label), out int index) && index >= 0 && index < files.Count)
                value = value with { Label = files[index].Name };
            progress.Report(value);
        }
    }
}
