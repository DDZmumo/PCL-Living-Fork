// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.RegularExpressions;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

public static class GameFiles
{
    private static readonly Regex Key = new(@"\Akey_(?<name>[^:\r\n]+):(?<binding>[^\r\n]*)\z");
    private static readonly Regex Binding = new(@"\Akey\.(?:keyboard|mouse)\.[a-z0-9._-]+\z");

    public static Dictionary<string, string> Bindings(Instance game)
    {
        var path = Child(game.Data, "options.txt");
        var values = new Dictionary<string, string>();
        if (File.Exists(path))
            foreach (var line in File.ReadLines(path))
            {
                var match = Key.Match(line);
                if (match.Success) values[match.Groups["name"].Value] = match.Groups["binding"].Value;
            }
        return values;
    }

    public static void Rebind(Instance game, string key, string before, string after)
    {
        if (!Binding.IsMatch(after) || after.Length > 90) throw new IOException("请输入有效的 Minecraft 按键，例如 key.keyboard.space。");
        var file = Child(game.Data, "options.txt");
        var text = File.ReadAllText(file, new UTF8Encoding(false, true));
        var lines = text.Split('\n');
        var index = Array.FindLastIndex(lines, line => line.StartsWith("key_" + key + ":", StringComparison.Ordinal));
        if (index < 0 || lines[index].TrimEnd('\r') != "key_" + key + ":" + before)
            throw new IOException("按键设置已被修改，请刷新后再试。");
        lines[index] = "key_" + key + ":" + after + (lines[index].EndsWith('\r') ? "\r" : "");
        var backup = Child(game.Data, "options.txt.pcllf-backup");
        var temp = Child(game.Data, ".options-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temp, string.Join('\n', lines));
            File.Replace(temp, file, backup);
        }
        finally { File.Delete(temp); }
    }

    // Copy only personal controls that already exist in the target game's options format.
    public static int SyncPersonal(Instance source, Instance target)
    {
        var from = Child(source.Data, "options.txt");
        var to = Child(target.Data, "options.txt");
        if (from == to) throw new IOException("这两个实例已经共用游戏设置。");
        var encoding = new UTF8Encoding(false, true);
        var settings = new Dictionary<string, string>();
        foreach (var line in File.ReadAllLines(from, encoding))
        {
            int i = line.IndexOf(':');
            if (i <= 0) continue;
            if (line[..i] is "mouseSensitivity" or "invertYMouse" or "fov" or "showSubtitles" or "autoJump" ||
                Key.Match(line) is { Success: true } match && Binding.IsMatch(match.Groups["binding"].Value))
                settings[line[..i]] = line;
        }
        var original = File.ReadAllText(to, encoding);
        var lines = original.Split('\n');
        int count = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var old = lines[i].TrimEnd('\r');
            int sep = old.IndexOf(':');
            if (sep < 1 || !settings.TryGetValue(old[..sep], out var line) || old == line) continue;
            lines[i] = line + (lines[i].EndsWith('\r') ? "\r" : "");
            count++;
        }
        if (count == 0) return 0;
        var backup = Child(target.Data, "options.txt.pcllf-backup");
        var temp = Child(target.Data, ".options-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temp, string.Join('\n', lines));
            if (File.ReadAllText(to, encoding) != original) throw new IOException("游戏设置已改变，请重试。");
            File.Replace(temp, to, backup);
        }
        finally { File.Delete(temp); }
        return count;
    }

    public static string Snapshots(Instance game) => Child(BackupFolder(game), "instances");

    public static async Task RestoreCopy(Instance game, string archive, string id, CancellationToken ct)
    {
        var folder = Child(game.Root, "versions/" + Leaf(id));
        if (Directory.Exists(folder)) throw new IOException("已有同名实例。");
        var temp = Child(game.Root, ".restore-" + Guid.NewGuid().ToString("N"));
        await ExtractNew(archive, temp, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            _ = InstanceService.Read(temp, game.Id);
            foreach (var suffix in new[] { ".json", ".jar" })
                File.Move(Child(temp, Leaf(game.Id) + suffix), Child(temp, id + suffix));
            Directory.Move(temp, folder);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
