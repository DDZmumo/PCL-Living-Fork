// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PCLLF.Mac;

internal static partial class Host {
    // Darwin's ordinary rename can replace an empty directory. RENAME_EXCL asks
    // the destination volume to decide collisions atomically, including its own
    // case and Unicode normalization rules. Never fall back to copy-and-delete.
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int RenameDirectoryExclusive(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);

    static void PublishDirectory(string stage, string destination) {
        string? parent = Path.GetDirectoryName(stage);
        if (string.IsNullOrEmpty(parent) || !Path.IsPathFullyQualified(stage) ||
            !string.Equals(parent, Path.GetDirectoryName(destination), StringComparison.Ordinal))
            throw new IOException("请在目标目录所在的文件夹内暂存文件。");
        stage = Under(parent, Path.GetFileName(stage));
        destination = Under(parent, Path.GetFileName(destination));
        if (!Directory.Exists(stage)) throw new IOException("暂存目录已移走，请重试。");
        if (!OperatingSystem.IsMacOS()) {
            Directory.Move(stage, destination);
            return;
        }
        const uint renameExclusive = 0x00000004; // sys/stdio.h, RENAME_EXCL
        if (RenameDirectoryExclusive(stage, destination, renameExclusive) == 0) return;
        int code = Marshal.GetLastPInvokeError();
        if (code == 17) throw new IOException("目标位置已有同名文件或目录，请选择其他名称。"); // EEXIST
        throw new IOException("无法安全移入目标位置，请检查磁盘格式和写入权限。", new Win32Exception(code));
    }
}
