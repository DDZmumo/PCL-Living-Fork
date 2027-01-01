// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using System.Security.Cryptography;
using PCLCS;
using PCLCS.Applications;
using PCLLF.Desktop.Platform;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

// Values match InstanceResourceKindRules and InstanceResourceFileRules.
public enum AssetKind { Screenshot = 1, ResourcePack, ShaderPack, Schematic }

public sealed record AssetEntry(string Name, bool Directory, long Length, DateTime ModifiedUtc,
    DateTime CreatedUtc, bool Locked)
{
    public string Detail => (Directory ? "文件夹" : InstanceResourceDetailsRules.FormatSize(Length)) +
        "  ·  " + ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm") + (Locked ? "  ·  已锁定" : "");
}

public sealed record AssetPreview(string Detail, byte[]? Image);

/// <summary>A directory snapshot is bound to one instance, resource kind and breadcrumb.</summary>
public sealed partial class AssetLibrary(Instance game, AssetKind kind, string relative = "")
{
    public string Title => InstanceResourceKindRules.Title((int)kind);
    public bool Packs => kind is AssetKind.ResourcePack or AssetKind.ShaderPack;
    public bool CanLock => Packs && relative == "";

    private void RequireEditable()
    {
        if (ModpackPolicy.Resource((int)kind) is { } feature) PackGuard.ThrowIfLocked(feature);
    }

    private string Folder()
    {
        if (!Enum.IsDefined(kind) || !game.HasDataDirectory || new DirectoryInfo(game.Root).LinkTarget != null)
            throw new IOException("请检查游戏目录及实例配置。");
        var data = game.Isolated ? Child(game.Root, "versions/" + Leaf(game.Id)) : game.Root;
        var folder = Child(data, InstanceResourceKindRules.FolderName((int)kind));
        if (relative != "")
        {
            if (relative.Split('/').Any(s => s.StartsWith('.'))) throw new IOException("请使用资源列表中的目录。");
            folder = Child(folder, relative);
        }
        return folder;
    }

    public string DirectoryPath => Folder();

    private void CheckLockPaths()
    {
        Child(game.Data, "PCL/ResourceUpdateLocks.json");
        Child(game.Data, "PCL/ResourceUpdateLocks.json.lock");
    }

