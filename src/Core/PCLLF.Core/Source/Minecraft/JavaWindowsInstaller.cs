// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net.Http;

namespace PCLCS;

/// <summary>Download an official MSI for a selected ZIP. No installer path or command line comes from a web page.</summary>
public sealed class JavaWindowsInstaller(HttpClient client, Platform.IJavaInstallerPlatform? installer = null) {
    public sealed record Result(string Path, bool Installed, bool RestartRequired);

    public async Task<Result> SaveAsync(JavaRuntimePackage selected, bool install, Action<Action> commit,
        Action<double> progress, CancellationToken token) {
        if (installer == null) throw new PlatformNotSupportedException("未提供 Windows 安装及签名验证服务。");
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var (package, archive) = await new JavaRuntimeCatalog(client).ResolveInstallerAsync(selected, token).ConfigureAwait(false);
        return await SaveCoreAsync(package, archive, desktop, install, commit, progress, token,
            installer.VerifyPublisher, installer.RunInstaller).ConfigureAwait(false);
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

}
