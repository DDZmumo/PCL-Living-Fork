// SPDX-License-Identifier: MPL-2.0
using System.Text;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // Match ResourceDetailPageDownloads' order and SafeDisplay substitutions.
    // A translation is only a display hint. Never use it to match a platform
    // project, alter a CDN URI, verify a digest, or name a pack-owned payload.
    private static string? ResourceTranslation(WikiEntry? entry, string? original) {
        if (entry?.ChineseName is not {Length:>0} title || title == original) return null;
        string value = title.Split(" (",2,StringSplitOptions.None)[0].Split(" - ",2,StringSplitOptions.None)[0]
            .Replace("\\","＼").Replace("/","／").Replace("|","｜").Replace(":","：").Replace("<","＜")
            .Replace(">","＞").Replace("*","＊").Replace("?","？").Replace("\"","").Replace("： ","：").Trim();
        return value is "" or "." or ".." || value.Any(char.IsControl) ? null:value.Normalize();
    }
    private static string? ProjectTranslation(ResourcePlatforms platform,string? slug,string? name,string kind) =>
        kind is "mod" or "datapack" && slug is {Length:>0 and <=200} && name is {Length:>0 and <=500}
            ? ResourceTranslation(ResourceWikiIdentity.Resolve(WikiEntry.All.Value,platform,slug,name),name) : null;

    private static string? ModTranslation(string? id,string? name) {
        if (name is not {Length:>0 and <=500} || id is not {Length:>0 and <=200}) return null;
        var first = ResourceWikiIdentity.Resolve(WikiEntry.All.Value,ResourcePlatforms.Modrinth,id,name);
        var second = ResourceWikiIdentity.Resolve(WikiEntry.All.Value,ResourcePlatforms.CurseForge,id,name);
        if (first!=null && second!=null && first.Id!=second.Id) return null;
        return ResourceTranslation(first ?? second,name);
    }

    private static string ResourceLeaf(string original,string? translated,int format) {
        string name = Name(original);
        if (string.IsNullOrWhiteSpace(translated) || format==4) return name;
        string suggestion = format switch {
            0=>"【"+translated+"】"+name,
            1=>"["+translated+"] "+name,
            2=>translated+"-"+name,
            3=>Path.GetFileNameWithoutExtension(name)+"-"+translated+Path.GetExtension(name),
            _=>name
        };
        // Leave room for .disabled and the existing resource transition files.
        if (suggestion.Length>120 || Encoding.UTF8.GetByteCount(suggestion)>200) return name;
        return Name(suggestion);
    }

    private static string ResourceLeaf(JObject input,string project,string original) {
        int format = input.Value<int?>("resourceNaming") ?? 1;
        if (format is <0 or >4) throw new IOException("资源文件名格式无效。");
        if (format==4 || input.Value<string>("kind") is not ("mod" or "datapack") ||
            input["resourceNames"] is not JObject hints || hints[project] is not JObject hint ||
            hint.Value<string>("slug") is not {Length:>0 and <=200} slug || hint.Value<int?>("wiki") is not int wiki)
            return Name(original);
        var platform = IsCurse(project) ? ResourcePlatforms.CurseForge:ResourcePlatforms.Modrinth;
        // Re-derive the safe label from the embedded LF dictionary. The request
        // cannot inject an arbitrary translated path or an executable extension.
        var entry = WikiEntry.All.Value.FirstOrDefault(item=>item.Id==wiki &&
            item.Slugs.TryGetValue(platform,out var current) && string.Equals(current,slug,StringComparison.OrdinalIgnoreCase));
        string? title = ResourceTranslation(entry,null);
        return ResourceLeaf(original,title,format);
    }

    private static string MaintainTranslatedName(string before,string current,string next,string? translation) {
        if (translation != null && before!=current) {
            for (int i=0;i<4;i++)
                if (ResourceLeaf(current,translation,i) == before) return ResourceLeaf(next,translation,i);
        }
        return Name(next);
    }
}
