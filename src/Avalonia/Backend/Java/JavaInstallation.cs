// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// A desktop installation belongs to this profile. Never enlist the WPF
// registry, a Java in an instance or the user's system JDK in this store.
public static partial class JavaSettingsDownloads
{
    public static string InstallationRoot => Path.GetFullPath(Path.Combine(DesktopPaths.Data, "Java"));
    private static ManagedJavaRuntimeStore Store() =>
        ManagedJavaRuntimeStore.ForIndependentProfile(InstallationRoot, Client, bytes =>
        {
            DesktopTransfer.Downloaded(bytes);
            DesktopTransfer.Written(bytes);
        });

    internal static bool InStore(string exe) => Path.GetFullPath(exe)
        .StartsWith(InstallationRoot + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static IEnumerable<string> ManagedExecutables(CancellationToken token)
    {
        if (!Directory.Exists(InstallationRoot)) return [];
        if (!OperatingSystem.IsWindows()) return new UnixJavaStore(InstallationRoot).Executables(token);
        try { return Store().InstalledExecutables(token).Take(256).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return []; }
    }

    internal static JavaRuntimePackage? PackageFor(string exe) => !InStore(exe) ? null :
        !OperatingSystem.IsWindows() ? new UnixJavaStore(InstallationRoot).PackageFor(exe) :
        ManagedJavaRuntimeStore.GetInstalledPackage(InstallationRoot, new Java(Path.GetDirectoryName(exe)!));

    private static Action<double> ProgressFor(IProgress<Transfer> report, string stage)
    {
        int percent = -1;
        return step =>
        {
            int done = (int)(Math.Clamp(step, 0, 1) * 100);
            if (done <= percent) return;
            percent = done;
            report.Report(new(done, 100, stage) { Stage = stage });
        };
    }

    public static async Task<JavaRuntime> InstallAsync(JavaRuntimePackage package, IProgress<Transfer> progress,
        CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.Java);
        RequireHostArchitecture(package);
        token.ThrowIfCancellationRequested();
        progress.Report(Transfer.Phase("解析 Java 安装包"));
        if (!OperatingSystem.IsWindows())
        {
            var archive = await Catalog.ResolveUnixArchiveAsync(SystemName, package, token).ConfigureAwait(false);
            return await new UnixJavaStore(InstallationRoot).InstallAsync(package,
                path => DownloadArchiveAsync(package, archive, path, progress, token), archive,
                new JavaDiscovery(), progress, token).ConfigureAwait(false);
        }
        var source = await Catalog.ResolveAsync(package, token).ConfigureAwait(false);
        return await InstallVerifiedAsync(Store(), package, source, progress, token).ConfigureAwait(false);
    }

    internal static async Task<JavaRuntime> InstallVerifiedAsync(ManagedJavaRuntimeStore store,
        JavaRuntimePackage package, JavaRuntimeArchive source, IProgress<Transfer> progress, CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.Java);
        const string download = "下载 Java 安装包", install = "校验并安装 Java";
        progress.Report(Transfer.Phase(download));
        ManagedJavaRuntimeStore.PreparedInstall prepared;
        using (DesktopTransfer.BeginDownload())
            prepared = await store.PrepareInstallAsync(package, source, token,
                ProgressFor(progress, download)).ConfigureAwait(false);
        using (prepared)
        {
            progress.Report(Transfer.Phase(install));
            var result = await store.InstallPreparedAsync(prepared, token,
                ProgressFor(progress, install)).ConfigureAwait(false);
            // InstallPreparedAsync probes the verified staged binary and atomically
            // relocates that probe. No cancellable work after the commit point.
            return new(result.JavaExePath, result.Version!.Major, result.Architecture!.ToLowerInvariant())
            {
                Version = result.RuntimeVersion ?? result.Version.ToString(),
                Vendor = result.Distribution ?? package.Distribution,
                ProbedVersion = result.Version, Machine = result.VirtualMachine ?? "", ManagedPackage = package
            };
        }
    }

    public static async Task UninstallAsync(JavaRuntime selected, IProgress<Transfer> progress, CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.Java);
        if (selected.ManagedPackage is not { } package ||
            PackageFor(selected.Path) is not { } installed || !installed.IsSameArchive(package))
            throw new IOException("此 Java 不是当前预览版安装的运行时，或已被替换。");
        progress.Report(Transfer.Phase("卸载 Java"));
        if (!OperatingSystem.IsWindows())
        {
            await new UnixJavaStore(InstallationRoot).UninstallAsync(selected, token).ConfigureAwait(false);
            return;
        }
        await Store().UninstallAsync(new Java(Path.GetDirectoryName(selected.Path)!),
            () => PackageFor(selected.Path)?.IsSameArchive(package) == true, token).ConfigureAwait(false);
    }

    internal static void RequireHostArchitecture(JavaRuntimePackage package)
    {
        if (!DesktopTarget.Current.MatchesArchitecture(package.Architecture))
            throw new InvalidDataException($"当前游戏运行环境需要 {DesktopTarget.Current.JavaArch}，请选择匹配架构或仅保存安装包。");
    }

    public static Task<JavaWindowsInstaller.Result> OfficialInstallerAsync(JavaRuntimePackage package, bool install,
        PCLCS.Platform.IJavaInstallerPlatform platform, IProgress<Transfer> progress, CancellationToken token)
    {
        PackGuard.ThrowIfLocked(PackFeature.Java);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (install) RequireHostArchitecture(package);
        var service = new JavaWindowsInstaller(Client, platform);
        const string stage = "下载并验证官方 Java 安装包";
        progress.Report(Transfer.Phase(stage));
        return service.SaveAsync(package, install, publish =>
        {
            token.ThrowIfCancellationRequested();
            progress.Report(Transfer.Phase(install ? "运行官方安装程序" : "保存官方安装包"));
            publish();
        }, ProgressFor(progress, stage), token);
    }
}
