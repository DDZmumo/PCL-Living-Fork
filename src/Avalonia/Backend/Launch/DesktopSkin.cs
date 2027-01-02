// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using PCLCS;
using PCLCS.Applications;

namespace PCLLF.Desktop.Backend;

// A new worker for each launch receives the selected PNGs over
// a pipe and outlives the window only while its exact Java process is alive.
internal sealed class DesktopSkin
{
    internal string? Executable { get; init; } = Environment.ProcessPath;
    internal SkinLibraryStore Library { get; init; } = PlayerWardrobe.OpenStore();
    internal const string Command = LocalSkinServiceProcess.Command;

    internal static int Serve()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return LocalSkinServiceProcess.RunWorkerAsync(input, output).GetAwaiter().GetResult();
    }

    internal LocalSkinLaunch? Capture(string player, LaunchOptions options, int java, IProgress<string> log)
    {
        if (options.Account != null || options.External != null || options.Access == LaunchAccess.Cancel) return null;
        try
        {
            player = player.Trim();
            if (Library.ReadOfflineTextures(player) is not { } textures) return null;
            if (java < 8)
            {
                log.Report("已跳过离线皮肤和披风。此功能需要 Java 8 或更高版本。");
                return null;
            }
            var uuid = OfflinePlayerUuid.TryNormalize(options.OfflineUuid, out var id) ? id : OfflinePlayerUuid.GetDefault(player);
            if (!Guid.TryParse(uuid, out var profile) || profile == Guid.Empty) throw new InvalidDataException();
            return new(player, profile, textures);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            log.Report("无法读取已选的离线皮肤或披风，已跳过。请在皮肤库中检查图片。");
            return null;
        }
    }

    internal static void Unavailable(IProgress<string> log) =>
        log.Report("本地皮肤服务不可用，已跳过离线皮肤和披风。请检查启动器组件及本机回环连接。");

    internal async Task<LocalSkinServiceProcess?> OpenAsync(LocalSkinLaunch appearance, IProgress<string> log,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (string.IsNullOrEmpty(Executable) || !Path.IsPathFullyQualified(Executable)) throw new IOException();
            // Check the pinned host resource before adding the agent to either launch.
            _ = InstalledGameService.AuthenticationSupport();
            return await LocalSkinServiceProcess.StartAsync(Executable, appearance, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            token.ThrowIfCancellationRequested();
            Unavailable(log);
            return null;
        }
    }

    internal static string EncodedMetadata(LocalSkinEndpoint endpoint) => Convert.ToBase64String(Encoding.UTF8.GetBytes(endpoint.Metadata));

    internal static void Apply(ProcessStartInfo start, string natives, LocalSkinServiceProcess skin)
    {
        string folder = Path.GetRelativePath(start.WorkingDirectory, natives);
        if (!LaunchNativeDirectory.IsLocalName(folder)) throw new IOException("无效的离线皮肤组件目录。");
        var args = start.ArgumentList;
        args.Insert(0, $"-javaagent:{folder}/{ExternalSession.InjectorName}={skin.Endpoint.Address.AbsoluteUri}");
        args.Insert(1, "-Dauthlibinjector.side=client");
        args.Insert(2, "-Dauthlibinjector.noLogFile=true");
        args.Insert(3, "-Dauthlibinjector.yggdrasil.prefetched=" + EncodedMetadata(skin.Endpoint));
        if (OperatingSystem.IsWindows()) MmcRuntimeWindowsCommandLine.Validate(start.FileName, args);
    }
}
