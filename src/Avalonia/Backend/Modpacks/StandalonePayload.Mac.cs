// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using static PCLLF.Desktop.Backend.LibraryFiles;

namespace PCLLF.Desktop.Backend;

internal sealed partial class StandalonePayload
{
    internal const string PackApp = "PCL Living Fork Pack.app";
    internal const string MacRuntime = "Contents/MacOS/";
    internal const string MacResources = "Contents/Resources/";
    private const string MacHost = "PCLLF.Desktop.MacOS";
    private readonly byte[]? originalAppManifest;
    private bool Mac => Rid == "osx-arm64";

    private static DirectoryInfo? Application(string runtime)
    {
        var folder = new DirectoryInfo(runtime);
        if (folder.Name != "MacOS" || folder.Parent?.Name != "Contents" ||
            folder.Parent.Parent is not { } app || !app.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return null;
        return app;
    }

    // Only an intentionally named pack copy may adopt a companion. An ordinary
    // .app must ignore adjacent downloads, even when they contain a valid pack.
    internal static string? MacCompanion(string runtime)
    {
        if (Application(runtime) is not { Name: PackApp, Parent: { } parent }) return null;
        CloneService.NoLinks(runtime);
        string folder = Child(parent.FullName, DesktopBundle.Folder);
        if (!Directory.Exists(folder))
            throw new IOException("请将本地测试应用和 PCLLF-Pack 文件夹保留在一起。");
        return folder;
    }

    private static string AppRoot(string runtime) => Application(runtime)?.FullName ??
        throw new InvalidDataException("需要完整的 Apple Silicon 本地预览应用。");

    private static bool AppFile(string path)
    {
        if (path == "Contents/Info.plist") return true;
        if (path.StartsWith(MacResources, StringComparison.Ordinal))
        {
            string item = path[MacResources.Length..];
            return Notice(item) || item is "PCLLF.icns" or "install.py" or "README.md" or "docs/INSTALL.md" or "docs/PHASE4-PROGRESS.md";
        }
        if (!path.StartsWith(MacRuntime, StringComparison.Ordinal)) return false;
        string file = path[MacRuntime.Length..];
        return !file.Contains('/') && (file is MacHost or "createdump" or MacHost + ".deps.json" or MacHost + ".runtimeconfig.json"
            || file.EndsWith(".dll", StringComparison.Ordinal) || file.EndsWith(".dylib", StringComparison.Ordinal));
    }

    // ZIP cannot preserve the gatekeeper quarantine attribute. This mode is
    // only for locally built test applications, not signing or distribution.
    internal void CheckExportable()
    {
        if (!Mac) return;
        if (Path.Exists(Child(directory, "Contents/_CodeSignature")) ||
            Path.Exists(Child(directory, "Contents/CodeResources")) ||
            Path.Exists(Child(directory, "Contents/_MASReceipt")))
            throw new InvalidDataException("此版本不导出已签名的 Mac 应用。请选择仅整合包。");
        CheckQuarantine(directory);
        CheckQuarantine(Child(directory, MacRuntime + Manifest));
        CheckQuarantine(Child(directory, MacRuntime + MacHost));
    }

    private static void CheckQuarantine(string path)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            // XATTR_NOFOLLOW, Darwin ENOATTR. Fail closed on all other errors.
            if (GetAttribute(path, "com.apple.quarantine", 0, 0, 0, 1) == -1 && Marshal.GetLastPInvokeError() == 93) return;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException) { }
        throw new IOException("无法保留或确认 macOS 下载隔离标记。请选择仅整合包。");
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint GetAttribute(string path, string name, nint value, nuint length, uint position, int options);
}
