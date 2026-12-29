// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using PCLCS;

namespace PCLLF.Mac;

internal static partial class Host {
    // Each core child serves one request. Keep the directory identity across
    // network waits so a remounted path cannot redirect a later publication.
    private static DirectoryBinding? boundDirectory;
    private sealed record DirectoryBinding(string Path, uint Device, ulong Inode) {
        // Darwin sys/attr.h, ATTR_CMN_DEVID | ATTR_CMN_FILEID with FSOPT_NOFOLLOW.
        [StructLayout(LayoutKind.Sequential)]
        private struct Attributes {
            public ushort Count, Reserved;
            public uint Common, Volume, Directory, File, Fork;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Identity {
            public uint Length, Device;
            public ulong FileID;
        }
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getattrlist")]
        private static extern int GetAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            ref Attributes attributes, out Identity identity, nuint length, nuint options);

        [StructLayout(LayoutKind.Sequential,Pack=4)]
        private struct VolumeIdentity {
            public uint Length;
            public Guid Identifier;
        }
        [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getattrlist")]
        private static extern int GetVolume([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            ref Attributes attributes, out VolumeIdentity identity, nuint length, nuint options);

        // Device ids can change when a removable disk is reconnected. Bind
        // long-lived backup locations to the volume UUID and directory id.
        public string StableKey() {
            var fields = new Attributes { Count=5, Volume=0x80040000 }; // ATTR_VOL_INFO | ATTR_VOL_UUID
            if (GetVolume(Path,ref fields,out var volume,20,1)!=0 ||
                volume.Length!=20 || volume.Identifier==Guid.Empty)
                throw new IOException("无法确认磁盘标识。请为备份选择具有稳定卷标识的本地磁盘。");
            Verify();
            return $"{volume.Identifier:N}-{Inode:x}";
        }

        public static DirectoryBinding Capture(string path) {
            var fields = new Attributes { Count = 5, Common = 0x02000002 };
            if (GetAttributes(path, ref fields, out Identity current, 16, 1) != 0 || current.Length != 16)
                throw new IOException("目录不可用。请连接原来的磁盘或重新选择目录。");
            return new(path, current.Device, current.FileID);
        }

        public void Verify() {
            if (Capture(Path) != this)
                throw new IOException("操作期间目录已移动或磁盘已更换，请重新选择游戏目录。");
        }
    }

    static void BindDirectory(JObject input) {
        if (input["root"] == null) return;
        string root = Root(input);
        boundDirectory = input.Value<uint?>("rootDevice") is uint device && input.Value<ulong?>("rootInode") is ulong inode
            ? new(root, device, inode) : DirectoryBinding.Capture(root);
        boundDirectory.Verify();
    }

    static string VersionDirectory(JObject input) {
        string id = Name(input.Value<string>("id") ?? "");
        string folder = Under(Root(input), "versions", id);
        if (!File.Exists(Under(folder, id + ".json"))) throw new IOException("实例已移走，请重新扫描。");
        return folder;
    }

    // A shared game folder never changes ownership of version JSON, JARs,
    // instance settings, or the directories that may be renamed or removed.
    static string InstanceDirectory(JObject input) {
        string version = VersionDirectory(input);
        return input.Value<bool>("shared") ? Root(input) : version;
    }

    static string Name(string name) {
        if (string.IsNullOrEmpty(name) || name.StartsWith('.') || name.Contains('\\') || name.Contains(':') ||
            name.Any(char.IsControl) || Encoding.UTF8.GetByteCount(name) > 200)
            throw new IOException("名称中含有不支持的字符。");
        return InstanceResourceNameRules.SafeName(name);
    }

    static string Root(JObject input) {
        string value = input.Value<string>("root") ?? "";
        if (!Path.IsPathFullyQualified(value) || value.Any(char.IsControl) || value.Split('/').Contains(".."))
            throw new IOException("请选择完整的游戏目录。");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        // These two built-in aliases are how Foundation spells temporary paths.
        foreach (string alias in new[] { "/var", "/tmp" }) {
            if (root.StartsWith(alias + "/", StringComparison.Ordinal) &&
                new DirectoryInfo(alias).ResolveLinkTarget(true)?.FullName == "/private" + alias) root = "/private" + root;
        }
        if (root == "/" || !Directory.Exists(root))
            throw new DirectoryNotFoundException("目录不可用。请连接原来的磁盘或重新选择目录。");
        if (root.Contains(':')) throw new IOException("路径包含 Java 类路径分隔符“:”，请改用其他目录。");
        for (var folder = new DirectoryInfo(root); folder != null; folder = folder.Parent)
            if (folder.LinkTarget != null) throw new IOException("请选择实际目录，不能使用链接。");
        return root;
    }

    static string Under(string root, params string[] relative) {
        boundDirectory?.Verify();
        string path = root;
        if (new DirectoryInfo(path).LinkTarget != null) throw new IOException("操作目录是链接。");
        foreach (var part in relative)
            foreach (var item in part.Split('/')) {
                if (item is "" or "." or ".." || item.Contains('\\') || item.Contains(':') || item.Any(char.IsControl))
                    throw new IOException("文件不在指定目录中。");
                path = Path.Combine(path, item);
                if (new FileInfo(path).LinkTarget != null) throw new IOException("不能通过链接访问游戏文件。");
            }
        return path;
    }
}
