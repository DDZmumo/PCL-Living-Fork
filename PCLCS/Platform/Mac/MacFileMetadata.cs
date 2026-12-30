// SPDX-License-Identifier: MPL-2.0
// Adapted from PCL-Living-Fork 58ee3737, PackDependencyOrigin.cs.
#if NET
using System.Runtime.InteropServices;

namespace PCLCS;

internal static class MacFileMetadata {
    // Darwin's getattrlist returns metadata even while another process holds a
    // data lock. Keep nanosecond ctime, since an editor can restore the mtime.
    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeList {
        public ushort Count, Reserved;
        public uint Common, Volume, Directory, File, Fork;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ChangeAttributes {
        public uint Length, ObjectType;
        public long Seconds, Nanoseconds;
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getattrlist")]
    private static extern int GetAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ref AttributeList attributes,
        out ChangeAttributes result, nuint size, nuint options);

    internal static long? ChangeTime(string path) {
        const uint objectType = 0x08, changeTime = 0x0800; // ATTR_CMN_OBJTYPE | ATTR_CMN_CHGTIME
        const uint noFollow = 1, regularFile = 1; // FSOPT_NOFOLLOW, VREG
        var request = new AttributeList { Count = 5, Common = objectType | changeTime };
        nuint size = (nuint)Marshal.SizeOf<ChangeAttributes>();
        if (GetAttributes(path, ref request, out var result, size, noFollow) != 0 ||
            result.Length != size || result.ObjectType != regularFile || result.Seconds <= 0 ||
            result.Nanoseconds is < 0 or >= 1_000_000_000 ||
            result.Seconds > (long.MaxValue - result.Nanoseconds) / 1_000_000_000) return null;
        return result.Seconds * 1_000_000_000 + result.Nanoseconds;
    }
}
#endif