    public AssetEntry[] List(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = new DirectoryInfo(DirectoryPath);
        if (!folder.Exists) return [];
        if (CanLock) CheckLockPaths();
        var result = new List<AssetEntry>();
        foreach (var info in folder.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (info.Name.StartsWith('.') || info.Name.IndexOfAny([':', '\\']) >= 0 ||
                    info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                bool dir = info is DirectoryInfo;
                if (!dir && !InstanceResourceFileRules.AcceptFile((int)kind, info.Name)) continue;
                result.Add(new(info.Name, dir, dir ? 0 : ((FileInfo)info).Length, info.LastWriteTimeUtc,
                    info.CreationTimeUtc, CanLock && !dir && ResourceUpdateLocks.IsLocked(info.FullName)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A disappearing or unreadable entry should not hide the rest of the list.
            }
        }
        return result.ToArray();
    }

    public string Resolve(AssetEntry item)
    {
        var folder = DirectoryPath;
        if (item.Name.StartsWith('.') || item.Name.Contains('/') ||
            !item.Directory && !InstanceResourceFileRules.AcceptFile((int)kind, item.Name))
            throw new IOException("资源名称无效。");
        var path = Child(folder, item.Name);
        var entry = new InstanceResourceEntryData { FullPath = path, IsDirectory = item.Directory,
            Length = item.Length, ModifiedUtc = item.ModifiedUtc, CreatedUtc = item.CreatedUtc };
        InstanceResourceEntryValidator.ValidateEntry(folder, entry, (_, _) =>
        {
            if (Directory.Exists(path) != item.Directory || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("资源已变化，请刷新后重试。");
        });
        return path;
    }

    // Defer all archive I/O and screenshot reads until a virtualized row enters the viewport.
    public AssetPreview Preview(AssetEntry item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Resolve(item);
        byte[]? Read(Stream input, long length, int limit)
        {
            if (length <= 0 || length > limit) return null;
            byte[] data = new byte[(int)length];
            for (int offset = 0; offset < data.Length; offset += 65536)
            {
                ct.ThrowIfCancellationRequested();
                input.ReadExactly(data, offset, Math.Min(65536, data.Length - offset));
            }
            return data;
        }
        byte[]? Local(string file, int limit)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(file)) return null;
            using var stream = LauncherWorkspace.OpenRegularFile(file);
            return Read(stream, stream.Length, limit);
        }
        if (!Packs) return new(item.Detail, kind == AssetKind.Screenshot && !item.Directory ? Local(path, 64 << 20) : null);
        byte[]? picture, metadata;
        if (item.Directory)
        {
            picture = Local(Child(path, "pack.png"), 4 << 20);
            metadata = Local(Child(path, "pack.mcmeta"), 1 << 20);
        }
        else
        {
            using var file = LauncherWorkspace.OpenRegularFile(path);
            using var zip = InstanceResourcePackageRules.OpenRead(file);
            byte[]? Part(string name, int max)
            {
                ct.ThrowIfCancellationRequested();
                if (zip.GetEntry(name) is not { } part) return null;
                using var stream = part.Open();
                return Read(stream, part.Length, max);
            }
            picture = Part("pack.png", 4 << 20);
            metadata = Part("pack.mcmeta", 1 << 20);
        }
        string detail = "";
        if (metadata != null)
        {
            try { InstanceResourceDetailsRules.ApplyPackMetadata(System.Text.Encoding.UTF8.GetString(metadata),
                ref detail, text => text.ReplaceLineEndings(" ")); }
            catch (Exception e) when (e is Newtonsoft.Json.JsonException or InvalidOperationException or ArgumentException) { }
        }
        return new(detail.Trim(' ', '·'), picture);
    }

    public void Lock(AssetEntry[] selection, bool value, CancellationToken ct)
    {
        RequireEditable();
        if (!CanLock || selection.Any(item => item.Directory)) throw new IOException("仅可锁定顶层资源文件。");
        CheckLockPaths();
        var paths = selection.Select(Resolve).ToArray();
        ct.ThrowIfCancellationRequested();
        ResourceUpdateLocks.SetLocked(paths, value);
    }

    public void Rename(AssetEntry item, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireEditable();
        string source = Resolve(item);
        name = InstanceResourceNameRules.SafeName(Leaf(name));
        if (name == item.Name) return;
        if (item.Directory) ResourceTrash.CheckFolder(source, ct);
        if (!item.Directory && !Path.GetExtension(name).Equals(Path.GetExtension(item.Name), StringComparison.OrdinalIgnoreCase))
            throw new IOException("重命名时请保留原扩展名。");
        string destination = Free(DirectoryPath, name);
        if (CanLock) CheckLockPaths();
        ct.ThrowIfCancellationRequested();
        if (!item.Directory && CanLock) ResourceUpdateLocks.Rename(source, destination);
        else Move(source, destination, item.Directory);
    }

    public Task DeleteAsync(AssetEntry[] selection, CancellationToken ct, DesktopFiles files) =>
        DeleteAsync(selection, ct, files.MoveToTrash);

    internal async Task DeleteAsync(AssetEntry[] selection, CancellationToken ct, Func<string, CancellationToken, Task> move)
    {
        ct.ThrowIfCancellationRequested();
        if (selection.Length == 0) return;
        RequireEditable();
        var folder = DirectoryBinding.Capture(DirectoryPath);
        var paths = selection.Select(Resolve).ToArray();
        if (CanLock) CheckLockPaths();
        // These locks govern updates. Explicit removal preserves the preference if the
        // user restores the file through their desktop's recycle bin.
        using var lease = CanLock ? ResourceUpdateLocks.BeginStatusChange(paths) : null;
        await ResourceTrash.Delete(paths, i =>
        {
            RequireEditable();
            folder.Validate(DirectoryPath);
            if (Resolve(selection[i]) != paths[i]) throw new IOException("所选资源已改变，请刷新后重试。");
        }, ct, move).ConfigureAwait(false);
    }

    private static void Move(string from, string to, bool directory)
    {
        if (directory) Directory.Move(from, to);
        else File.Move(from, to);
    }

    private static string Free(string folder, string name)
    {
        var target = Child(folder, name);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("已存在同名资源，未覆盖：" + name);
        return target;
    }

    public void Import(string[] paths, IProgress<Transfer> progress, CancellationToken ct)
    {
        RequireEditable();
        Copy(paths, DirectoryPath, true, progress, ct);
    }

    public void Export(AssetEntry[] selection, string destination, IProgress<Transfer> progress, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(destination) || !Directory.Exists(destination)) throw new IOException("请选择已有的导出目录。");
        Copy(selection.Select(Resolve).ToArray(), destination, false, progress, ct);
    }

