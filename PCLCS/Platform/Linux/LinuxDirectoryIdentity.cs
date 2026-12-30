// SPDX-License-Identifier: MPL-2.0
namespace PCLCS.Platform;

internal static class LinuxDirectoryIdentity {
    // Linux UAPI statx uses the same layout on arm64 and x86-64.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    internal struct Stat {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(80)] public long Birth;
        [FieldOffset(88)] public uint Nanos;
        [FieldOffset(96)] public long ChangeTime;
        [FieldOffset(104)] public uint ChangeNanos;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
        public readonly UnixFileIdentity Identity => new(((ulong)Major << 32) | Minor, Inode, Owner, Mode, ChangeTime, ChangeNanos);
    }
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dirfd, string name, int flags, uint mask, out Stat value);
    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public nint Seconds, Nanos; }
    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int ClockGetTime(int clock, out Timespec value);
    internal static long? ChangeStamp(string path) {
        // Older Linux kernels stamp tmpfs and ext4 with the current coarse
        // clock tick. Two writes in that tick can have identical ctime even
        // when statx reports nanoseconds. Don't publish that tick as stable.
        const int realtimeCoarse = 5;
        for (int i = 0; i <= 16; i++) {
            if (Statx(-100, path, 0x100, 0x7ff, out var stat) != 0 || (stat.Mask & 0x81) != 0x81 ||
                (stat.Mode & 0xf000) != 0x8000 || stat.ChangeTime <= 0 || stat.ChangeTime > 9_223_372_035 ||
                ClockGetTime(realtimeCoarse, out var clock) != 0) return null;
            if (stat.ChangeTime < clock.Seconds || stat.ChangeTime == clock.Seconds && stat.ChangeNanos < clock.Nanos)
                return stat.ChangeTime * 1_000_000_000 + stat.ChangeNanos;
            // An old inventory is immediately available. Only files written
            // during this same tick can take the bounded slow path.
            if (stat.ChangeTime > clock.Seconds + 1 || i == 16) return null;
            Thread.Sleep(1);
        }
        return null;
    }
    internal static DirectoryIdentity Read(string path) {
        const uint type = 1, ino = 0x100, btime = 0x800;
        if (Statx(-100, path, 0x100, type | ino | btime, out var s) != 0 ||
            (s.Mask & (type | ino)) != (type | ino) || (s.Mode & 0xf000) != 0x4000)
            throw new IOException("无法通过 statx 核对 Linux 目录身份。");
        return new(((ulong)s.Major << 32) | s.Minor, s.Inode, s.Birth, s.Nanos);
    }
}
