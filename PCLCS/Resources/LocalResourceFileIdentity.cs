// SPDX-License-Identifier: MPL-2.0
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MeloongCore;

namespace PCLCS;

// File times use the full UTC FILETIME precision on both paths. Creation time and
// length alone do not detect a writer restoring the old last-write timestamp.
internal readonly partial record struct LocalResourceFileIdentity(string Path, long Length,
    long WrittenUtc, long CreatedUtc, long ChangeTime, long Volume = 0, long IdLow = 0, long IdHigh = 0) {
    internal bool CanCache => ChangeTime > 0;

    internal string CacheKey(char platform) {
        string name = PathUtils.RemoveExtendedPrefix(Path);
        // A genuine file ID also distinguishes names on case-sensitive Windows directories.
        if (IdLow != 0 || IdHigh != 0) name = name.ToUpperInvariant();
        string identity = string.Create(CultureInfo.InvariantCulture,
            $"{name}\n{Length}\n{WrittenUtc}\n{CreatedUtc}\n{ChangeTime}\n{Volume}\n{IdLow}\n{IdHigh}");
        // Old ModHash.ini keys were decimal integers. Keep the new keys compact and INI-safe.
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return $"v2-{Convert.ToHexString(digest.AsSpan(0, 16))}-{platform}";
    }

    internal static LocalResourceFileIdentity Read(FileInfo file) {
        string path = file.FullName;
        if (TryReadByName(path, out var identity)) return identity;
        file.Refresh();
        return new(path, file.Length, file.LastWriteTimeUtc.ToFileTimeUtc(), file.CreationTimeUtc.ToFileTimeUtc(),
            ModArchiveChangeStamp.Read(path) ?? 0);
    }

    internal static bool TryReadByName(string path, out LocalResourceFileIdentity identity) {
        // On recent Windows this returns one snapshot without opening an archive
        // handle per metadata check. Let callers choose their fallback cost.
        const int fileStatBasicByNameInfo = 3;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
            GetFileInformationByName(path, fileStatBasicByNameInfo, out var stat, (uint)Marshal.SizeOf<FileStat>()) != 0 &&
            (stat.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 && stat.Changed > 0) {
            identity = new(path, stat.Length, stat.Written, stat.Created, stat.Changed, stat.Volume,
                stat.IdLow == 0 && stat.IdHigh == 0 ? stat.FileId : stat.IdLow, stat.IdHigh);
            return true;
        }
        identity = default;
        return false;
    }

    // FILE_STAT_BASIC_INFORMATION (Windows SDK 10.0.26100, winnt.h).
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStat {
        public long FileId, Created, Accessed, Written, Changed, Allocated, Length;
        public uint Attributes, ReparseTag, Links, DeviceType, Characteristics, Reserved;
        public long Volume, IdLow, IdHigh;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetFileInformationByName(string path, int kind, out FileStat data, uint size);
}
