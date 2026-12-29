// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // A transfer is limited to one game's existing, recognized options. The UI
    // submits selected keys and the preview fingerprint, never replacement text.
    static object SyncOptions(JObject input, CancellationToken token) {
        string root = Root(input);
        string sourceID = Name(input.Value<string>("source") ?? "");
        string targetID = Name(input.Value<string>("target") ?? "");
        string Folder(string id, string key) => InstanceDirectory(new JObject {
            ["root"] = root, ["id"] = id, ["shared"] = input.Value<bool>(key)
        });
        string source = Folder(sourceID,"sourceShared"), target = Folder(targetID,"targetShared");
        var origin = DirectoryBinding.Capture(source);
        var destination = DirectoryBinding.Capture(target);
        if (origin.Device == destination.Device && origin.Inode == destination.Inode)
            throw new IOException("两个实例使用同一个游戏文件夹，无需同步。");
        var version = ReadProfile(root, targetID).Game;
        if (!version.Valid) throw new IOException("无法确定目标实例的游戏版本。");
        bool commit = input.Value<bool>("commit");
        string guardPath = Under(root, ".workbench", target == root ? ".shared" : targetID, "keybindings.lock");
        if (commit) Directory.CreateDirectory(Path.GetDirectoryName(guardPath)!);
        using var lease = commit ? new FileStream(guardPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;

        static byte[] Read(string folder) => PersonalOptionsFiles.Read(Under(folder, "options.txt"))
            ?? throw new IOException($"请先运行一次「{Path.GetFileName(folder)}」并正常退出，让游戏生成 options.txt。");
        byte[] from = Read(source), to = Read(target);
        string hashFrom = LocalGameDataStore.Hash(from), hashTo = LocalGameDataStore.Hash(to);
        string stamp = LocalGameDataStore.Hash(System.Text.Encoding.UTF8.GetBytes(
            $"{origin}\n{destination}\n{version.Vanilla}\n{hashFrom}\n{hashTo}"));
        if (commit && input.Value<string>("stamp") != stamp) throw new IOException("实例设置已变化，请重新预览。");

        var incoming = PersonalOptionsRules.Parse(PersonalOptionsRules.Decode(from));
        string original = PersonalOptionsRules.Decode(to);
        var current = PersonalOptionsRules.Parse(original);
        var values = new JObject();
        foreach (var item in PersonalOptionsCatalog.Items) {
            token.ThrowIfCancellationRequested();
            if (!incoming.TryGetValue(item.Key, out string? value) || !current.ContainsKey(item.Key)) continue;
            try { values[item.Key] = PersonalOptionsCatalog.ValidateValue(item.Key, value); }
            catch (IOException) { /* Skip invalid or incompatible values without copying unknown options. */ }
        }

        var keys = values.Properties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (commit) {
            var selected = input["keys"] as JArray;
            if (selected == null || selected.Count == 0 || selected.Any(k => k.Type != JTokenType.String || !keys.Contains(k.ToString())))
                throw new IOException("请选择预览中有效的设置项。");
            keys.IntersectWith(selected.Select(k => k.ToString()));
        }
        string merged = PersonalOptionsRules.MergeText(original, values, version.Vanilla.Major >= 13, keys,
            _ => true, version.Vanilla.Major >= 19);
        var result = PersonalOptionsRules.Parse(merged);
        var rows = PersonalOptionsCatalog.Items.Where(item => keys.Contains(item.Key) && current[item.Key] != result[item.Key])
            .Select(item => new { id = item.Key, title = item.Title, category = item.Category,
                before = current[item.Key], after = result[item.Key] }).ToArray();
        if (commit) {
            if (rows.Length != keys.Count) throw new IOException("设置差异已变化，请重新预览。");
            if (Backups(root, source).HasActiveGame(source) || Backups(root, target).HasActiveGame(target))
                throw new IOException("请先退出游戏，再同步实例设置。");
            token.ThrowIfCancellationRequested();
            origin.Verify();
            destination.Verify();
            if (BindingStamp(source) != hashFrom || BindingStamp(target) != hashTo)
                throw new IOException("实例设置已变化，请重新预览。");
            Under(target, "options.txt.pcl-backup");
            PersonalOptionsFiles.ApplyMerged(Under(target, "options.txt"), to, original, merged, _ => {});
        }
        return new { stamp, rows, applied = commit };
    }
}
