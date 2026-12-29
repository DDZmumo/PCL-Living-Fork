// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;
using Change = PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>;
using Plan = PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument,PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>;
using PackRules = PCLCS.PackUpdateEngine<PCLLF.Mac.PackMember, PCLLF.Mac.PackDocument,
    PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>,
    PCLCS.PackUpdatePlanData<PCLLF.Mac.PackDocument, PCLCS.PackUpdateChangeData<PCLLF.Mac.PackMember>>, object>;

namespace PCLLF.Mac;

internal static partial class Host {
    private static bool PackManagedPath(string path) =>
        !PrivatePackFile(path) && !PackRules.IsPrivate(path) && IsHistoryPayload(path, false);

    // The portable planner compares paths case-insensitively. Before calling it
    // prove that every path has one spelling on the actual source volume. This
    // also rejects two spellings of the same Unicode name in different layers.
    private static void CheckPackageNames(string folder, IEnumerable<string> paths, CancellationToken token) {
        var indexed = new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
        var seen = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths) {
            token.ThrowIfCancellationRequested();
            string parent = folder;
            foreach (string leaf in PackPath(path).Split('/')) {
                if (!indexed.TryGetValue(parent, out var children)) {
                    indexed.Add(parent, children = new(StringComparer.OrdinalIgnoreCase));
                    if (Directory.Exists(parent)) foreach (var file in Directory.EnumerateFileSystemEntries(parent)) {
                        token.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(file).Normalize();
                        if (!children.TryAdd(name,name))
                            throw new IOException("本地文件名仅大小写或组合字符不同，无法安全匹配：" + name);
                    }
                }
                if (children.TryGetValue(leaf,out string? found) && found != leaf)
                    throw new IOException("整合包与本地文件名大小写不一致：" + path);
                parent = Under(parent, leaf);
                if (seen.TryGetValue(parent,out string? existing) && parent != existing)
                    throw new IOException("整合包的新旧路径仅大小写不同：" + path);
                seen[parent] = parent;
            }
        }
    }

    private static IEnumerable<string> OriginalPaths(JObject manifest) {
        foreach (var group in new[] {"files", "retained"}) {
            if (manifest[group] is not JObject files) continue;
            foreach (var entry in files.Properties()) {
                yield return entry.Name;
                if (entry.Value["local"]?["relative"]?.Value<string>() is string local) yield return local;
                if (entry.Value["localCandidates"] is JArray names)
                    foreach (string? path in names.Values<string>()) if (path != null) yield return path;
            }
        }
    }

    private static async Task<JObject> OriginalManifest(ComponentState state, PackageStage stage, JObject? current,
        JObject input, CancellationToken token) {
        string path = input.Value<string>("original") ?? "";
        if (path.Length == 0) {
            if (PackRules.RequiresBaselineRepair(current))
                throw new IOException("缺少完整的作者文件记录，请先选择当前版本的原始整合包。");
            return current!;
        }
        using var archive = await OpenPackage(input, path, token);
        var original = archive.Pack;
        if (original.Minecraft != state.Current.Minecraft || original.Loader != state.Current.Loader || original.Pin != state.Current.Pin)
            throw new IOException("原始整合包与当前实例的 Minecraft 或加载器版本不符。");
        if (current != null) {
            foreach (var (key,value) in new[] {("name",original.Name),("version",original.Version),("minecraft",original.Minecraft)})
                if (current.Value<string>(key) is {Length:>0} recorded && recorded != value)
                    throw new IOException("所选原始整合包与旧的作者记录不符。");
            if ((current["source"] as JObject)?.Value<string>("archiveSha256") is string old && old != archive.Digest)
                throw new IOException("选择的旧整合包与原始文件校验值不同。");
        }
        string folder = Directory.CreateDirectory(Under(stage.Folder,"original")).FullName;
        await ExtractPackFiles(archive,folder,original.Files.Values.Where(file => file.Entry != null).ToList(),token);
        if (current?["files"] is JObject recordedFiles) foreach (var entry in recordedFiles.Properties()) {
            if (!original.Files.TryGetValue(entry.Name,out var item) ||
                entry.Value.Value<string>("hash") is string hash && hash != item.Hash && hash != item.SecondHash ||
                entry.Value.Value<string>("identity") is {Length:>0} project && project != item.Identity)
                throw new IOException("所选原始整合包缺少已核实的作者文件：" + entry.Name);
        }
        var manifest = PackRules.Manifest(original);
        if (!PackRules.RequiresBaselineRepair(current)) {
            // Re-supplying a package may recover an old configuration baseline,
            // but must never reset a player's previous preservation decisions.
            foreach (var item in ((JObject)current!["files"]!).Properties()) {
                if (manifest["files"]?[item.Name]?["originalConfiguration"] is JToken raw)
                    item.Value["originalConfiguration"] = raw;
            }
            return current;
        }
        return manifest;
    }

    private static string ChangeTitle(Change change) => change.Operation switch {
        PackUpdateOperation.DisablePersonal => "停用个人模组",
        PackUpdateOperation.EnablePersonal => "启用个人模组",
        PackUpdateOperation.PersonalDependency => "补全前置",
        _ when change.ConfigurationMerge != null => "合并配置",
        _ when change.PreviewOnly => "保持版本",
        _ when !change.AllowAuthor || change.DisplayOnly => "保留",
        _ when change.Incoming == null => "移除",
        _ when change.LocalRelative == null => "新增",
        _ when change.Ownership == PackUpdateOwnership.Disabled => "更新已停用模组",
        _ when change.LocalRelative != change.Relative => "替换并改名",
        _ => "替换"
    };

    private static bool CanSwitchMod(Change change) =>
        change.AllowAuthor && !change.DisplayOnly && change.Incoming != null &&
        change.Ownership is not (PackUpdateOwnership.Unknown or PackUpdateOwnership.Ambiguous) &&
        change.Relative!.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) &&
        change.Relative.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);

    private static object ChangeRow(Change change, int index) => new {
        id = index, path = change.Relative, local = change.LocalRelative,
        title = ChangeTitle(change), reason = change.Reason ?? "", conflict = change.Conflict,
        chosen = change.ApplyAuthor, canChoose = change.CanChoose, canSwitch = CanSwitchMod(change),
        disabled = change.Ownership == PackUpdateOwnership.Disabled && change.KeepDisabled || change.DisableAfterUpdate,
        previewOnly = change.PreviewOnly,
        keys = change.ConfigurationMerge?.Conflicts.Select((key, i) => new {
            id = i, key = key.Key, mine = PackConfigConflict.ShortValue(key.PlayerValue),
            author = PackConfigConflict.ShortValue(key.AuthorValue)
        })
    };

    private static void ApplyPackageChoices(Change[] changes, JObject input) {
        if (input["choices"] == null) return;
        if (input["choices"] is not JArray rows || rows.Count > changes.Length)
            throw new IOException("整合包选择无效。");
        var seen = new HashSet<int>();
        foreach (var row in rows) {
            if (row is not JObject selection || selection.Value<int?>("id") is not int id ||
                id < 0 || id >= changes.Length || !seen.Add(id)) throw new IOException("整合包选择有重复或无效的文件。");
            Change change = changes[id];
            if (selection["chosen"] != null) {
                if (!change.CanChoose || selection["chosen"]!.Type != JTokenType.Boolean)
                    throw new IOException("此文件不能更改作者版本选择：" + change.Relative);
                change.Choice = selection.Value<bool>("chosen") ? PackUpdateChoice.UseAuthor : PackUpdateChoice.PreservePersonal;
            }
            if (selection["disabled"] != null) {
                if (!CanSwitchMod(change) || selection["disabled"]!.Type != JTokenType.Boolean)
                    throw new IOException("此模组不能切换启用状态。");
                bool disabled = selection.Value<bool>("disabled");
                if (change.Ownership == PackUpdateOwnership.Disabled) change.KeepDisabled = disabled;
                else change.DisableAfterUpdate = disabled;
            }
            if (selection["keys"] is JArray keys) {
                if (change.ConfigurationMerge == null || change.AuthorConfigurationKeys == null)
                    throw new IOException("此文件不支持按配置项合并。");
                var available = change.ConfigurationMerge.Conflicts;
                foreach (var value in keys) {
                    int key = value.Type == JTokenType.Integer ? value.Value<int>() : -1;
                    if (key < 0 || key >= available.Count || !change.AuthorConfigurationKeys.Add(available[key].Key))
                        throw new IOException("所选配置项已变化。");
                }
            }
        }
    }

    private static string ReviewSignature(ComponentState state, JObject baseline, Plan plan, Change[] changes) =>
        PackageSignature(new {
            state.Signature, baseline, plan.Package!.Source,
            snapshot = plan.Snapshot.OrderBy(pair => pair.Key, StringComparer.Ordinal),
            changes = changes.Select(c => new {
                c.Relative, c.LocalRelative, c.BaselineRelative, c.Operation, c.AllowAuthor, c.CanChoose, c.ApplyAuthor,
                c.PreviewOnly, c.DisabledDestination, c.KeepDisabled, hash = c.Incoming?.Hash,
                keys = c.ConfigurationMerge?.Conflicts.Select(key => key.Key)
            })
        });
}
