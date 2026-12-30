// SPDX-License-Identifier: MPL-2.0
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    private sealed record Relocation(string Root,string Id,string NewRoot,string NewId,
        DirectoryBinding Source,DirectoryBinding Destination,bool Shared) {
        public bool Moving => Root != NewRoot;
        public string Folder => Source.Path;
        public string Target => Under(NewRoot,"versions",NewId);
    }
    private sealed record RelocationFile(string Relative,string Stamp,long Size,bool Directory = false,string? Digest = null);

    private static Relocation ReadRelocation(JObject input) {
        string root = Root(input);
        string source = VersionDirectory(input);
        string current = Path.GetFileName(source),name = Name(input.Value<string>("name") ?? "");
        if (name.Length > 100 || name.IndexOfAny(['!',';']) >= 0)
            throw new IOException("请使用不超过 100 个字符且不含 ! 和 ; 的版本名称。");
        DirectoryBinding destination;
        if (input["destination"] is JObject target && target.Value<uint?>("device") is uint device &&
            target.Value<ulong?>("inode") is ulong inode) {
            destination = new(Root(target),device,inode);
            destination.Verify();
        } else if (input["destination"] != null) throw new IOException("请重新选择目标目录。");
        else destination = DirectoryBinding.Capture(root);
        if (destination.Path == root) {
            if (name == current) throw new IOException("请输入新的版本名称。");
        } else {
            if (input.Value<bool>("shared")) throw new IOException("请先为此版本启用隔离，再移动独立实例。");
            var original = DirectoryBinding.Capture(root);
            static bool Contains(DirectoryBinding parent,string child) {
                for (var d=new DirectoryInfo(child);d != null;d=d.Parent)
                    if (DirectoryBinding.Capture(d.FullName) with {Path=parent.Path} == parent) return true;
                return false;
            }
            if (Contains(original,destination.Path) || Contains(destination,root))
                throw new IOException("请使用互不嵌套的两个 Minecraft 文件夹。");
            if (!Directory.Exists(Under(destination.Path,"versions")) &&
                Directory.EnumerateFileSystemEntries(destination.Path).Any(p=>Path.GetFileName(p) is not (".DS_Store" or ".workbench")))
                throw new IOException("请选择空文件夹或含有 versions 的游戏目录。");
        }
        return new(root,current,destination.Path,name,DirectoryBinding.Capture(source),destination,input.Value<bool>("shared"));
    }

    private static void CheckRelocation(Relocation move,CancellationToken token) {
        move.Source.Verify();
        move.Destination.Verify();
        if (Path.Exists(move.Target)) throw new IOException("目标位置已有同名版本。请使用新的名称，包括仅大小写不同的名称。");
        foreach (var suffix in new[]{".json",".jar","-natives"}) {
            string oldPath = Under(move.Folder,move.Id+suffix),newPath = Under(move.Folder,move.NewId+suffix);
            if (move.Id != move.NewId && Path.Exists(newPath))
                throw new IOException("版本内已有重命名后的同名文件或目录。");
            if (File.Exists(oldPath)) PackageBoundary(move.Folder,oldPath);
        }
        MmcInstanceCapabilities.RequireLegacy(move.Folder,"重命名或移动");
        ValidateInstanceRelocation(move.Root,move.Id,move.NewRoot,move.NewId);
        RequireIndependentSiblings(move.Root,move.Id,token);
    }

    // A broken instance may have lost its own manifest. Other instances can
    // still reference its JAR, so inspect siblings even in that case.
    private static object CheckInstanceRemoval(JObject input,CancellationToken token) {
        string root = Root(input), id = Name(input.Value<string>("id") ?? "");
        if (!Directory.Exists(Under(root,"versions",id))) throw new IOException("实例已移走，请重新扫描。");
        RequireIndependentSiblings(root,id,token);
        return new { id };
    }

    private static void RequireIndependentSiblings(string root,string id,CancellationToken token) {
        // An old-version jar or parent JSON may be shared by another profile.
        var comparer = CaseSensitive(root) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        string normalized = id.Normalize();
        foreach (var sibling in new DirectoryInfo(Under(root,"versions")).EnumerateDirectories()) {
            token.ThrowIfCancellationRequested();
            if (sibling.Name.StartsWith('.') || sibling.LinkTarget != null || comparer.Equals(sibling.Name.Normalize(),normalized)) continue;
            string leaf = sibling.Name+".json";
            if (!File.Exists(Path.Combine(sibling.FullName,leaf))) continue;
            try {
                using var stream = ReportSource.Read(sibling.FullName,leaf,long.MinValue,long.MaxValue,out _);
                if (stream == null || stream.Length is <= 0 or > 4194304) continue;
                using var reader = new StreamReader(stream);
                if (InstallJson(reader.ReadToEnd()) is not JObject other) continue;
                if (new[]{"inheritsFrom","jar"}.Any(k=>other[k]?.Type == JTokenType.String &&
                    comparer.Equals(other.Value<string>(k)!.Normalize(),normalized)))
                    throw new IOException($"「{sibling.Name}」仍依赖此版本。请先解除版本继承。");
            } catch (JsonException) { /* An unrelated corrupt JSON has no usable inheritance chain. */ }
        }
    }

    private static string RetargetProfile(Relocation move) {
        using var stream = ReportSource.Read(move.Folder,move.Id+".json",long.MinValue,long.MaxValue,out _)
            ?? throw new IOException("无法安全读取版本清单。");
        if (stream.Length is <=0 or >4194304) throw new IOException("版本清单大小异常。");
        using var reader = new StreamReader(stream);
        var document = InstallJson(reader.ReadToEnd()) as JObject ?? throw new IOException("版本清单格式无效。");
        string? parent = document.Value<string>("inheritsFrom");
        string? jar = document.Value<string>("jar");
        if (move.Moving && (!string.IsNullOrEmpty(parent) || !string.IsNullOrEmpty(jar) && jar != move.Id))
            throw new IOException("此版本使用其他版本的清单或客户端，请先转换为独立实例。");
        if (parent == move.NewId || parent == move.Id)
            throw new IOException("改名后将产生循环继承。");
        if (jar == move.Id) document["jar"] = move.NewId;
        // Keep the base version stable even when renaming a vanilla 1.x folder
        // to an arbitrary display name that resembles another game version.
        if (document["clientVersion"] == null && string.IsNullOrEmpty(parent))
            document["clientVersion"] = document.Value<string>("id") ?? move.Id;
        document["id"] = move.NewId;
        return document.ToString(Formatting.Indented);
    }

    private static void MoveExclusive(string source,string destination) {
        boundDirectory?.Verify();
        if (RenameDirectoryExclusive(source,destination,4) != 0) throw new IOException("无法安全移入目标位置。请检查权限或同名文件。");
    }

    private static void RenameVersionFolder(Relocation move,string profile,CancellationToken token) {
        string previous = ".pcl-before-rename-"+Guid.NewGuid().ToString("N");
        string parent = move.Folder;
        var renamed = new Stack<(string From,string To,DirectoryBinding Identity)>();
        DirectoryBinding? changed = null;
        void Move(string before,string after) {
            string path = Under(parent,before);
            var original = DirectoryBinding.Capture(path);
            MoveExclusive(path,Under(parent,after));
            renamed.Push((before,after,original));
        }
        string? oldFile = null;
        try {
            // Leave the original JSON in place until its complete replacement
            // is durable. Never delete it on a failed history transaction.
            var replacement = Under(parent,move.NewId+".json");
            using (var file = new FileStream(replacement,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                changed = DirectoryBinding.Capture(replacement);
                file.Write(System.Text.Encoding.UTF8.GetBytes(profile));
                file.Flush(true);
            }
            if (File.Exists(Under(parent,move.Id+".jar"))) Move(move.Id+".jar",move.NewId+".jar");
            if (Directory.Exists(Under(parent,move.Id+"-natives"))) Move(move.Id+"-natives",move.NewId+"-natives");
            Move(move.Id+".json",previous);
            move.Source.Verify();
            token.ThrowIfCancellationRequested();
            PublishDirectory(parent,move.Target);
            parent = move.Target;
            if (DirectoryBinding.Capture(parent) with {Path=move.Folder} != move.Source) throw new IOException("版本目录已变化。");
            _ = ReadProfile(move.NewRoot,move.NewId);
            oldFile = Under(parent,previous);
            RelocateInstanceHistory(move.Root,move.Id,move.NewRoot,move.NewId,token);
        } catch {
            if (parent != move.Folder) {
                if (DirectoryBinding.Capture(parent) with {Path=move.Folder} != move.Source)
                    throw new IOException("版本目录在操作期间被更换，已保留原文件。");
                PublishDirectory(parent,move.Folder);
                parent = move.Folder;
            }
            move.Source.Verify();
            foreach (var step in renamed) {
                string path = Under(parent,step.To);
                if (DirectoryBinding.Capture(path) with {Path=step.Identity.Path} != step.Identity)
                    throw new IOException("版本文件在重命名时发生变化，原文件已保留。");
                MoveExclusive(path,Under(parent,step.From));
            }
            if (changed != null && File.Exists(changed.Path)) {changed.Verify();File.Delete(changed.Path);}
            throw;
        }
        try {
            if (oldFile != null && DirectoryBinding.Capture(oldFile) with {Path=renamed.Peek().Identity.Path} == renamed.Peek().Identity)
                File.Delete(oldFile);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Old manifest remains as a local safety copy. */ }
    }

    static object RelocateInstance(JObject input,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var move = ReadRelocation(input);
        bool commit = input.Value<string>("action") == "apply";
        using var lease = new InstanceLease();
        if (commit) {
            lease.Acquire(move.Root,move.Id,false);
            lease.Acquire(move.Root,".shared",false);
            lease.Acquire(move.NewRoot,move.NewId,false);
            if (move.Moving) lease.Acquire(move.NewRoot,".shared",false);
        }
        CheckRelocation(move,token);
        var profile = RetargetProfile(move);
        var local = move.Moving ? RelocationTree(move,token) : [];
        var support = move.Moving ? RelocationAssets(move,token) : [];
        string signature = PackageSignature(new {move.Root,move.Id,move.NewId,move.Shared,move.Source,move.Destination,
            original = ResourceStamp(new FileInfo(Under(move.Folder,move.Id+".json"))), profile,local,support});
        if (!commit) return new {
            id=move.NewId, source=move.Folder, target=move.Target, proof=signature, moving=move.Moving,
            files=local.Count(e=>!e.Directory), libraries=support.Count, size=local.Sum(e=>e.Size)+support.Sum(e=>e.Size)
        };
        if (input["approved"]?.Type != JTokenType.Boolean || !input.Value<bool>("approved") || input.Value<string>("proof") != signature)
            throw new IOException("版本或目标文件夹已经变化，请重新预览。");
        token.ThrowIfCancellationRequested();
        string? retained = null;
        if (move.Moving) retained = CopyInstanceToLibrary(move,profile,local,support,token);
        else RenameVersionFolder(move,profile,token);
        Report(move.Moving ? "实例已迁移":"版本已重命名",1);
        return new {id=move.NewId,retained};
    }
}
