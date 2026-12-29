// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static string LockPath(string path) => path.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase)
        ? path[..^9]:path;
    static object SetResourceLock(JObject input) {
        var (kind,folder) = ResourceFolder(input);
        if (kind is not (2 or 3 or 5) || input["locked"]?.Type != JTokenType.Boolean ||
            input["files"] is not JArray {Count:>0 and <=4096} files || files.Any(f=> f is not JObject))
            throw new IOException("请选择可锁定的资源。");
        var names = files.Cast<JObject>().Select(f => ValidateLocalSelection(f,folder,kind)).ToArray();
        Under(InstanceDirectory(input),"PCL/ResourceUpdateLocks.json");
        ResourceUpdateLocks.SetLocked(names,input.Value<bool>("locked"));
        return new {id = names.Length.ToString()};
    }
    static object SetEnabled(JObject input,CancellationToken token) {
        var (kind,folder) = ResourceFolder(input);
        if (kind is not (2 or 3 or 5) || input["enabled"]?.Type != JTokenType.Boolean ||
            input["files"] is not JArray {Count:>0 and <=4096} files)
            throw new IOException("请选择可切换状态的资源文件。");
        var parent = DirectoryBinding.Capture(folder);
        var staged = new List<(string From,string To,DirectoryBinding Identity)>();
        var unique = new HashSet<string>(CaseSensitive(folder) ? StringComparer.Ordinal:StringComparer.OrdinalIgnoreCase);
        bool enable = input.Value<bool>("enabled");
        foreach (JToken value in files) {
            token.ThrowIfCancellationRequested();
            if (value is not JObject file) throw new IOException("资源列表无效。");
            string from = ValidateLocalSelection(file,folder,kind);
            if (Directory.Exists(from) || !unique.Add(from)) throw new IOException("请选择不重复的资源文件。");
            string name = Path.GetFileName(from);
            bool disabled = name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase);
            if (enable != disabled) continue;
            string to = Under(folder,disabled ? name[..^9]:name+".disabled");
            if (Path.Exists(to) || System.Text.Encoding.UTF8.GetByteCount(Path.GetFileName(to)) > 255)
                throw new IOException("目标名称已被占用或过长："+Path.GetFileName(to));
            staged.Add((from,to,DirectoryBinding.Capture(from)));
        }

        var moved = new Stack<(string From,string To,DirectoryBinding Identity)>();
        try {
            foreach (var change in staged) {
                token.ThrowIfCancellationRequested();
                boundDirectory?.Verify();
                parent.Verify();
                change.Identity.Verify();
                if (RenameDirectoryExclusive(change.From,change.To,4) != 0)
                    throw new IOException("资源已移动或目标被占用，请刷新。");
                moved.Push(change);
            }
        } catch {
            foreach (var change in moved) {
                parent.Verify();
                if (DirectoryBinding.Capture(change.To) with {Path=change.From} != change.Identity ||
                    RenameDirectoryExclusive(change.To,change.From,4) != 0)
                    throw new IOException("资源同时被外部程序修改，已保留文件，请重新扫描。");
            }
            throw;
        }
        return new {id=moved.Count.ToString()};
    }
}
