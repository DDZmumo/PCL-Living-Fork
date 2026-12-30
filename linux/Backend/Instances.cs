using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Desktop.Backend;

public sealed record Instance(string Root, string Id, string Version, string? Problem)
{
    public bool SelectedByCore { get; init; }
    public bool StarredByCore { get; init; }
    public bool HiddenByCore { get; init; }
    public Guid? ManagedId { get; init; }
    public string Folder => Path.Combine(Root, "versions", Id);
    public string? Fabric { get; init; }
    public string? Logo { get; init; }
    public bool Isolated { get; init; }
    public int Java { get; init; } = 17;
    public bool HasDataDirectory => Problem == null && ManagedId == null;
    public string Data => HasDataDirectory ? Isolated ? Folder : Root :
        throw new IOException("无法确定此实例的游戏目录，请先检查实例配置。");
    public string Loader => Fabric == null ? "原版" : $"Fabric {Fabric}";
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
        var found = new List<Instance>(snapshot.Instances.Count);
        foreach (var entry in snapshot.Instances)
        {
            token.ThrowIfCancellationRequested();
            var inspected = entry.Managed
                ? new Instance(root, Path.GetFileName(entry.Id), entry.MinecraftVersion ?? "", "此实例由 MMC 管理，暂不支持直接启动")
                : Inspect(root, entry.Id);
            found.Add(inspected with {
                SelectedByCore = entry.Id == snapshot.SelectedId, StarredByCore = entry.Starred,
                HiddenByCore = entry.Card == 1, ManagedId = entry.ManagedId, Logo = entry.Logo
            });
        }
        return found;
    }

    private static Instance Inspect(string root, string directory)
    {
        var id = Path.GetFileName(directory);
        try
        {
            var json = Read(directory, id);
            var version = new McVersion(id, json);
            var fabric = json.Value<string>("pcllfFabric");
            var requirement = PCLCS.Applications.JavaCatalog.Requirements(version, json);
            var major = requirement.Lower?.Major ?? 17;
            var problem = json["inheritsFrom"] != null || version.HasOptiFine ||
                (version.ModLoaderVersions.Count != 0 && fabric == null) ? "需要独立的完整版本配置" :
                !IsModern(version.VanillaName) || (string?)json["id"] != version.VanillaName ||
                json["arguments"]?["jvm"] is not JArray ? "暂不支持该启动格式" : null;
            return new(root, id, version.VanillaName, problem) {
                Java = major, Fabric = fabric, Isolated = PCLCS.Applications.InstanceCatalogService
                    .ResolveInstanceIsolation(directory, json.Value<bool?>("pcllfIsolated"))
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new(root, id, "", "版本信息不可用 · " + e.Message);
        }
    }

    public static bool IsModern(string version) =>
        System.Text.RegularExpressions.Regex.IsMatch(version, @"\A1\.(19|20|21)(\.\d+)?\z");

    internal static JObject Read(string directory, string id)
    {
        var path = Path.Combine(directory, id + ".json");
        if (!File.Exists(path)) throw new FileNotFoundException($"缺少 {id}.json");
        var json = JObject.Parse(File.ReadAllText(path));
        if (json["id"]?.Type != JTokenType.String || json["libraries"] is not JArray)
            throw new InvalidDataException("版本 JSON 缺少 id 或 libraries。");
        return json;
    }
}
