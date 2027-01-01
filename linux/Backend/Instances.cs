using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed record Instance(string Root, string Id, string Version, string? Problem)
{
    public bool SelectedByCore { get; init; }
    public bool StarredByCore { get; init; }
    public bool HiddenByCore { get; init; }
    public Guid? ManagedId { get; init; }
    public PCLCS.Applications.DesktopManagedSelection? ManagedSelection { get; init; }
    public string Folder => Path.Combine(Root, "versions", Id);
    public string? Fabric { get; init; }
    public LoaderComponent? Component { get; init; }
    public string? OptiFine { get; init; }
    public string? OptiFineFile { get; init; }
    public string? LiteLoader { get; init; }
    public string? ClientVersion { get; init; }
    public string LoaderName => Component?.Name ?? (Fabric != null ? "Fabric" : LiteLoader != null ? "LiteLoader" : "原版");
    public string? LoaderVersion => Component?.Version ?? Fabric ?? LiteLoader;
    public string? LoaderKey => LoaderVersion == null ? null : LoaderName.ToLowerInvariant();
    public bool HasLoader => !string.IsNullOrEmpty(LoaderVersion);
    public bool MatchesLoader(IEnumerable<string> supported) =>
        HasLoader && supported.Contains(LoaderName, StringComparer.OrdinalIgnoreCase);
    internal ModLoaders LoaderFlags => LoaderKey switch
    {
        "fabric" or "quilt" => ModLoaders.Fabric,
        "forge" => ModLoaders.Forge,
        "neoforge" => ModLoaders.NeoForge,
        "liteloader" => ModLoaders.LiteLoader,
        _ => ModLoaders.None
    };
    public string ClientFolder => ClientVersion == null ? Folder :
        LibraryFiles.Child(Root, "versions/" + LibraryFiles.Leaf(ClientVersion));
    public string ClientFile => LibraryFiles.Child(ClientFolder, LibraryFiles.Leaf(ClientVersion ?? Id) + ".jar");
    public string? ProfileId { get; init; }
    public string? Logo { get; init; }
    public bool Isolated { get; init; }
    internal bool DisableJavaWrapper { get; init; }
    internal bool DisableLwjglAgent { get; init; }
    internal bool DisableKeybindPatch { get; init; }
    public int Java { get; init; } = 17;
    internal MeloongCore.ValueRange<Version>? JavaRequirement { get; init; }
    internal string? JavaComponent { get; init; }
    public bool Accepts(JavaRuntime runtime, PCLLF.Desktop.Platform.DesktopTarget? target = null)
    {
        if (!runtime.Supports(runtime.Major, target)) return false;
        // A hand-built plan with only a major number carries no proof of a
        // compatible patch/build. Only a verified probe can widen selection.
        if (runtime.ProbedVersion == null || JavaRequirement == null) return runtime.Major == Java;
        return runtime.ProbedVersion.Major == runtime.Major && JavaRequirement.Contains(GameSettings.VersionOf(runtime));
    }
    public bool HasDataDirectory => Problem == null && ManagedId == null;
    public string Data => HasDataDirectory ? Isolated ? Folder : Root :
        throw new IOException("无法确定此实例的游戏目录，请先检查实例配置。");
    public string Loader => string.Join(" · ", new[] {
        HasLoader ? $"{LoaderName} {LoaderVersion}" : OptiFine == null ? "原版" : null,
        Component != null && LiteLoader != null ? "LiteLoader " + LiteLoader : null,
        OptiFine != null ? "OptiFine " + OptiFine : null
    }.Where(value => value != null));
    public string Label => $"{Id}  ·  {Problem ?? Loader}";
    public override string ToString() => Label;
}

public interface IInstanceService
{
    IReadOnlyList<Instance> Scan(string root, CancellationToken token);
}

public sealed class InstanceService : IInstanceService
{
    public static Instance? InitialSelection(IReadOnlyList<Instance> list, string? preferred)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return list.FirstOrDefault(item => item.Id.Equals(preferred, comparison))
            ?? list.FirstOrDefault(item => item.SelectedByCore && item.Problem == null)
            ?? list.FirstOrDefault(item => !item.HiddenByCore && item.Problem == null)
            ?? list.FirstOrDefault(item => !item.HiddenByCore);
    }

    public IReadOnlyList<Instance> Scan(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root)) throw new IOException("请填写游戏目录的绝对路径。");
        root = Path.GetFullPath(root);
        var versions = Path.Combine(root, "versions");
        if (!Directory.Exists(versions)) throw new DirectoryNotFoundException("请选择包含 versions 文件夹的游戏目录。");
        // Core owns discovery, ordering, installation markers, MMC identity and the
        // saved candidate. The desktop still checks whether it can launch the entry.
        var snapshot = PCLCS.Applications.InstanceCatalogService.Scan(root, token);
        var found = new Instance[snapshot.Instances.Count];
        void ReadEntry(int index)
        {
            token.ThrowIfCancellationRequested();
            var entry = snapshot.Instances[index];
            var inspected = entry.Managed
                ? ManagedInstances.CatalogEntry(root, entry, token)
                : Inspect(root, entry.Id, token);
            found[index] = inspected with {
                SelectedByCore = entry.Id == snapshot.SelectedId, StarredByCore = entry.Starred,
                HiddenByCore = entry.Card == 1, ManagedId = entry.ManagedId, Logo = entry.Logo
            };
        }
        if (found.Length < 8)
            for (int i = 0; i < found.Length; i++) ReadEntry(i);
        else
            Parallel.For(0, found.Length, new ParallelOptions { CancellationToken = token,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4) }, ReadEntry);
        return found;
    }

    private static Instance Inspect(string root, string directory, CancellationToken token)
    {
        var id = Path.GetFileName(directory);
        try
        {
            return DesktopGameProfile.Read(root, id, token).Game;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new(root, id, "", "版本信息不可用 · " + e.Message);
        }
    }

    public static bool SupportedRelease(string version) =>
        System.Text.RegularExpressions.Regex.IsMatch(version, @"\A(?:1\.(?:[6-9]|[1-9][0-9])|(?:2[6-9]|[3-9][0-9])\.[0-9]{1,2})(?:\.[0-9]{1,3})?\z");

    internal static JObject Read(string directory, string id)
    {
        var path = Path.Combine(directory, id + ".json");
        if (!File.Exists(path)) throw new FileNotFoundException($"缺少 {id}.json");
        using var stream = PCLCS.Applications.LauncherWorkspace.OpenRegularFile(path);
        if (stream.Length is <= 0 or > (16 << 20)) throw new InvalidDataException("版本配置大小无效。");
        using var input = new StreamReader(stream);
        var json = JObject.Parse(input.ReadToEnd());
        if (json["patches"] is JArray && json["time"] == null) return json;
        if (json["libraries"] == null && json["inheritsFrom"]?.Type == JTokenType.String)
            json["libraries"] = new JArray();
        if (json["id"]?.Type != JTokenType.String || json["libraries"] is not JArray)
            throw new InvalidDataException("版本 JSON 缺少 id 或 libraries。");
        return json;
    }
}
