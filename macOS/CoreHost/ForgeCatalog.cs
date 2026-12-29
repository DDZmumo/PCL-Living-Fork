// SPDX-License-Identifier: MPL-2.0
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;
internal static partial class Program {
    // Keep LF's original version parsing, including NeoForge on 1.20.1 and the
    // newer year.minor.patch scheme. The UI cannot supply a download URL.
    static object LoaderVersions(JObject input) {
        string mc = input.Value<string>("minecraft") ?? "";
        string channel = input.Value<string>("loader") ?? "";
        bool neo = channel == "neoforge";
        if ((!neo && channel != "forge") || !Regex.IsMatch(mc, @"\A[0-9]{1,3}(?:\.[0-9]{1,3}){1,2}\z"))
            throw new InvalidDataException("该 Minecraft 版本没有可用的加载器。");
        using var xml = XmlReader.Create(new StringReader(input.Value<string>("metadata") ?? ""), new XmlReaderSettings {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 3145728
        });
        var root = XDocument.Load(xml).Root;
        string group = neo ? "net.neoforged" : "net.minecraftforge";
        string package = neo && mc != "1.20.1" ? "neoforge" : "forge";
        if (root?.Name != "metadata" || root.Element("groupId")?.Value != group || root.Element("artifactId")?.Value != package)
            throw new InvalidDataException("加载器版本清单不匹配。");
        var rows = root.Element("versioning")?.Element("versions")?.Elements("version")
            ?? throw new InvalidDataException("无法读取加载器版本。");
        var choices = new List<(MinecraftForgelikeEntryData Build, string Id)>();
        foreach (string file in rows.Select(x => x.Value.Trim()).Distinct(StringComparer.Ordinal)) {
            string version = file;
            if (package == "forge") {
                if (!file.StartsWith(mc + "-", StringComparison.Ordinal)) continue;
                version = file[(mc.Length+1)..];
            }
            if (!Regex.IsMatch(version, @"\A[0-9]{1,6}(?:\.[0-9]{1,6}){2,3}(?:-(?:beta|alpha)(?:\.[0-9]{1,6})?)?\z")) continue;
            if (package == "forge" && (version.Contains('-') || version.Count(c => c == '.') != 2)) continue;
            if (package == "neoforge" && (file.StartsWith("0.",StringComparison.Ordinal) || file.Contains("1.20.1",StringComparison.Ordinal))) continue;
            MinecraftForgelikeEntryData entry = neo
                ? new MinecraftNeoForgeEntry(file)
                : new MinecraftForgeVersionEntry(version,null,mc) { Category = "installer" };
            if (entry.Inherit == mc) choices.Add((entry,file));
        }
        return new { versions = choices.OrderByDescending(v => v.Build.Version)
            .ThenBy(v => v.Build is MinecraftNeoForgeEntry { IsBeta:true }).Select(v => new {
                id = v.Id, version = v.Build.VersionName, beta = v.Build is MinecraftNeoForgeEntry { IsBeta:true }
            }).ToArray() };
    }
}
