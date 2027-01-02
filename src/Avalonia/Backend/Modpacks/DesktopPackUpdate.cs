// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using PCLCS.Applications;
using static PCLLF.Desktop.Backend.LibraryFiles;
using PackEngine = PCLCS.PackUpdateEngine<PCLCS.PackUpdateFileData, PCLLF.Desktop.Backend.DesktopPack,
    PCLCS.PackUpdateChangeData<PCLCS.PackUpdateFileData>, PCLLF.Desktop.Backend.DesktopPackPlan, PCLLF.Desktop.Backend.Fetch>;

namespace PCLLF.Desktop.Backend;

internal sealed class DesktopPack : PackUpdatePackageData<PackUpdateFileData>, IQuiltPackPreview
{
    public string? QuiltVersion { get; set; }
}
internal sealed class DesktopPackPlan : PackUpdatePlanData<DesktopPack, PackUpdateChangeData<PackUpdateFileData>> { }
public sealed record DesktopPackDifference(string Path, string Action, string Detail);

public sealed class PackUpdateInterruptedException() : IOException(
    "上次文件修改被中断，请先在备份页恢复原实例，再重新检查整合包。");

// Hold the same instance and the same origin record from discovery to confirmation.
// Mutable ModpackOrigin.json is an index for discovery, never proof of authorship.
public sealed partial class DesktopPackUpdate
{
    private readonly DirectoryBinding folder;
    private readonly JObject? record;
    private readonly string? originHash;
    private readonly string? profileHash;
    private readonly string? setupHash;
    private readonly ManagedView? managed;
    public Instance Game { get; }
    public string Name { get; }
    public string? Version { get; }
    public string Minecraft { get; }
    public string? Platform { get; }
    public string? Project { get; }
    public string? Release { get; }
    public bool IsManaged => managed != null;
    public bool HasBaseline => !PackEngine.RequiresBaselineRepair(record);
    public bool IsCurseForge => Platform == "CurseForge";
    public bool Online => !PackGuard.Locked(PackFeature.OnlineUpdate) &&
        (Platform == "Modrinth" && ValidId(Project) || IsCurseForge && CurseForgePackFiles.Id(Project) &&
            (Release == null || CurseForgePackFiles.Id(Release)));
    public bool IsCurrent(CatalogFile item) => !string.IsNullOrWhiteSpace(Release) ? Release == item.VersionId : Version == item.Version;
    private static bool ValidId(string? id) => ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth, id, out _);

    public DesktopPackUpdate(Instance game, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Game = game;
        Name = game.Id;
        Minecraft = game.Version;
        if (!Path.IsPathFullyQualified(game.Root) || game.Id is "." or ".." || game.Id.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new IOException("实例路径无效，请重新选择。");
        folder = DirectoryBinding.Capture(Child(game.Root, "versions/" + game.Id));
        if (!game.HasDataDirectory)
        {
            managed = ManagedInstances.Read(game, token);
            if (managed.Details is not { } info) throw new IOException(managed.Diagnostic ?? "管理记录不完整，请先检查实例。");
            var verified = MmcInstancePlatformOriginBackend.ReadVerified(
                new(game.Folder, info.Id, info.Generation, info.PrimarySha256), token);
            Release = verified?.Identity.VersionId;
            Version = Release ?? Path.GetFileNameWithoutExtension(info.PackageName);
            Minecraft = info.Minecraft;
            Platform = verified?.Identity.Platform;
            Project = verified?.Identity.ProjectId;
            return;
        }
        MmcInstanceCapabilities.RequireLegacy(game.Folder, "读取整合包记录");
        CheckForInterruption();
        originHash = Digest(PackEngine.ManifestName, token);
        profileHash = Digest(game.Id + ".json", token);
        setupHash = Digest("PCL/Setup.ini", token);
        record = Engine().Detect(game.Folder);
        Version = (string?)record?["version"];
        if ((string?)record?["name"] is { Length: > 0 } name && name != Version) Name = name;
        Minecraft = (string?)record?["minecraft"] ?? game.Version;
        if (record?["source"] is JObject source)
        {
            Platform = (string?)source["platform"];
            Project = (string?)source["project"];
            Release = (string?)source["version"];
        }
        Validate(token);
    }

    private string? Digest(string relative, CancellationToken token)
    {
        var path = Child(Game.Folder, relative);
        if (Directory.Exists(path) || File.Exists(path) && new FileInfo(path).Length > 16 << 20)
            throw new IOException("实例配置文件无效或过大。");
        return PackEngine.Digest(path, "sha256", token);
    }

    internal void Validate(CancellationToken token, bool checkOrigin = true)
    {
        token.ThrowIfCancellationRequested();
        folder.Validate(Game.Folder);
        if (managed != null)
        {
            _ = ManagedInstances.ExistingDirectory(managed, MmcPathRole.Instance, token);
            return;
        }
        if (checkOrigin && originHash != Digest(PackEngine.ManifestName, token) ||
            profileHash != Digest(Game.Id + ".json", token) || setupHash != Digest("PCL/Setup.ini", token))
            throw new IOException("实例或整合包来源记录已更改，请重新检查。");
    }

    // Do this before contacting a provider or starting a new transaction.
    // Validate also runs inside a commit, while its own journal is pending.
    internal void CheckForInterruption()
    {
        if (!IsManaged && Engine().Pending(Game.Folder).Count > 0)
            throw new PackUpdateInterruptedException();
    }

    public async Task<CatalogFile[]> Versions(CancellationToken token)
    {
        if (!Online) throw new IOException("无法核实在线整合包项目。");
        if (IsManaged) return await ManagedVersionsAsync(token).ConfigureAwait(false);
        Validate(token);
        CheckForInterruption();
        if (IsCurseForge)
        {
            var files = await Task.Run(() => new CurseForgePackFiles().Versions(Project!, Release, token), token).ConfigureAwait(false);
            Validate(token);
            return files;
        }
        var detail = await Downloads.Json("https://api.modrinth.com/v2/project/" + Project, token).ConfigureAwait(false);
        if ((string?)detail["id"] != Project || (string?)detail["project_type"] != "modpack")
            throw new IOException("来源与所记录的整合包项目不符。");
        var versions = await Catalog.Files(Project!, "", "", token).ConfigureAwait(false);
        Validate(token);
        return versions.Where(file => ValidId(file.VersionId) && file.ProjectId == Project)
            .DistinctBy(file => file.VersionId).ToArray();
    }

    public Task<(bool Original, string[] Files)> InspectManagedZip(string archive, CancellationToken token) =>
        InspectManagedZip(archive, PackFeature.LocalUpdate, token);

    private async Task<(bool Original, string[] Files)> InspectManagedZip(string archive, PackFeature feature, CancellationToken token)
    {
        if (managed == null) throw new IOException("请选择 MMC 实例。");
        PackGuard.ThrowIfLocked(feature);
        Validate(token);
        using var source = await MmcArchiveSourceReader.ReadAsync(archive, cancellationToken: token).ConfigureAwait(false);
        var current = MmcInstanceInspector.Read(Game.Folder);
        Validate(token);
        return (source.PackageSha256 == current.Definition?.Origin.PackageSha256,
            source.Files.Select(file => file.RelativePath).ToArray());
    }

    internal JObject? Baseline => HasBaseline ? (JObject?)record?.DeepClone() : null;
    internal static PackEngine Engine(CurseForgePackFiles? origin = null, CancellationToken token = default)
    {
        var files = origin ?? new CurseForgePackFiles();
        return new(new()
        {
            CreateFile = () => new(), CreatePackage = () => new(), CreateChange = () => new(), CreatePlan = () => new(),
            EnsureWithin = (root, path) =>
            {
                var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                _ = Child(root, relative);
            },
            AtomicWrite = (file, bytes) => LocalGameDataStore.AtomicWrite(file, bytes, null, false),
            Request = (url, method, body) => files.Request(url, method, body, token),
            ParseVersion = files.Resolve,
            CreateDownload = (urls, path, hash) =>
            {
                var url = urls.FirstOrDefault(value => value.StartsWith("https://cdn.modrinth.com/data/", StringComparison.Ordinal));
                if (url == null) return files.Download(urls, path, hash);
                return new Fetch(url, path, hash);
            }
        });
    }
}
