// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace PCLCS;

/// <summary>Download an official MSI for a selected ZIP. No installer path or command line comes from a web page.</summary>
public sealed class JavaWindowsInstaller(HttpClient client) {
    public sealed record Result(string Path, bool Installed, bool RestartRequired);

    public async Task<Result> SaveAsync(JavaRuntimePackage selected, bool install, Action<Action> commit,
        Action<double> progress, CancellationToken token) {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var (package, archive) = await new JavaRuntimeCatalog(client).ResolveInstallerAsync(selected, token).ConfigureAwait(false);
        return await SaveCoreAsync(package, archive, desktop, install, commit, progress, token,
            WindowsInstallerTrust.Verify, Run).ConfigureAwait(false);
    }

    internal async Task<Result> SaveCoreAsync(JavaRuntimePackage package, JavaRuntimeArchive archive, string directory,
        bool install, Action<Action> commit, Action<double> progress, CancellationToken token,
        Action<string, string> verify, Func<ProcessStartInfo, int> run) {
        token.ThrowIfCancellationRequested();
        if (!JavaRuntimeCatalog.OfficialInstaller(package, archive.DownloadUri) || !archive.HasValidChecksum)
            throw new InvalidDataException(LauncherText.Get("无法确认安装包来源或校验值。"));
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException(LauncherText.Get("无法访问桌面目录。"));
        MmcInstancePaths.EnsureNoLinks(directory);
        string target = Path.Combine(directory, package.FileName);
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException(LauncherText.Format("桌面已有同名文件，请先移走或重命名：{0}", package.FileName));
        string stage = Path.Combine(directory, ".pcl-java-" + Guid.NewGuid().ToString("N"));
        string transfer = Path.Combine(stage, "runtime.zip");
        string msi = Path.Combine(stage, "setup.msi");
        Directory.CreateDirectory(stage);
        try {
            await ManagedJavaArchive.DownloadAsync(client, package, archive, stage, v => progress(v * .75), token)
                .ConfigureAwait(false);
            File.Move(transfer, msi);
            using (var file = Open(msi)) {
                await ManagedJavaArchive.VerifyAsync(file, package, archive, v => progress(.75 + v), token).ConfigureAwait(false);
                verify(msi, package.Distribution);
            }
            token.ThrowIfCancellationRequested();
            int exitCode = 0;
            commit(() => {
                MmcInstancePaths.EnsureNoLinks(directory);
                MmcInstancePaths.EnsureNoLinks(msi);
                File.Move(msi, target); // never overwrite another download
                if (!install) return;
                // A path on the desktop can change after publication. Bind both checks to the
                // final file and deny writers and renames until Windows Installer has exited.
                using var locked = Open(target);
                ManagedJavaArchive.VerifyAsync(locked, package, archive, null, CancellationToken.None).GetAwaiter().GetResult();
                verify(target, package.Distribution);
                exitCode = run(Command(target));
                if (exitCode is not (0 or 3010 or 1641))
                    throw new IOException(LauncherText.Format("Windows Installer 返回代码 {0}。安装包已留在桌面。", exitCode));
            });
            progress(1);
            return new Result(target, install, exitCode is 3010 or 1641);
        } finally {
            // Only remove our two named staging files, never an unexpected directory entry.
            try {
                MmcInstancePaths.EnsureNoLinks(stage);
                File.Delete(transfer);
                File.Delete(msi);
                Directory.Delete(stage, recursive: false);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static FileStream Open(string path) {
        MmcInstancePaths.EnsureNoLinks(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    internal static ProcessStartInfo Command(string msi) {
        if (!Path.IsPathFullyQualified(msi) || !msi.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(nameof(msi));
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = true, Verb = "runas",
            ArgumentList = { "/i", msi, "/qn", "/norestart" }
        };
    }

    private static int Run(ProcessStartInfo start) {
        try {
            using var process = Process.Start(start) ?? throw new IOException(LauncherText.Get("无法启动 Windows Installer。"));
            process.WaitForExit();
            return process.ExitCode;
        } catch (Win32Exception e) when (e.NativeErrorCode == 1223) {
            throw new IOException(LauncherText.Get("已取消管理员授权，未安装 Java。安装包已留在桌面。"), e);
        }
    }
}

// WinVerifyTrust checks the Authenticode policy. The MSI API recovers the actual signer
// of the package. A trusted signature by a different publisher is not sufficient.
internal static partial class WindowsInstallerTrust {
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct FileInfo {
        internal uint Size;
        internal char* Path;
        internal nint Handle, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct TrustData {
        internal uint Size;
        internal nint Policy, Client;
        internal uint Ui, Revocation, Choice;
        internal FileInfo* File;
        internal uint StateAction;
        internal nint State, Url;
        internal uint Flags, Context;
        internal nint Settings;
    }

    [LibraryImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int WinVerifyTrust(nint hwnd, Guid* action, TrustData* data);
    [LibraryImport("msi.dll", EntryPoint = "MsiGetFileSignatureInformationW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetSigner(string path, uint flags, out nint signer, nint hash, nint hashSize);
    [LibraryImport("crypt32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CertFreeCertificateContext(nint context);

    internal static unsafe void Verify(string path, string vendor) {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* text = path) {
            var file = new FileInfo { Size = (uint)sizeof(FileInfo), Path = text };
            var trust = new TrustData { Size = (uint)sizeof(TrustData), Ui = 2, Revocation = 1, Choice = 1, File = &file };
            if (WinVerifyTrust(-1, &policy, &trust) != 0)
                throw new InvalidDataException(LauncherText.Get("Windows 未能验证安装包签名，已停止安装。"));
        }
        nint context = 0;
        try {
            if (GetSigner(path, 1, out context, 0, 0) == 0 && context != 0) {
                using var cert = new X509Certificate2(context);
                if (PublisherMatches(vendor, cert.GetNameInfo(X509NameType.SimpleName, false))) return;
            }
            throw new InvalidDataException(LauncherText.Get("安装程序签名与 Java 发行商不符，已停止安装。"));
        } finally { if (context != 0) CertFreeCertificateContext(context); }
    }

    internal static bool PublisherMatches(string vendor, string publisher) => vendor switch {
        "temurin" => publisher is "Eclipse Foundation" or "Eclipse Foundation, Inc." or "Eclipse.org Foundation, Inc." or "Eclipse Foundation AISBL" or "Eclipse Adoptium",
        "microsoft" => publisher is "Microsoft Corporation",
        "zulu" => publisher is "Azul Systems, Inc." or "Azul Systems Inc.",
        "liberica" => publisher is "BellSoft" or "BellSoft Inc." or "BellSoft, Inc.",
        "corretto" => publisher is "Amazon.com Services LLC" or "Amazon Web Services, Inc." or "Amazon.com, Inc.",
        "semeru" => publisher is "International Business Machines Corporation" or "IBM Corporation",
        "sap_machine" => publisher is "SAP SE",
        _ => false
    };
}
