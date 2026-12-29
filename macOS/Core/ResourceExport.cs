// SPDX-License-Identifier: MPL-2.0
using System.IO.Compression;
using Newtonsoft.Json.Linq;

namespace PCLLF.Mac;

internal static partial class Host {
    // Same output convention as InstanceResourceTransactions.ExportMany.
    // Its path validation relies on backslashes, so use the Mac path checks here.
    static async Task<object> ExportResources(JObject input,CancellationToken token) {
        var (kind,folder) = ResourceFolder(input);
        if (input["files"] is not JArray {Count:>0 and <=4096} files ||
            input["destination"] is not JObject destination ||
            destination.Value<uint?>("device") is not uint device || destination.Value<ulong?>("inode") is not ulong inode)
            throw new IOException("请选择要导出的资源和目标文件夹。");
        string? custom = input.Value<string>("outputName");
        if (custom != null && files.Count != 1 || kind == 5 && (files.Count != 1 || custom == null))
            throw new IOException("另存为时请选择一个资源。");
        string target = Root(destination);
        var output = new DirectoryBinding(target,device,inode);
        var origin = DirectoryBinding.Capture(folder);
        void CheckFolders() {
            origin.Verify();
            output.Verify();
            if (Root(destination) != target || ResourceFolder(input).Directory != folder)
                throw new IOException("导出目录已变化。");
            for (var parent = new DirectoryInfo(target); parent != null; parent = parent.Parent) {
                if (DirectoryBinding.Capture(parent.FullName) with {Path=folder} == origin)
                    throw new IOException("请在源资源目录之外选择导出位置。");
            }
        }
        CheckFolders();
        var selected = new List<(JObject Request,string Source,string Final,bool Folder)>();
        var used = new HashSet<string>(CaseSensitive(target) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var value in files) {
            token.ThrowIfCancellationRequested();
            if (value is not JObject item) throw new IOException("无效的选择。");
            string path = ValidateLocalSelection(item,folder,kind);
            bool directory = Directory.Exists(path);
            string original = Path.GetFileName(path)+(directory ? ".zip":"");
            string final = Under(target,custom == null ? original : ResourceFileName(original,custom));
            if (!used.Add(final.Normalize()) || Path.Exists(final))
                throw new IOException("导出目标有同名文件，请选择其他文件夹。");
            selected.Add((item,path,final,directory));
        }

        var snapshots = new List<(FileSystemInfo Item,string Stamp)>();
        void Validate(FileSystemInfo item,string stamp) {
            token.ThrowIfCancellationRequested();
            item.Refresh();
            if (!item.Exists || item.LinkTarget != null || ResourceStamp(item) != stamp)
                throw new IOException("导出期间资源发生变化，请刷新后重试。");
        }
        async Task Copy(string relative,Stream stream) {
            var file = new FileInfo(Under(folder,relative));
            string stamp = ResourceStamp(file);
            // ReportSource opens regular files using Darwin O_NOFOLLOW_ANY and
            // fstat, rejecting hard links, FIFOs, devices and symlink ancestors.
            using var source = ReportSource.Read(folder,relative,long.MinValue,long.MaxValue,out _)
                ?? throw new IOException("不能导出链接或特殊文件。");
            Validate(file,stamp);
            await source.CopyToAsync(stream,65536,token);
            Validate(file,stamp);
            snapshots.Add((file,stamp));
        }
        async Task Archive(ZipArchive zip,string baseName,string relative,int depth) {
            token.ThrowIfCancellationRequested();
            if (depth > 128) throw new IOException("目录层数过多。");
            var dir = new DirectoryInfo(Under(folder,relative));
            string stamp = ResourceStamp(dir);
            foreach (var child in dir.EnumerateFileSystemInfos()) {
                token.ThrowIfCancellationRequested();
                string next = Path.Combine(relative,child.Name);
                Under(folder,next);
                if (child.LinkTarget != null) throw new IOException("不能导出包含链接的文件夹。");
                if (child is DirectoryInfo) await Archive(zip,baseName,next,depth+1);
                else {
                    await using var entry = zip.CreateEntry(next[(baseName.Length+1)..],CompressionLevel.Fastest).Open();
                    await Copy(next,entry);
                }
            }
            Validate(dir,stamp);
            snapshots.Add((dir,stamp));
        }

        var staged = new List<(DirectoryBinding Temp,string Final)>();
        var published = new Stack<(DirectoryBinding Temp,string Final)>();
        try {
            foreach (var item in selected) {
                token.ThrowIfCancellationRequested();
                output.Verify();
                string temporary = Under(target,".pcl-export-"+Guid.NewGuid().ToString("N"));
                string name = Path.GetFileName(item.Source);
                Report("正在导出 "+name,0.9*staged.Count/selected.Count);
                await using var stream = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                staged.Add((DirectoryBinding.Capture(temporary),item.Final));
                if (item.Folder) {
                    using var zip = new ZipArchive(stream,ZipArchiveMode.Create,true);
                    await Archive(zip,name,name,0);
                } else await Copy(name,stream);
            }
            CheckFolders();
            foreach (var pair in snapshots) Validate(pair.Item,pair.Stamp);
            foreach (var item in selected) ValidateLocalSelection(item.Request,folder,kind);
            foreach (var pair in staged) {
                token.ThrowIfCancellationRequested();
                output.Verify();
                pair.Temp.Verify();
                if (RenameDirectoryExclusive(pair.Temp.Path,pair.Final,4) != 0)
                    throw new IOException("无法导出，请检查目标文件夹是否可写或存在同名文件。");
                published.Push(pair);
            }
            Report("导出完成",1);
            return new {id=selected.Count.ToString()};
        } catch {
            foreach (var pair in published) {
                output.Verify();
                (pair.Temp with {Path=pair.Final}).Verify();
                if (RenameDirectoryExclusive(pair.Final,pair.Temp.Path,4) != 0)
                    throw new IOException("导出位置被外部修改，请检查已导出的文件。");
            }
            throw;
        } finally {
            foreach (var pair in staged) {
                if (!File.Exists(pair.Temp.Path)) continue;
                output.Verify();
                pair.Temp.Verify();
                File.Delete(pair.Temp.Path);
            }
        }
    }
}
