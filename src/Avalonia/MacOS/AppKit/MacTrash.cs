// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;

namespace PCLLF.Host.MacOS;

internal static class MacTrash
{
    private const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string Unavailable = "无法使用 macOS 废纸篓，文件已保留。";
    // Load once for the lifetime of Foundation's registered Objective-C classes.
    private static readonly Lazy<bool> Loaded = new(() => NativeLibrary.TryLoad(Foundation, out _));

    internal static void Move(string path, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0') ||
            !string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal))
            throw new IOException("废纸篓需要明确的本地绝对路径。");
        path = Path.TrimEndingDirectorySeparator(path);
        if (Path.GetDirectoryName(path) is not { } parent || Path.GetFileName(path).Length == 0)
            throw new IOException("不能将根目录移入废纸篓。");

        // Pass a literal filesystem path, not URL text, AppleScript or a command line.
        // Reject malformed UTF-16 instead of substituting a different filename.
        var bytes = new System.Text.UTF8Encoding(false, true).GetBytes(path + "\0");
        if (!Loaded.Value) throw new IOException(Unavailable);
        try
        {
            // Desktop jobs run on worker threads without an AppKit event-loop pool.
            var pool = Send(GetClass("NSAutoreleasePool"), Selector("new"));
            if (pool == 0) throw new IOException(Unavailable);
            try
            {
                var manager = Send(GetClass("NSFileManager"), Selector("defaultManager"));
                var urlClass = GetClass("NSURL");
                var makeUrl = Selector("fileURLWithFileSystemRepresentation:isDirectory:relativeToURL:");
                var trash = Selector("trashItemAtURL:resultingItemURL:error:");
                var responds = Selector("respondsToSelector:");
                if (Responds(urlClass, responds, makeUrl) == 0 || Responds(manager, responds, trash) == 0)
                    throw new IOException(Unavailable);
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || new DirectoryInfo(parent).LinkTarget != null)
                    throw new IOException("目录或文件已变为链接，已取消移入废纸篓。");
                var directory = (attributes & FileAttributes.Directory) != 0;
                var url = FileUrl(urlClass, makeUrl, bytes, directory ? (byte)1 : (byte)0, 0);
                if (url == 0) throw new IOException(Unavailable);
                token.ThrowIfCancellationRequested();
                // This is the only mutation. Let Foundation choose the volume's
                // Trash and resolve collisions. Never retry with a permanent delete.
                if (TrashItem(manager, trash, url, 0, 0) == 0)
                    throw new IOException("macOS 无法将此项目移入废纸篓，请检查磁盘和访问权限。");
            }
            finally { Drain(pool, Selector("drain")); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new IOException(Unavailable);
        }
    }

    // Use fixed signatures for objc_msgSend on both Apple silicon and Intel.
    // The manager and URL are borrowed until the autorelease pool drains.
    [DllImport(ObjC, EntryPoint = "objc_getClass", ExactSpelling = true)]
    private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName", ExactSpelling = true)]
    private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    private static extern nint Send(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    private static extern byte Responds(nint receiver, nint selector, nint method);
    [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    private static extern void Drain(nint pool, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    private static extern nint FileUrl(nint receiver, nint selector, [In] byte[] path, byte isDirectory, nint relativeTo);
    [DllImport(ObjC, EntryPoint = "objc_msgSend", ExactSpelling = true)]
    private static extern byte TrashItem(nint manager, nint selector, nint url, nint resultingUrl, nint error);
}
