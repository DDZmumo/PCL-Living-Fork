// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Tomlyn;
using Tomlyn.Model;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    static List<object> DependencyRows(string directory,MacDependency.Report report,string? selected,CancellationToken token) {
        var rows = new List<object>();
        if (!Directory.Exists(directory)) return rows;
        var byPath = report.Mods.ToLookup(m=>m.RootPath,StringComparer.Ordinal);
        var outgoing = report.Edges.Where(e=>!e.ConditionBypassed && e.Requirement.KindValue == ModDependencyKind.Required)
            .ToLookup(e=>e.Owner.RootPath,StringComparer.Ordinal);
        var incoming = outgoing.SelectMany(group=>group).SelectMany(edge=>edge.Providers
            .Where(p=>!p.IsBuiltin && p.RootPath!=edge.Owner.RootPath).Select(p=>(p.RootPath,edge.Owner)))
            .ToLookup(item=>item.RootPath,item=>item.Owner,StringComparer.Ordinal);
        var unmet = report.Edges.Where(e=>e.Evaluated && !e.ConditionBypassed &&
            e.Requirement.KindValue==ModDependencyKind.Required && e.StateValue==ModDependencyMatchState.Unsatisfied)
            .ToLookup(e=>e.Requirement.Id,e=>e.Owner,StringComparer.Ordinal);
        var affected = report.Issues.SelectMany(issue=>issue.RelatedMods.Append(issue.Owner)
            .Where(mod=>!mod.IsBuiltin).Select(mod=>(mod.RootPath,issue.Message)))
            .ToLookup(item=>item.RootPath,item=>item.Message,StringComparer.Ordinal);
        var duplicates = report.Issues.Where(i=>i.KindValue==ModDependencyIssueKind.DuplicateId)
            .SelectMany(i=>i.RelatedMods.Append(i.Owner)).Where(m=>!m.IsBuiltin && !m.IsNested)
            .Select(m=>m.RootPath).ToHashSet(StringComparer.Ordinal);
        long remainingIcons = 6L<<20;
        foreach (var item in new DirectoryInfo(directory).EnumerateFiles().OrderBy(f=>f.Name,StringComparer.Ordinal)) {
            token.ThrowIfCancellationRequested();
            if (item.Name.StartsWith('.') || item.LinkTarget != null || selected != null && selected != item.Name ||
                !item.Name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase) && !item.Name.EndsWith(".jar.disabled",StringComparison.OrdinalIgnoreCase))
                continue;
            string file = Under(directory,item.Name);
            var declarations = byPath[file].Where(m=>!m.IsNested).ToArray();
            var primary = declarations.FirstOrDefault(m=>!m.IsMetadataOnly) ?? declarations.FirstOrDefault();
            var info = ReadModPresentation(file,primary,remainingIcons);
            remainingIcons -= info.Icon?.Length ?? 0;
            bool enabled = item.Name.EndsWith(".jar",StringComparison.OrdinalIgnoreCase);
            var users = incoming[file].Select(owner=>owner.Display+" · "+Path.GetFileName(owner.RootPath));
            if (!enabled) {
                // Disabled JARs cannot be active providers. Show the requesting
                // owners without misrepresenting a declared ID as a solved edge.
                users = users.Concat(declarations.SelectMany(mod=>mod.Provides.Keys.Append(mod.Id))
                    .SelectMany(id=>unmet[id]).Select(owner=>owner.Display+" · "+Path.GetFileName(owner.RootPath)+" · 未满足"));
            }
            var required = outgoing[file].Where(e=>e.Evaluated && !e.Owner.IsCandidate)
                .Select(edge=> {
                    string providers = string.Join("、",edge.Providers.Where(mod=>mod.RootPath!=file)
                        .Select(mod=>mod.Name+" "+mod.Version).Distinct().Take(8));
                    string status = edge.StateValue switch {
                        ModDependencyMatchState.Satisfied => "满足",
                        ModDependencyMatchState.Unknown => "待确认",
                        _ => edge.Providers.Count == 0 ? "缺失":"版本不匹配"
                    };
                    return edge.Requirement.Display + " · " + status + (providers=="" ? "":" · "+providers);
                });
            if (!enabled) required = declarations.SelectMany(d=>d.Dependencies)
                .Where(dep=>dep.KindValue==ModDependencyKind.Required).Select(dep=>dep.Display+" · 未启用");
            rows.Add(new {
                id=item.Name, enabled,duplicate=duplicates.Contains(file),
                name=primary?.Name ?? Path.GetFileNameWithoutExtension(enabled ? item.Name:item.Name[..^9]),
                translatedName=ModTranslation(primary?.Id,primary?.Name),
                version=primary?.Version ?? "", summary=info.Summary, icon=info.Icon,
                loaderIDs=declarations.Select(d=>d.Id).Distinct().ToArray(),
                requires=required.Distinct().ToArray(),
                dependents=users.Distinct().ToArray(),
                issues=affected[file].Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().ToArray()
            });
        }
        if (selected != null && rows.Count==0) throw new IOException("未找到此模组，请刷新列表。");
        return rows;
    }

    // Never extract metadata or artwork to the game directory. Only open the
    // entry selected by the shared parser, and bound both bytes and pixel area.
    static (string Summary,byte[]? Icon) ReadModPresentation(string path,MacDependency.Mod? mod,long remaining) {
        if (mod == null) return ("",null);
        string summary = "";
        try {
            using var archive = ZipFile.OpenRead(path);
            if (!string.IsNullOrEmpty(mod.MetadataPath) &&
                archive.GetEntry(mod.MetadataPath) is {Length:>0 and <=1048576} metadata) {
                byte[] raw = new byte[metadata.Length];
                using (var data = metadata.Open()) data.ReadExactly(raw);
                string source = Encoding.UTF8.GetString(raw).TrimStart('\uFEFF');
                if (metadata.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase) || metadata.Name == "mcmod.info") {
                    var json = JToken.Parse(source);
                    if (json is JArray list) json = list.FirstOrDefault() ?? new JObject();
                    if (json is JObject obj) summary = (obj["description"] ?? obj["quilt_loader"]?["metadata"]?["description"])?.ToString() ?? "";
                } else if (metadata.Name.EndsWith(".toml",StringComparison.OrdinalIgnoreCase)) {
                    var toml = TomlSerializer.Deserialize<TomlTable>(source,new TomlSerializerOptions {MaxDepth=32});
                    if (toml != null && toml.TryGetValue("mods",out var entries) && entries is System.Collections.IEnumerable list)
                        foreach (var entry in list.OfType<TomlTable>()) {
                            if (entry.TryGetValue("modId",out var id) && id?.ToString()==mod.Id &&
                                entry.TryGetValue("description",out var desc)) {summary = desc?.ToString() ?? "";break;}
                        }
                }
            }
            summary = summary.Trim().ReplaceLineEndings(" ");
            if (summary.Length>480) summary=summary[..479]+"…";
            if (string.IsNullOrEmpty(mod.IconPath) || archive.GetEntry(mod.IconPath.TrimStart('/')) is not {Length:>=33 and <=131072} icon ||
                icon.Length>remaining) return (summary,null);
            byte[] image = new byte[icon.Length];
            using (var data = icon.Open()) data.ReadExactly(image);
            if (image.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) &&
                BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(16,4)) is >0 and <=1024 &&
                BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(20,4)) is >0 and <=1024)
                return (summary,image);
        } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                     ArgumentException or JsonException or TomlException or InvalidOperationException) { }
        return (summary,null);
    }
}
