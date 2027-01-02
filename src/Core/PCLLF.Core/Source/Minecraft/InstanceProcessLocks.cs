// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCLCS;

// Shared by the WPF, headless and preview hosts, independently of their profile
// directories. File handles survive awaits, are not inherited by the JVM and
// are released by the OS on launcher exit. Do not unlink a live Unix lock inode.
internal sealed class InstanceProcessLocks {
    private static readonly string Root = LockRoot();
    private static readonly string ActivityFile = Path.Combine(Root, "activity.lock");
    private static string LockRoot() {
        string parent = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(parent) || !Path.IsPathFullyQualified(parent))
            throw new IOException("无法确定当前用户的实例锁目录。");
        return Path.Combine(parent, "PCLLF", "InstanceLocks");
    }

    private static string FileName(string key) {
        if (!OperatingSystem.IsLinux()) key = key.ToUpperInvariant();
        if (OperatingSystem.IsMacOS()) key = key.Normalize();
        return Path.Combine(Root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".lock");
    }

    private readonly Dictionary<string, SafeFileHandle> held = new(LegacyMinecraftInstanceLocks.PathComparer);
    private SafeFileHandle? activity;

    // Called under the launcher's admission monitor. No waiting for a conflicting
    // operation, including when two hosts request the same paths in reverse order.
    internal bool TryEnter(string[] keys) {
        bool global = keys.Length == 0;
        int entered = 0;
        try {
            if (activity == null) {
                Directory.CreateDirectory(Root);
                activity = File.OpenHandle(ActivityFile, FileMode.OpenOrCreate,
                    global ? FileAccess.ReadWrite : FileAccess.Read, global ? FileShare.None : FileShare.Read);
            }
            foreach (string key in keys) {
                held.Add(key, File.OpenHandle(FileName(key), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                entered++;
            }
            return true;
        } catch (IOException) {
            return false;
        } finally {
            if (entered != keys.Length) {
                for (int i = 0; i < entered; i++) Release(keys[i]);
                ReleaseActivityIfIdle();
            }
        }
    }

    internal void Release(string key) {
        if (held.Remove(key, out var handle)) handle.Dispose();
        ReleaseActivityIfIdle();
    }

    internal void ReleaseActivityIfIdle() {
        if (held.Count != 0) return;
        activity?.Dispose();
        activity = null;
    }

    // An advisory query for the existing WPF guards. Writes must still acquire
    // a reservation, since the result of a query alone can immediately go stale.
    internal static bool IsBusy(string key) {
        try {
            using var global = File.OpenHandle(ActivityFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var probe = File.OpenHandle(FileName(key), FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        } catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
