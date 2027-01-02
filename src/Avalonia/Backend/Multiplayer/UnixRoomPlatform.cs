// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using System.Text.Json;
using PCL;
using PCLCS.Applications;
using PCLCS.Network;
using PCLLF.Desktop.Platform;

namespace PCLLF.Desktop.Backend;

// The Unix releases are standalone executables. Never run the .pkg installer
// in the macOS archive or install anything in a system LaunchAgents directory.
internal sealed partial class UnixRoomPlatform(string directory, string runtime, bool mac, HttpClient http) : IRoomUpdates
{
    private static readonly Lazy<HttpClient> Downloads = new(() => new HttpClient(new SafeRedirectHandler(
        new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(12) }))
        { Timeout = Timeout.InfiniteTimeSpan });
    private static readonly HttpClient Metadata = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        { DefaultRequestHeaders = { { "User-Agent", "PCL-Living-Fork/1.0" } } };

    internal static IRoomPlatform? Create(DesktopTarget target)
    {
        if (target is not ({ Family: DesktopFamily.MacOS, Cpu: Architecture.Arm64 } or
            { Family: DesktopFamily.Linux, Cpu: Architecture.X64 })) return null;
        return new UnixRoomPlatform(Path.Combine(DesktopPaths.Data, "Terracotta"),
            Path.Combine(DesktopPaths.Runtime, "Terracotta"), target.Family == DesktopFamily.MacOS, Downloads.Value);
    }

    private string SystemName => mac ? "macos" : "linux";
    private string Cpu => mac ? "arm64" : "x86_64";
    public string Version => TerracottaComponent.Version;
    private string Receipt => Path.Combine(directory, $"selected-{SystemName}-{Cpu}.json");
    private string Binary(TerracottaRelease release) => Path.Combine(directory, release.ExecutableName);
    private string Source(string version) =>
        $"{TerracottaComponent.ReleasePrefix}v{version}/terracotta-{version}-{SystemName}-{Cpu}-pkg.tar.gz";
    private sealed record Installed(string Version, long Size, string ArchiveHash, long Length, string ExecutableHash);

    private Installed Bundled => mac ?
        new(Version, 12320189, "13DE7F9CE8733971B23493FABBE7E16D480F1E0D16A6265B4861F5A01BBECB60",
            6527184, "14A6CFA98E841C33B552F2291B0637461F37813C0BB3D29C6B56A59CB5E6714A") :
        new(Version, 10165199, "675C4FD6C74D49ED8165151BA2BE5B6582E0AF20FB6D912074543C2484B1E10A",
            11861032, "DC8EED0338A1888743AB38468D88B9DD8A60D60C29DF072ADBA7C8D2EDAF7937");

    private TerracottaRelease Package(Installed item) =>
        new(item.Version, Cpu, item.Size, item.ArchiveHash, item.ExecutableHash, null,
            [Source(item.Version)]) { SystemName = SystemName };

    private Installed Selected()
    {
        try
        {
            var file = new FileInfo(Receipt);
            if (file.Directory?.LinkTarget == null && file.LinkTarget == null && file.Exists && file.Length <= 4096 &&
                JsonSerializer.Deserialize<Installed>(File.ReadAllBytes(Receipt)) is { } item &&
                TerracottaComponent.IsValidVersion(item.Version) && TerracottaUpdates.Compare(item.Version, Version) > 0 &&
                item.Size is > 0 and <= TerracottaComponent.MaximumArchiveSize &&
                item.Length is > 0 and <= MaxExecutable && TerracottaComponent.IsSha256(item.ArchiveHash) &&
                TerracottaComponent.IsSha256(item.ExecutableHash)) return item;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return Bundled;
    }

    public bool Cached => File.Exists(Binary(Package(Selected())));
    public string SelectedVersion => Selected().Version;
    public Task<ComponentHealth> VerifyAsync(CancellationToken token) => VerifyAsync(Selected(), token);

    private async Task<ComponentHealth> VerifyAsync(Installed item, CancellationToken token)
    {
        string path = Binary(Package(item));
        var health = await RoomArchive.VerifyAsync(path, item.Length, item.ExecutableHash, token).ConfigureAwait(false);
        if (health != ComponentHealth.Verified) return health;
        return !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0
            ? health : ComponentHealth.Invalid;
    }

    public async Task<RoomUpdate> CheckUpdatesAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        return new(await TerracottaUpdates.CheckForAsync(Metadata, SystemName, Cpu, limit.Token).ConfigureAwait(false));
    }

    private void CheckSelection(Installed expected)
    {
        if (Selected() != expected) throw new IOException("陶瓦联机组件已更改，请重新校验后再试。");
    }

    public DesktopJobRequest EnsureJob(MultiplayerSession session)
    {
        var item = Selected();
        return DesktopTerracotta.InstallJob(session, item.Version,
            Cached ? TerracottaOperation.Repair : TerracottaOperation.Install,
            (progress, ct) => InstallAsync(item, Package(item), progress, ct), () => CheckSelection(item));
    }

    public DesktopJobRequest UpdateJob(MultiplayerSession session, RoomUpdate update)
    {
        var item = Selected();
        if (!update.CanInstall(item.Version)) throw new InvalidDataException("当前版本不低于上游最新版。");
        return DesktopTerracotta.InstallJob(session, update.Version, TerracottaOperation.Install,
            (progress, ct) => InstallAsync(item, update.Release.Package!, progress, ct), () => CheckSelection(item));
    }

    public Task InstallAsync(CancellationToken token, IProgress<Transfer>? progress)
    {
        var item = Selected();
        return InstallAsync(item, Package(item), progress, token);
    }

    public async Task<TerracottaConnection> StartAsync(CancellationToken token, IProgress<Transfer>? progress)
    {
        async Task<TerracottaConnection> Connect(Installed item)
        {
            var release = Package(item);
            if (await VerifyAsync(item, token).ConfigureAwait(false) != ComponentHealth.Verified)
                await InstallAsync(item, release, progress, token).ConfigureAwait(false);
            CheckSelection(item);
            if (await VerifyAsync(item, token).ConfigureAwait(false) != ComponentHealth.Verified)
                throw new IOException("陶瓦组件文件校验失败，请重新安装。");
            return await TerracottaConnection.StartAsync(runtime, Binary(release), item.Version, token).ConfigureAwait(false);
        }
        var current = Selected();
        try { return await Connect(current).ConfigureAwait(false); }
        catch (Exception e) when (current != Bundled && !token.IsCancellationRequested &&
            e is IOException or HttpRequestException or TimeoutException or System.ComponentModel.Win32Exception or
                JsonException or InvalidDataException)
        {
            CheckSelection(current);
            await UseBundledAsync(token).ConfigureAwait(false);
            progress?.Report(Transfer.Phase("新版本无法启动，正在改回 " + Version));
            return await Connect(Bundled).ConfigureAwait(false);
        }
    }

    public Task UseBundledAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = Selected();
        if (current == Bundled) return Task.CompletedTask;
        CheckDirectory();
        CheckSelection(current);
        File.Delete(Receipt);
        return Task.CompletedTask;
    }

    public async Task UninstallAsync(CancellationToken token)
    {
        var current = Selected();
        if (await VerifyAsync(current, token).ConfigureAwait(false) == ComponentHealth.Invalid)
            throw new IOException("陶瓦可执行文件已被替换，已保留。请检查本地文件。");
        token.ThrowIfCancellationRequested();
        CheckSelection(current);
        if (!Directory.Exists(directory)) return;
        CheckDirectory();
        File.Delete(Binary(Package(current)));
        if (current != Bundled) File.Delete(Receipt);
    }
}
