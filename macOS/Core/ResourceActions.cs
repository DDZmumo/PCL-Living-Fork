// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private static string ResourceFileName(string original,string requested) {
        string name = Name(requested);
        string stem = LockPath(original);
        string extension = Path.GetExtension(stem)+(stem.Length == original.Length ? "":".disabled");
        if (extension.Length == 0 || name.Length <= extension.Length || !name.EndsWith(extension,StringComparison.OrdinalIgnoreCase))
            throw new IOException("请保留原有文件扩展名："+extension);
        return name;
    }

    static object RenameResource(JObject input,CancellationToken token) {
        var (kind,folder) = ResourceFolder(input);
        var parent = DirectoryBinding.Capture(folder);
        string from = ValidateLocalSelection(input,folder,kind);
        bool directory = Directory.Exists(from);
        string original = Path.GetFileName(from);
        string name = Name(input.Value<string>("name") ?? "");
        if (!directory) name = ResourceFileName(original,name);
        if (name == original || !ManagedAccept(kind,name,directory)) throw new IOException("请使用新的、有效的资源名称。");
        if (directory && Path.GetExtension(name).ToLowerInvariant() is ".app" or ".bundle" or ".workflow" or ".pkg" or ".plugin")
            throw new IOException("不能将游戏目录改名为可执行程序包。");
        if (kind == 0) {
            if (!File.Exists(Under(from,"level.dat"))) throw new IOException("此目录不再是有效存档。");
            PackageBoundary(from,Under(from,"level.dat"));
        }
        var source = DirectoryBinding.Capture(from);
        string to = Under(folder,name);
        bool insensitive = !CaseSensitive(folder);
        bool caseOnly = insensitive && string.Equals(original.Normalize(),name.Normalize(),StringComparison.OrdinalIgnoreCase);
        if (Path.Exists(to) && (!caseOnly || DirectoryBinding.Capture(to) with {Path=from} != source))
            throw new IOException("已有同名资源，未覆盖原文件。");
        bool lockable = kind is 2 or 3 or 5 && !directory;
        if (lockable) {
            Under(InstanceDirectory(input),"PCL/ResourceUpdateLocks.json");
            string counterpart = name.EndsWith(".disabled",StringComparison.OrdinalIgnoreCase) ? name[..^9]:name+".disabled";
            if (Path.Exists(Under(folder,counterpart))) throw new IOException("已有相同名称的已启用或已禁用资源。");
        }
        void Move(string oldPath,string newPath) {
            parent.Verify();
            if (DirectoryBinding.Capture(oldPath) with {Path=from} != source) throw new IOException("资源已移动，无法改名。");
            if (!caseOnly) {MoveExclusive(oldPath,newPath);return;}
            string temporary = Under(folder,".pcl-rename-"+Guid.NewGuid().ToString("N"));
            MoveExclusive(oldPath,temporary);
            try {MoveExclusive(temporary,newPath);}
            catch {MoveExclusive(temporary,oldPath);throw;}
        }
        token.ThrowIfCancellationRequested();
        if (ResourceFolder(input).Directory != folder || ValidateLocalSelection(input,folder,kind) != from)
            throw new IOException("目录或资源已发生变化。");
        if (lockable) ResourceUpdateLocks.Rename(from,to,Move);
        else Move(from,to);
        return new {id=name};
    }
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
