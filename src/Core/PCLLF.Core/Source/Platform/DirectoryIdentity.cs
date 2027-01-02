// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Platform;

internal readonly record struct DirectoryIdentity(ulong Volume, ulong File, long Created, long Fraction) {
    internal static DirectoryIdentity Read(string path) {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("工作目录不存在或不可访问。");
        if (OperatingSystem.IsWindows()) return WindowsDirectoryIdentity.Read(path);
        if (OperatingSystem.IsMacOS()) return MacHandleDeletion.DirectoryId(path);
        if (OperatingSystem.IsLinux()) return LinuxDirectoryIdentity.Read(path);
        throw new PlatformNotSupportedException("当前平台不支持核对目录身份。");
    }
}
