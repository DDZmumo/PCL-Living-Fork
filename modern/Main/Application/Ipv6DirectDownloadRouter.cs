// SPDX-License-Identifier: MPL-2.0
// Copyright (c) 2026 PCL Living Fork contributors.
#nullable enable
using System;
using System.IO;

namespace PCL;

/// <summary>
/// Opt-in bridge for the existing direct-client download entry. Range-capable HTTP(S) downloads use the source-bound
/// segmented transport when configured; early capability/source failures may fall back to the original network path
/// only when the user still allows IPv4. The older bulk NetFile engine is not silently replaced by this bridge.
/// </summary>
internal static class Ipv6DirectDownloadRouter
{
    internal static bool TryDownload(string url, string destination)
    {
        Ipv6DownloadOptions options;
        try { options = Ipv6SettingKeys.ReadDownloadOptions(); }
        catch (Exception error) { Logger.Warn(error, "读取多 IP 多路径下载配置失败，使用普通下载"); return false; }
        if (!options.Enabled) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? source) || source.Scheme is not ("http" or "https")) return false;
        bool strict = options.ForceIpv6 || !options.AllowIpv4Fallback;
        SegmentedDownloadResult result;
        try { result = Ipv6SegmentedDownloadService.DownloadAsync(source, destination, options).GetAwaiter().GetResult(); }
        catch (Exception error)
        {
            Logger.Warn(error, "多 IP 多路径下载发生未处理异常");
            if (strict) throw new IOException("多 IP 多路径下载失败：" + error.Message, error);
            Notify("多 IP 多路径下载初始化异常，已改用原有下载路径。", true); return false;
        }
        if (result.Succeeded)
        {
            if (result.UsedMultiplePublicSources) Notify("分片下载完成，实际使用了多个不同公网源地址。", false);
            else if (result.DegradedSingleSource) Notify("分片下载完成，但只有一个公网源地址可用，仅为同 IP 多线程降级，不是多公网 IP 下载。", true);
            return true;
        }
        // No shard reached the server: this is a capability/source admission failure, so the normal path may still be
        // usable when fallback is allowed. Once any shard started, retrying the entire file here would violate the
        // per-shard retry contract, so that failure is returned instead.
        if (result.Shards.Count == 0 && !strict)
        {
            Notify(result.Message + " 已改用原有下载路径。", true); return false;
        }
        throw new IOException("多 IP 多路径下载失败：" + result.Message);
    }

    private static void Notify(string message, bool warning)
    {
        Logger.Warn("多 IP 多路径下载：" + message);
        ModBase.RunInUi(() => ModMain.Hint(message, warning ? ModMain.HintType.Blue : ModMain.HintType.Green));
    }
}
