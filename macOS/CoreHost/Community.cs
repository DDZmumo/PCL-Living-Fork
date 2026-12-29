// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;
internal static partial class Program {
    static ResourceTypes TypeFor(string? key) => key switch {
        "ItemMod" => ResourceTypes.Mod, "ItemPack" => ResourceTypes.ModPack,
        "ItemDataPack" => ResourceTypes.DataPack, "ItemMap" => ResourceTypes.Map,
        "ItemResourcePack" => ResourceTypes.ResourcePack, "ItemShader" => ResourceTypes.Shader,
        _ => throw new InvalidDataException("未知资源类型。")
    };
    static string Section(ResourceTypes value) => value switch {
        ResourceTypes.ModPack => "ItemPack", ResourceTypes.Map => "ItemMap",
        ResourceTypes.ResourcePack => "ItemResourcePack", ResourceTypes.Shader => "ItemShader",
        ResourceTypes.DataPack => "ItemDataPack", _ => "ItemMod"
    };
    static object Search(JObject request) {
        var cursor = new ResourceSearchResultData<ResourceProjectModelData> { ModrinthOffset = Math.Max(0,request.Value<int>("offset")) };
        var input = new ResourceSearchRequestData<ResourceProjectModelData, ResourceSearchResultData<ResourceProjectModelData>>(
            TypeFor(request.Value<string>("section")),cursor,20) {
            Sources = ResourcePlatforms.Modrinth, GameVersion = request.Value<string>("version") ?? "",
            SearchText = request.Value<string>("query") ?? "", Tag = request.Value<string>("tag") ?? "",
            ModLoaders = request.Value<string>("loader") switch {
                "Fabric" => ModLoaders.Fabric, "Forge" => ModLoaders.Forge, "NeoForge" => ModLoaders.NeoForge,
                "LiteLoader" => ModLoaders.LiteLoader, _ => ModLoaders.None
            }
        };
        var url = input.GetModrinthAddress(input.SearchText, false,20);
        return new { url };
    }
    static object Favorites(JObject request) {
        string file = Absolute(request,"file");
        var store = new ResourceFavoriteStore(file);
        if (!store.Reload()) throw store.LoadError ?? new IOException("收藏数据读取失败。");
        if (request["toggle"] is JObject item) {
            string id = item.Value<string>("id") ?? "";
            if (!ResourceFavoriteIdentity.TryCreate(ResourcePlatforms.Modrinth,id,out var identity)) throw new IOException("资源标识无效。");
            if (store.Contains(identity)) {
                if (!store.TryRemove([identity],out _,out var problem)) throw problem ?? new IOException("无法移出收藏。");
            } else {
                string section = item.Value<string>("section") ?? "ItemMod";
                var project = new JObject {
                    ["Platform"] = (int)ResourcePlatforms.Modrinth, ["Types"] = (int)TypeFor(section), ["Id"] = id,
                    ["Description"] = item.Value<string>("summary"), ["RawName"] = item.Value<string>("title"),
                    ["LogoUrl"] = item.Value<string>("icon"), ["DownloadCount"] = (int)Math.Clamp(item.Value<long>("downloads"),0,int.MaxValue),
                    ["Website"] = item.Value<string>("link"), ["Author"] = item.Value<string>("author"),
                    ["Slug"] = item.Value<string>("slug") ?? id, ["LastUpdate"] = item.Value<DateTime?>("updated") ?? DateTime.UtcNow,
                    ["Tags"] = item["tags"] ?? new JArray(), ["KnownGameVersions"] = item["versions"] ?? new JArray(),
                    ["Drops"] = new JArray(), ["ModLoaders"] = 0
                };
                var favorite = ResourceFavorite.FromMetadata(project,DateTime.UtcNow);
                if (!store.TryToggle(favorite,out _,out var problem)) throw problem ?? new IOException("无法保存收藏。");
            }
        }
        return new {
            items = store.Snapshot.Select(row => {
                var json = row.ProjectJson;
                return new {
                    id = row.Identity.ProjectId, section = Section(row.Types), title = row.Name, summary = row.Description,
                    author = (string?)json["Author"] ?? "", downloads = (int?)json["DownloadCount"] ?? 0,
                    icon = (string?)json["LogoUrl"] ?? "", versions = row.KnownGameVersions,
                    platform = row.Identity.Platform.ToString(), noteKey = row.Identity.ToString()
                };
            }).ToArray()
        };
    }
}