    private void Copy(string[] paths, string destination, bool importing, IProgress<Transfer> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (new DirectoryInfo(destination).LinkTarget != null) throw new IOException("目标不能是链接。");
        // Check the actual destination even when an ancestor is a system alias or the
        // library has not been created yet. Do not create a stage inside a source tree.
        string existing = destination;
        while (!Directory.Exists(existing))
            existing = Path.GetDirectoryName(existing) ?? throw new IOException("找不到目标目录。");
        var anchor = DirectoryBinding.Capture(existing);
        var physical = Path.GetFullPath(Path.GetRelativePath(existing, destination), anchor.PhysicalPath);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = paths.Select(path =>
        {
            ct.ThrowIfCancellationRequested();
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            bool dir = Directory.Exists(source);
            string leaf = Leaf(Path.GetFileName(source));
            string name = importing ? InstanceResourceNameRules.SafeName(leaf) : dir ? leaf + ".zip" : leaf;
            if (!names.Add(name)) throw new IOException("选择了同名资源：" + name);
            if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("不支持导入或导出链接。");
            if (!dir && !InstanceResourceFileRules.AcceptFile((int)kind, name)) throw new IOException("文件格式不符：" + name);
            _ = Free(destination, name);
            var binding = DirectoryBinding.Capture(dir ? source : Path.GetDirectoryName(source)!);
            if (dir && (Path.GetRelativePath(binding.PhysicalPath, physical) == "." ||
                physical.StartsWith(binding.PhysicalPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("不能把目录复制到自身内部。");
            return (source, name, dir, binding);
        }).ToArray();
        anchor.Validate();
        Directory.CreateDirectory(destination);
        var outputRoot = DirectoryBinding.Capture(destination);
        outputRoot.Validate(physical);
        var stage = Free(outputRoot.PhysicalPath, ".pcl-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        var staging = DirectoryBinding.Capture(stage);
        var published = new List<(string Name, bool Folder, CopyStamp[] Contents)>();
        void Validate()
        {
            anchor.Validate();
            outputRoot.Validate();
            staging.Validate();
            if (importing) outputRoot.Validate(DirectoryPath);
        }
        try
        {
            int index = 0;
            foreach (var (source, name, dir, binding) in files)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report(new(index, files.Length * 2, name));
                index++;
                Validate();
                binding.Validate();
                var temp = Child(stage, name);
                if (!importing && dir)
                {
                    using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                        CopyEntry(source, "", 0, ct, archive);
                    DesktopTransfer.Written(output.Length);
                }
                else CopyEntry(source, temp, 0, ct);
                binding.Validate();
                Validate();
                if (!importing || !Packs) continue;
                if (!dir) InstanceResourcePackageRules.ValidatePackage(temp, (int)kind);
                else if (kind == AssetKind.ResourcePack ? !File.Exists(Child(temp, "pack.mcmeta")) :
                    !Directory.Exists(Child(temp, "shaders")))
                    throw new IOException("文件夹缺少资源包或光影包的必要文件：" + name);
            }
            foreach (var (_, name, dir, binding) in files)
            {
                ct.ThrowIfCancellationRequested();
                Validate();
                var temp = Child(stage, name);
                var contents = Stamp(temp, ct).ToArray();
                binding.Validate();
                Validate();
                if (importing) RequireEditable();
                ct.ThrowIfCancellationRequested();
                Move(temp, Free(outputRoot.PhysicalPath, name), importing && dir);
                published.Add((name, importing && dir, contents));
                progress.Report(new(++index, files.Length * 2, index == files.Length * 2 ? "复制完成" : name));
            }
            ct.ThrowIfCancellationRequested();
            Validate();
            if (importing) RequireEditable();
        }
        catch (Exception failure)
        {
            // Only take back our own unchanged copies. A user may already have edited a
            // published file or added new children to a newly imported directory.
            List<Exception> errors = [failure];
            foreach (var item in published.AsEnumerable().Reverse())
            {
                try
                {
                    Validate();
                    var path = Child(outputRoot.PhysicalPath, item.Name);
                    if (!File.Exists(path) && !Directory.Exists(path)) continue;
                    if (!Stamp(path, CancellationToken.None).SequenceEqual(item.Contents))
                        throw new IOException("已保留复制后发生变化的资源：" + item.Name);
                    Validate();
                    Move(path, Free(stage, item.Name), item.Folder);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count != 1) throw new AggregateException("部分资源无法安全回滚，请检查目标目录。", errors);
            throw;
        }
        finally
        {
            // The stage name alone does not grant ownership of a replacement directory.
            staging.Validate();
            Directory.Delete(staging.PhysicalPath, recursive: true);
        }
    }

    private readonly record struct CopyStamp(string Relative, string? Digest);

    private static IEnumerable<CopyStamp> Stamp(string path, CancellationToken ct, string relative = "", int depth = 0)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 64 || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("复制的资源中出现链接或目录层级过深。");
        if (!Directory.Exists(path))
        {
            using var input = LauncherWorkspace.OpenRegularFile(path);
            var hash = SHA256.HashDataAsync(input, ct).AsTask().GetAwaiter().GetResult();
            yield return new(relative, Convert.ToHexString(hash));
            yield break;
        }
        yield return new(relative, null);
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            foreach (var item in Stamp(Child(path, entry.Name), ct, relative + "/" + entry.Name, depth + 1))
                yield return item;
    }

    private static void CopyEntry(string source, string target, int depth, CancellationToken ct, ZipArchive? archive = null)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 64 || File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("资源包含链接或目录嵌套过深。");
        if (Directory.Exists(source))
        {
            if (archive == null) Directory.CreateDirectory(target);
            foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name.Equals(ResourceTrash.LegacyFolder, StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.StartsWith(".pcl-update-", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.StartsWith(".pcl-import-", StringComparison.OrdinalIgnoreCase)) continue;
                string next = archive == null ? Child(target, entry.Name) :
                    target == "" ? entry.Name : target + "/" + entry.Name;
                CopyEntry(Child(source, entry.Name), next, depth + 1, ct, archive);
            }
            return;
        }
        using var input = LauncherWorkspace.OpenRegularFile(source);
        using Stream output = archive == null ? new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None) :
            archive.CreateEntry(target, CompressionLevel.Fastest).Open();
        long expected = input.Length;
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int count = input.Read(buffer);
                if (count == 0) break;
                if (input.Position > expected) throw new IOException("文件已改变，请重试。");
                DesktopTransfer.Read(count);
                output.Write(buffer, 0, count);
                if (archive == null) DesktopTransfer.Written(count);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        if (expected != input.Position || expected != input.Length) throw new IOException("文件已改变，请重试。");
    }
}
