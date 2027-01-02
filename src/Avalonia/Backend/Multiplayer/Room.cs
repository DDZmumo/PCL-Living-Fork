// SPDX-License-Identifier: MPL-2.0
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

public enum ComponentHealth { Unsupported, Missing, Invalid, Verified }

/// <summary>The session owns jobs. A missing provider must never enqueue a download or start a process.</summary>
public sealed class DesktopTerracotta(IRoomPlatform? provider)
{
    public const string ProjectUrl = PCL.TerracottaComponent.ProjectUrl;
    public bool Supported => provider != null;
    public bool SupportsUpdates => provider is IRoomUpdates;
    public bool Cached => provider?.Cached == true;
    public string Version => provider?.Version ?? "";
    public string SelectedVersion => (provider as IRoomUpdates)?.SelectedVersion ?? Version;
    private IRoomUpdates Updates => provider as IRoomUpdates ?? throw new PlatformNotSupportedException();
    private IRoomPlatform Required => provider ?? throw new PlatformNotSupportedException();

    public Task<ComponentHealth> VerifyAsync(CancellationToken token) =>
        provider?.VerifyAsync(token) ?? Task.FromResult(ComponentHealth.Unsupported);

    public Task<RoomUpdate> CheckUpdatesAsync(CancellationToken token) => Updates.CheckUpdatesAsync(token);
    public Task UseBundledAsync(CancellationToken token) => Updates.UseBundledAsync(token);
    public Task UninstallAsync(CancellationToken token) => Updates.UninstallAsync(token);
    private Task InstallAsync(CancellationToken token, IProgress<Transfer>? progress) => Required.InstallAsync(token, progress);
    public Task<TerracottaConnection> StartAsync(CancellationToken token) => StartAsync(token, null);
    private Task<TerracottaConnection> StartAsync(CancellationToken token, IProgress<Transfer>? progress) =>
        Required.StartAsync(token, progress);

    public static bool ValidCode(string? code) => code?.Trim() is { Length: > 0 and <= 512 } value && !value.Any(char.IsControl);

    public static string Difficulty(string? value) => value switch
    {
        "EASIEST" => "很容易", "SIMPLE" => "较容易", "MEDIUM" => "中等", "TOUGH" => "较困难", _ => "暂无法判断"
    };

    public static string Failure(int? error) => error switch
    {
        0 => "无法联系房主。请确认房间码和房间状态，再检测公共节点是否可达。",
        1 => "与房主的连接已中断。请双方检查网络，必要时交换房主重试。",
        2 or 3 => "联机组网进程已退出。请在组件页校验本机组件并重试。",
        4 => "房主的游戏端口已断开。请重新对局域网开放存档。",
        5 => "房间未能完成协议协商。请双方核对陶瓦版本后重试。",
        _ => "陶瓦联机会话遇到异常。"
    };

    public DesktopJobRequest ComponentJob(MultiplayerSession session, RoomUpdate? update = null, bool enable = false)
    {
        if (!Supported) throw new PlatformNotSupportedException();
        if (update != null) return Updates.UpdateJob(session, update);
        if (!enable && SupportsUpdates) return Updates.EnsureJob(session);
        if (!enable) return InstallJob(session, SelectedVersion, Cached ? TerracottaOperation.Repair : TerracottaOperation.Install,
            (progress, ct) => InstallAsync(ct, progress));

        return new(LauncherText.Get("启用陶瓦联机"), async (progress, token) =>
        {
            progress.Report(Transfer.Phase(LauncherText.Get("正在校验组件文件…")));
            var result = await session.EnableAsync(ct => StartAsync(ct, progress), token).ConfigureAwait(false);
            CheckResult(session, result, token);
        });
    }

    // Retried jobs re-enter Core's admission gate. Never retain the page or a retired cancellation handle.
    internal static DesktopJobRequest InstallJob(MultiplayerSession session, string version, TerracottaOperation operation,
        Func<IProgress<Transfer>, CancellationToken, Task> install, Action? validate = null) =>
        new(LauncherText.Format("安装陶瓦联机 {0}", version), async (progress, token) =>
        {
            token.ThrowIfCancellationRequested();
            validate?.Invoke();
            progress.Report(Transfer.Phase(LauncherText.Get("正在校验组件文件…")));
            bool committed = false;
            var result = await session.ChangeComponentAsync(operation, async ct =>
            {
                await install(progress, ct).ConfigureAwait(false);
                committed = true;
            }, leaveRoom: false, token: token, validate: validate).ConfigureAwait(false);
            if (!committed) CheckResult(session, result, token);
        });

    private static void CheckResult(MultiplayerSession session, TerracottaResult result, CancellationToken token)
    {
        if (result == TerracottaResult.Succeeded) return;
        token.ThrowIfCancellationRequested();
        throw new IOException(result == TerracottaResult.Rejected ? LauncherText.Get("请先退出房间") :
            LauncherText.Get(session.ReadSnapshot().Failure?.Message ?? "操作已取消，可以重试。"));
    }
}
