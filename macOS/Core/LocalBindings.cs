// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static string? BindingStamp(string directory) {
        var file = new FileInfo(Under(directory, "options.txt"));
        if (!file.Exists) return null;
        if (file.Length > 4 * 1024 * 1024) throw new IOException("游戏设置文件过大。");
        return LocalGameDataStore.Hash(File.ReadAllBytes(file.FullName));
    }

    private static List<InstanceKeybindingData> ReadBindings(string directory, CancellationToken token) {
        Under(directory, "mods"); // Reject links before the shared reader enumerates mod files.
        return InstanceKeybindingReader.ReadBindings(directory, token, Boundary, (_, _) => {},
            name => name.ReplaceLineEndings(" "), () => new InstanceKeybindingData());
    }

    private static bool? ModernBindingFormat(JObject input) {
        try {
            var version = ReadProfile(Root(input), Name(input.Value<string>("id") ?? "")).Game;
            return version.Valid ? version.Vanilla.Major >= 13 : null;
        } catch (Exception e) when (e is IOException or Newtonsoft.Json.JsonException or InvalidDataException) {
            return null;
        }
    }

    static object Bindings(JObject input, CancellationToken token) {
        string directory = InstanceDirectory(input);
        string? stamp = BindingStamp(directory);
        bool? modern = ModernBindingFormat(input);
        var entries = ReadBindings(directory, token);
        if (BindingStamp(directory) != stamp) throw new IOException("按键设置已变化，请刷新后重试。");
        var defaults = InstanceKeybindingReader.DefaultBindings(() => new InstanceKeybindingData())
            .ToDictionary(row => row.Key!, row => row.Value);
        var rows = entries.Select(row => new {
            id = row.Key, name = row.Name, owner = row.Owners, shared = row.SharedCount,
            display = InstanceKeybindingView.DisplayKey(row.Normalized),
            reset = defaults.GetValueOrDefault(PersonalOptionsRules.CanonicalKey(row.Key!))
        });
        string note = stamp == null ? "请先运行一次游戏，生成按键配置后即可修改。"
            : modern == null ? "无法确定此实例的按键格式，请在游戏中修改。" : "";
        return new { rows, stamp, note };
    }

    private static readonly HashSet<string> KeyChoices = PersonalOptionsRules.CreateLegacyKeys().Values
        .Select(name => "key.keyboard." + name)
        .Concat(Enumerable.Range(13, 12).Select(n => "key.keyboard.f" + n))
        .Concat(["key.mouse.left", "key.mouse.right", "key.mouse.middle", "key.mouse.4", "key.mouse.5", "key.keyboard.keypad.equal"])
        .ToHashSet(StringComparer.Ordinal);

    static object BindKey(JObject input, CancellationToken token) {
        string directory = InstanceDirectory(input);
        string key = input.Value<string>("key") ?? "";
        string value = input.Value<string>("value") ?? "";
        string? stamp = input.Value<string>("stamp");
        if (!KeyChoices.Contains(value) || key.Any(char.IsControl)) throw new IOException("按键值无效。");
        var modern = ModernBindingFormat(input) ?? throw new IOException("无法确认此实例的按键格式。");
        var identity = DirectoryBinding.Capture(directory);
        string root = Root(input);
        // Serialize edits made by two independent workbench processes for the same instance.
        string guardPath = Under(root, ".workbench", directory == root ? ".shared" : Path.GetFileName(directory), "keybindings.lock");
        Directory.CreateDirectory(Path.GetDirectoryName(guardPath)!);
        using var lease = new FileStream(guardPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        void Recheck() {
            identity.Verify();
            if (stamp == null || BindingStamp(directory) != stamp)
                throw new IOException("按键设置已变化，请刷新后重试。");
            Under(directory, "options.txt.pcl-backup");
        }
        Recheck();
        var entries = ReadBindings(directory, token);
        var existing = entries.FirstOrDefault(row => row.Key == key) ?? throw new IOException("未找到该按键。");
        bool clear = value == "key.keyboard.unknown";
        int modifier = existing.Value!.IndexOf(':');
        if (!clear && modifier > 0) value += existing.Value[modifier..];
        if (value.Any(char.IsControl) || value.Length > 4096) throw new IOException("原按键的修饰信息无效。");
        var conflicts = entries.Where(row => !clear && row.Key != key &&
                string.Equals(value, row.Normalized, StringComparison.OrdinalIgnoreCase))
            .Select(row => row.Name + " · " + row.Owners).Take(8).ToArray();
        string replacement = PersonalOptionsRules.BindingForVersion(value, modern)
            ?? throw new IOException("此游戏版本无法使用这个按键。");
        string display = InstanceKeybindingView.DisplayKey(PersonalOptionsRules.NormalizeBinding(replacement));
        bool applied = input.Value<bool>("commit");
        if (applied) {
            if (conflicts.Length > 0 && !input.Value<bool>("allowConflict"))
                throw new IOException("该键已被占用，请先确认是否仍要绑定。");
            token.ThrowIfCancellationRequested();
            Recheck();
            InstanceKeybindingFiles.Save(directory, key, existing.Saved ? existing.Value : null, replacement,
                lease, () => Backups(root, directory).HasActiveGame(directory), Boundary, _ => {});
        }
        return new { display, conflicts, applied };
    }
}
